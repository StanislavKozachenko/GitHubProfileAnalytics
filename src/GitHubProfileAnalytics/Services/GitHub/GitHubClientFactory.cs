using GitHubProfileAnalytics.Extensions;
using Octokit;
using Octokit.Internal;

namespace GitHubProfileAnalytics.Services.GitHub;

public static class GitHubClientFactory
{
    /// <summary>
    /// Creates the client for the GitHub API with the configured token and request
    /// timeout. Octokit's own timeout is 100 seconds. Requests are also given up when
    /// the client they are made for disconnects.
    /// </summary>
    public static GitHubClient Create(
        IConfiguration configuration,
        IHttpContextAccessor httpContextAccessor,
        Func<HttpMessageHandler>? createHandler = null
    )
    {
        var connection = new Connection(
            new ProductHeaderValue("GitHubProfileAnalytics"),
            new HttpClientAdapter(() =>
                new ClientDisconnectHandler(httpContextAccessor)
                {
                    InnerHandler = createHandler?.Invoke()
                        ?? HttpMessageHandlerFactory.CreateDefault(),
                }
            )
        )
        {
            Credentials = new Credentials(configuration.GetRequired("GitHub:Token")),
        };
        connection.SetRequestTimeout(configuration.GetGitHubTimeout());
        return new GitHubClient(connection);
    }
}
