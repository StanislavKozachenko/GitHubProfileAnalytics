namespace GitHubProfileAnalytics.Exceptions;

/// <summary>
/// The requested username cannot belong to a GitHub account, so GitHub is not
/// asked about it. Reported to the client the same way as an unknown user.
/// </summary>
public sealed class GitHubUserNotFoundException : Exception
{
    public GitHubUserNotFoundException()
        : base("GitHub user does not exist") { }

    public GitHubUserNotFoundException(string message)
        : base(message) { }

    public GitHubUserNotFoundException(string message, Exception innerException)
        : base(message, innerException) { }
}
