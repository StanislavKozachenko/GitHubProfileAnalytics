using GitHubProfileAnalytics.Extensions;
using Octokit;
using Octokit.Internal;

namespace GitHubProfileAnalytics.Services.GitHub;

public static class GitHubClientFactory
{
    /// <summary>
    /// Creates the client for the GitHub API with the configured token and request
    /// timeout. Octokit's own timeout is 100 seconds.
    /// </summary>
    public static GitHubClient Create(
        IConfiguration configuration,
        Func<HttpMessageHandler>? createHandler = null
    )
    {
        var connection = new Connection(
            new ProductHeaderValue("GitHubProfileAnalytics"),
            new HttpClientAdapter(
                createHandler ?? HttpMessageHandlerFactory.CreateDefault
            )
        )
        {
            Credentials = new Credentials(configuration.GetRequired("GitHub:Token")),
        };
        connection.SetRequestTimeout(configuration.GetGitHubTimeout());
        return new GitHubClient(connection);
    }
}
