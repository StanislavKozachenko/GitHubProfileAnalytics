using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;
using Octokit;
using Octokit.Internal;

namespace GitHubProfileAnalytics.Tests;

/// <summary>
/// Stands in for api.github.com: records every request the real Octokit client
/// sends and answers with a minimal user, or a list for repositories and events
/// that is paginated the way GitHub does it. Nothing leaves the process.
/// </summary>
internal sealed class FakeGitHubApi : HttpMessageHandler
{
    private static readonly string UserJson = JsonSerializer.Serialize(
        new { login = "someone", created_at = "2020-01-01T00:00:00Z" }
    );

    // What GitHub uses when the request has no per_page, and the most it allows.
    private const int DefaultPageSize = 30;
    private const int MaxPageSize = 100;

    private readonly ConcurrentQueue<string> _requests = new();
    private int _cancelledRequests;

    /// <summary>Number of repositories the user has.</summary>
    public int RepositoryCount { get; init; }

    /// <summary>Number of public events the user has performed.</summary>
    public int EventCount { get; init; }

    /// <summary>
    /// Creates the event with the given number, counted from 1; stars by default.
    /// </summary>
    public Func<int, object> CreateEvent { get; init; } = Event;

    /// <summary>
    /// Number of events in private repositories. GitHub includes them in the
    /// "/events" list when the token belongs to the requested user.
    /// </summary>
    public int PrivateEventCount { get; init; }

    /// <summary>Answer to GraphQL requests; no contributions by default.</summary>
    public string GraphQLResponse { get; init; } =
    /*lang=json,strict*/
    """
        {"data":{"user":{"contributionsCollection":{
          "totalCommitContributions":0,
          "commitContributionsByRepository":[],
          "totalPullRequestContributions":0,
          "pullRequestContributionsByRepository":[],
          "totalPullRequestReviewContributions":0,
          "pullRequestReviewContributionsByRepository":[],
          "totalIssueContributions":0,
          "issueContributionsByRepository":[]}}}}
        """;

    public HttpStatusCode GraphQLStatus { get; init; } = HttpStatusCode.OK;

    /// <summary>Body of the last GraphQL request.</summary>
    public string? GraphQLRequest { get; private set; }

    /// <summary>Leaves every request unanswered until the client gives up.</summary>
    public bool NeverResponds { get; init; }

    /// <summary>
    /// Requests after the first <see cref="AnsweredImmediately"/> ones wait for this.
    /// </summary>
    public Task Gate { get; init; } = Task.CompletedTask;

    public int AnsweredImmediately { get; init; }

    /// <summary>Number of requests the client has given up.</summary>
    public int CancelledRequests => _cancelledRequests;

    /// <summary>Absolute URLs of the requests received so far.</summary>
    public IReadOnlyCollection<string> Requests => _requests;

    public GitHubClient CreateClient()
    {
        return new GitHubClient(
            new Connection(
                new ProductHeaderValue("GitHubProfileAnalytics.Tests"),
                GitHubClient.GitHubApiUrl,
                new InMemoryCredentialStore(new Credentials("test-token")),
                new HttpClientAdapter(() => this),
                new SimpleJsonSerializer()
            )
        );
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken
    )
    {
        Uri uri = request.RequestUri!;
        _requests.Enqueue(uri.AbsoluteUri);

        if (NeverResponds)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        if (_requests.Count > AnsweredImmediately)
        {
            try
            {
                await Gate.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                _ = Interlocked.Increment(ref _cancelledRequests);
                throw;
            }
        }

        HttpResponseMessage response = new(HttpStatusCode.OK)
        {
            RequestMessage = request,
        };

        if (uri.AbsolutePath == "/graphql")
        {
            GraphQLRequest = await request.Content!.ReadAsStringAsync(cancellationToken);
            response.StatusCode = GraphQLStatus;
            response.Headers.Add("X-RateLimit-Limit", "5000");
            response.Headers.Add("X-RateLimit-Remaining", "0");
            response.Headers.Add(
                "X-RateLimit-Reset",
                DateTimeOffset
                    .UtcNow.AddMinutes(10)
                    .ToUnixTimeSeconds()
                    .ToString(CultureInfo.InvariantCulture)
            );
            response.Content = new StringContent(
                GraphQLResponse,
                Encoding.UTF8,
                "application/json"
            );
            return response;
        }

        string json =
            uri.AbsolutePath.EndsWith("/repos", StringComparison.Ordinal)
                ? Page(uri, RepositoryCount, response, Repository)
            : uri.AbsolutePath.EndsWith("/events/public", StringComparison.Ordinal)
                ? Page(uri, EventCount, response, CreateEvent)
            : uri.AbsolutePath.EndsWith("/events", StringComparison.Ordinal)
                ? Page(uri, EventCount + PrivateEventCount, response, CreateEvent)
            : UserJson;

        response.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return response;
    }

    private static object Repository(int number)
    {
        return new { id = number, stargazers_count = 1 };
    }

    private static object Event(int number)
    {
        return new
        {
            id = number.ToString(CultureInfo.InvariantCulture),
            type = "WatchEvent",
            created_at = DateTimeOffset.UtcNow.AddDays(-1),
        };
    }

    private static string Page(
        Uri uri,
        int total,
        HttpResponseMessage response,
        Func<int, object> item
    )
    {
        NameValueCollection query = HttpUtility.ParseQueryString(uri.Query);
        int pageSize = Math.Min(
            int.Parse(
                query["per_page"]
                    ?? DefaultPageSize.ToString(CultureInfo.InvariantCulture),
                CultureInfo.InvariantCulture
            ),
            MaxPageSize
        );
        int page = int.Parse(query["page"] ?? "1", CultureInfo.InvariantCulture);

        if (page * pageSize < total)
        {
            query["page"] = (page + 1).ToString(CultureInfo.InvariantCulture);
            string next = $"{uri.GetLeftPart(UriPartial.Path)}?{query}";
            response.Headers.Add("Link", $"<{next}>; rel=\"next\"");
        }

        int skipped = (page - 1) * pageSize;
        return JsonSerializer.Serialize(
            Enumerable
                .Range(skipped + 1, Math.Clamp(total - skipped, 0, pageSize))
                .Select(item)
        );
    }
}
