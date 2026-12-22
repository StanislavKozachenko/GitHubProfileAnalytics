using GitHubProfileAnalytics.DTOs.GitHub;

namespace GitHubProfileAnalytics.Services.GitHub;

public interface IGitHubService
{
    public Task<GitHubProfileDto> GetProfileAsync(string username);

    /// <summary>
    /// Times of the public events GitHub lists for the user, newest first. Private
    /// events are left out even if the token belongs to the user.
    /// </summary>
    public Task<IReadOnlyList<DateTimeOffset>> GetPublicEventTimesAsync(string username);

    /// <summary>
    /// Number of contributions GitHub credits to the user in the period, as on the
    /// contribution graph of the profile page, in public repositories only. GitHub
    /// counts whole days: the first and the last day of the period are included.
    /// </summary>
    public Task<ContributionCounts> GetContributionCountsAsync(
        string username,
        DateTimeOffset from,
        DateTimeOffset to
    );
}
