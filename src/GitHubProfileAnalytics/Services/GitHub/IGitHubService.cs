using GitHubProfileAnalytics.DTOs.GitHub;

namespace GitHubProfileAnalytics.Services.GitHub;

public interface IGitHubService
{
    public Task<GitHubProfileDto> GetProfileAsync(string username);

    /// <summary>
    /// Number of commits GitHub credits to the user in the period, as on the
    /// contribution graph of the profile page, in public repositories only.
    /// </summary>
    public Task<int> GetCommitCountAsync(
        string username,
        DateTimeOffset from,
        DateTimeOffset to
    );
}
