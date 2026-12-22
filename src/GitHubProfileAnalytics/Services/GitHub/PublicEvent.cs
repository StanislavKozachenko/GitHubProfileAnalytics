namespace GitHubProfileAnalytics.Services.GitHub;

/// <summary>
/// The part of a GitHub event the application needs. Octokit's own type also reads the
/// payload and fails when a number in it is null, for example the ID of a deleted fork.
/// </summary>
internal sealed class PublicEvent
{
    public DateTimeOffset? CreatedAt { get; set; }
}
