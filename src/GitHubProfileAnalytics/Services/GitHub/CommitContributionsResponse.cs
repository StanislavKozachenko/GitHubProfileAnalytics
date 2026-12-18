namespace GitHubProfileAnalytics.Services.GitHub;

/// <summary>
/// Answer of the GitHub GraphQL API to the query in <see cref="GitHubService"/>.
/// </summary>
internal sealed record CommitContributionsResponse(
    CommitContributionsResponse.QueryData? Data,
    IReadOnlyList<CommitContributionsResponse.Error>? Errors
)
{
    internal sealed record QueryData(UserNode? User);

    internal sealed record UserNode(Contributions ContributionsCollection);

    internal sealed record Contributions(
        int TotalCommitContributions,
        IReadOnlyList<RepositoryContributions> CommitContributionsByRepository
    );

    internal sealed record RepositoryContributions(
        RepositoryNode Repository,
        ContributionCount Contributions
    );

    internal sealed record RepositoryNode(bool IsPrivate);

    internal sealed record ContributionCount(int TotalCount);

    internal sealed record Error(string? Type, string? Message);
}
