using GitHubProfileAnalytics.Exceptions;

namespace GitHubProfileAnalytics.Services.GitHub;

public static class GitHubUsername
{
    /// <summary>
    /// Whether the value can be a GitHub login: ASCII letters, digits and hyphens,
    /// plus the underscore of managed user accounts ("mona_acme") and the brackets
    /// of app accounts ("dependabot[bot]").
    /// </summary>
    /// <remarks>
    /// The username becomes a path segment of the request to the GitHub API.
    /// Anything else, such as "../orgs/acme" or "octocat?page=2", would address a
    /// different endpoint with the application's token.
    /// </remarks>
    public static bool IsValid(string? username)
    {
        return !string.IsNullOrEmpty(username)
            && username.All(c =>
                char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '[' or ']'
            );
    }

    public static void EnsureValid(string? username)
    {
        if (!IsValid(username))
        {
            throw new InvalidGitHubUsernameException();
        }
    }
}
