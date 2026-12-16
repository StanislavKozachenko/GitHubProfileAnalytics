using System.Net;
using System.Text.Json;
using GitHubProfileAnalytics.DTOs.GitHub;
using Octokit;

namespace GitHubProfileAnalytics.Services.GitHub;

public class GitHubService(IGitHubClient client) : IGitHubService
{
    private const string CommitContributionsQuery = """
        query($login: String!, $from: DateTime!, $to: DateTime!) {
          user(login: $login) {
            contributionsCollection(from: $from, to: $to) {
              totalCommitContributions
              commitContributionsByRepository(maxRepositories: 100) {
                repository { isPrivate }
                contributions { totalCount }
              }
            }
          }
        }
        """;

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

    public async Task<int> GetCommitCountAsync(
        string username,
        DateTimeOffset from,
        DateTimeOffset to
    )
    {
        GitHubUsername.EnsureValid(username);

        string request = JsonSerializer.Serialize(
            new
            {
                query = CommitContributionsQuery,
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

        CommitContributionsResponse? result =
            JsonSerializer.Deserialize<CommitContributionsResponse>(
                (string)response.HttpResponse.Body,
                WebJson
            );

        // GraphQL reports its errors with the HTTP status 200.
        if (result?.Errors is [{ Type: "NOT_FOUND" }])
        {
            // The profile exists but is an organization or an app. GitHub credits
            // commits only to users.
            return 0;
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

        CommitContributionsResponse.Contributions contributions =
            user.ContributionsCollection;

        // Private repositories can be listed only for the owner of the token. Their
        // commits are left out like private events.
        return contributions.TotalCommitContributions
            - contributions
                .CommitContributionsByRepository.Where(r => r.Repository.IsPrivate)
                .Sum(r => r.Contributions.TotalCount);
    }
}
