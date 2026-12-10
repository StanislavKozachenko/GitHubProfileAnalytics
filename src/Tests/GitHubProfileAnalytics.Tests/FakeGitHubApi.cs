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

    /// <summary>Number of repositories the user has.</summary>
    public int RepositoryCount { get; init; }

    /// <summary>Number of events the user has performed.</summary>
    public int EventCount { get; init; }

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

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken
    )
    {
        Uri uri = request.RequestUri!;
        _requests.Enqueue(uri.AbsoluteUri);

        HttpResponseMessage response = new(HttpStatusCode.OK)
        {
            RequestMessage = request,
        };
        string json;
        if (uri.AbsolutePath.EndsWith("/repos", StringComparison.Ordinal))
        {
            json = Page(uri, RepositoryCount, response, i => new
            {
                id = i,
                stargazers_count = 1,
            });
        }
        else if (uri.AbsolutePath.EndsWith("/events", StringComparison.Ordinal))
        {
            json = Page(uri, EventCount, response, i => new
            {
                id = i.ToString(CultureInfo.InvariantCulture),
                type = "WatchEvent",
                created_at = "2020-01-01T00:00:00Z",
            });
        }
        else
        {
            json = UserJson;
        }

        response.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return Task.FromResult(response);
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
