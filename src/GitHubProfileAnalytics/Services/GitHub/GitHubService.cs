using System.Net;
using System.Text.Json;
using GitHubProfileAnalytics.DTOs.GitHub;
using Octokit;

namespace GitHubProfileAnalytics.Services.GitHub;

public class GitHubService(IGitHubClient client) : IGitHubService
{
    private const string ContributionsQuery = """
        query($login: String!, $from: DateTime!, $to: DateTime!) {
          user(login: $login) {
            contributionsCollection(from: $from, to: $to) {
              totalCommitContributions
              commitContributionsByRepository(maxRepositories: 100) {
                repository { isPrivate }
                contributions { totalCount }
              }
              totalPullRequestContributions
              pullRequestContributionsByRepository(maxRepositories: 100) {
                repository { isPrivate }
                contributions { totalCount }
              }
              totalPullRequestReviewContributions
              pullRequestReviewContributionsByRepository(maxRepositories: 100) {
                repository { isPrivate }
                contributions { totalCount }
              }
              totalIssueContributions
              issueContributionsByRepository(maxRepositories: 100) {
                repository { isPrivate }
                contributions { totalCount }
              }
            }
          }
        }
        """;

    // The largest page GitHub serves. Octokit's default leaves the choice to
    // GitHub, which then returns 30 items per request.
    internal static readonly ApiOptions LargestPage = new() { PageSize = 100 };

    private static readonly JsonSerializerOptions WebJson = new(
        JsonSerializerDefaults.Web
    );

    public async Task<GitHubProfileDto> GetProfileAsync(string username)
    {
        GitHubUsername.EnsureValid(username);

        User user = await client.User.Get(username);

        return new GitHubProfileDto(
            user.Login,
            user.Name,
            user.AvatarUrl,
            user.Bio,
            user.PublicRepos,
            user.Followers,
            user.Following,
            user.CreatedAt
        );
    }

    public async Task<IReadOnlyList<DateTimeOffset>> GetPublicEventTimesAsync(
        string username
    )
    {
        GitHubUsername.EnsureValid(username);

        // Public events only: the unrestricted list also contains private events when
        // the configured token belongs to the requested user.
        IReadOnlyList<PublicEvent> events = await new ApiConnection(
            client.Connection
        ).GetAll<PublicEvent>(
            ApiUrls.PerformedEvents(username, isPublic: true),
            LargestPage
        );

        return [.. events.Select(e => e.CreatedAt).OfType<DateTimeOffset>()];
    }

    public async Task<ContributionCounts> GetContributionCountsAsync(
        string username,
        DateTimeOffset from,
        DateTimeOffset to
    )
    {
        GitHubUsername.EnsureValid(username);

        string request = JsonSerializer.Serialize(
            new
            {
                query = ContributionsQuery,
                variables = new
                {
                    login = username,
                    from = from.UtcDateTime,
                    to = to.UtcDateTime,
                },
            }
        );

        // Octokit has no GraphQL support, but its connection adds the token, applies
        // the timeout and turns HTTP errors into the same exceptions as for REST.
        IApiResponse<object> response = await client.Connection.Post<object>(
            new Uri("graphql", UriKind.Relative),
            request,
            "application/json",
            "application/json"
        );

        ContributionsResponse? result = JsonSerializer.Deserialize<ContributionsResponse>(
            (string)response.HttpResponse.Body,
            WebJson
        );

        // GraphQL reports its errors with the HTTP status 200.
        if (result?.Errors is [{ Type: "NOT_FOUND" }])
        {
            // The profile exists but is an organization or an app. GitHub credits
            // contributions only to users.
            return ContributionCounts.None;
        }

        if (result?.Errors?.Any(e => e.Type is "RATE_LIMITED" or "RATE_LIMIT") == true)
        {
            throw new RateLimitExceededException(response.HttpResponse);
        }

        if (result is not { Errors: null or [], Data.User: { } user })
        {
            string? reason = result?.Errors is [{ Message: var message }, ..]
                ? message
                : "no data";
            throw new ApiException(
                $"GitHub GraphQL query failed: {reason}",
                HttpStatusCode.BadGateway
            );
        }

        ContributionsResponse.Contributions contributions = user.ContributionsCollection;

        return new ContributionCounts(
            CountPublic(
                contributions.TotalCommitContributions,
                contributions.CommitContributionsByRepository
            ),
            CountPublic(
                contributions.TotalPullRequestContributions,
                contributions.PullRequestContributionsByRepository
            ),
            CountPublic(
                contributions.TotalPullRequestReviewContributions,
                contributions.PullRequestReviewContributionsByRepository
            ),
            CountPublic(
                contributions.TotalIssueContributions,
                contributions.IssueContributionsByRepository
            )
        );
    }

    /// <summary>
    /// Subtracts the contributions to private repositories, which GitHub lists only if
    /// the token has access to them. They are left out like private events.
    /// </summary>
    private static int CountPublic(
        int total,
        IReadOnlyList<ContributionsResponse.RepositoryContributions> repositories
    )
    {
        return total
            - repositories
                .Where(r => r.Repository.IsPrivate)
                .Sum(r => r.Contributions.TotalCount);
    }
}
