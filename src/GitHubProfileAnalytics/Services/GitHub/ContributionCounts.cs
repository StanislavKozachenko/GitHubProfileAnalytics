namespace GitHubProfileAnalytics.Services.GitHub;

/// <summary>Contributions of a user to public repositories in a period.</summary>
/// <param name="Commits">Commits, mainly those on default branches.</param>
/// <param name="PullRequests">Opened pull requests.</param>
/// <param name="Reviews">Reviewed pull requests, however often each was reviewed.</param>
/// <param name="Issues">Opened issues.</param>
public sealed record ContributionCounts(
    int Commits,
    int PullRequests,
    int Reviews,
    int Issues
)
{
    public static readonly ContributionCounts None = new(0, 0, 0, 0);
}
