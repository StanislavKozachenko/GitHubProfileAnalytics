using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Octokit;
using Octokit.Internal;

namespace GitHubProfileAnalytics.Tests;

/// <summary>
/// Stands in for api.github.com: records every request the real Octokit client
/// sends and answers with a minimal user, or an empty list for repositories and
/// events. Nothing leaves the process.
/// </summary>
internal sealed class FakeGitHubApi : HttpMessageHandler
{
    private static readonly string UserJson = JsonSerializer.Serialize(
        new { login = "someone", created_at = "2020-01-01T00:00:00Z" }
    );

    private readonly ConcurrentQueue<string> _requests = new();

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

        bool isList =
            uri.AbsolutePath.EndsWith("/repos", StringComparison.Ordinal)
            || uri.AbsolutePath.EndsWith("/events", StringComparison.Ordinal);

        return Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    isList ? "[]" : UserJson,
                    Encoding.UTF8,
                    "application/json"
                ),
                RequestMessage = request,
            }
        );
    }
}
