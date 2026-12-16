namespace GitHubProfileAnalytics.Exceptions;

/// <summary>
/// The requested username cannot belong to a GitHub account, so GitHub is not
/// asked about it. Reported to the client as a bad request.
/// </summary>
public sealed class InvalidGitHubUsernameException : Exception
{
    public InvalidGitHubUsernameException()
        : base("Not a valid GitHub username") { }

    public InvalidGitHubUsernameException(string message)
        : base(message) { }

    public InvalidGitHubUsernameException(string message, Exception innerException)
        : base(message, innerException) { }
}
