using GitHubProfileAnalytics.DTOs.Analytics;
using GitHubProfileAnalytics.Services.Analytics;
using GitHubProfileAnalytics.Services.GitHub;
using Octokit;

namespace GitHubProfileAnalytics.Tests;

public sealed class GitHubPaginationTests
{
    private static async Task<(
        GitHubAnalyticsDto Analytics,
        IReadOnlyCollection<string> Requests
    )> GetAnalyticsAsync(int repositories, int events)
    {
        using var gitHub = new FakeGitHubApi
        {
            RepositoryCount = repositories,
            EventCount = events,
        };
        GitHubClient client = gitHub.CreateClient();
        var sut = new AnalyticsService(new GitHubService(client), client);

        GitHubAnalyticsDto analytics = await sut.GetAnalyticsAsync("octocat");

        return (analytics, gitHub.Requests);
    }

    [Fact]
    public async Task RepositoriesAndEventsAreRequestedInPagesOf100()
    {
        // 300 is the most events GitHub keeps for a user.
        (GitHubAnalyticsDto analytics, IReadOnlyCollection<string> requests) =
            await GetAnalyticsAsync(repositories: 250, events: 300);

        Assert.Equal(300, analytics.Activity.TotalEvents);
        Assert.Equal(8, requests.Count);
        Assert.Equal(
            [
                "https://api.github.com/users/octocat",
                "https://api.github.com/users/octocat/repos?per_page=100",
                "https://api.github.com/users/octocat/repos?per_page=100&page=2",
                "https://api.github.com/users/octocat/repos?per_page=100&page=3",
                "https://api.github.com/users/octocat/events/public?per_page=100",
                "https://api.github.com/users/octocat/events/public?per_page=100&page=2",
                "https://api.github.com/users/octocat/events/public?per_page=100&page=3",
                "https://api.github.com/graphql",
            ],
            requests
        );
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(100, 100)]
    [InlineData(101, 30)]
    [InlineData(250, 300)]
    public async Task EveryRepositoryAndEventIsCountedAcrossPages(
        int repositories,
        int events
    )
    {
        (GitHubAnalyticsDto analytics, _) = await GetAnalyticsAsync(repositories, events);

        Assert.Equal(events, analytics.Activity.TotalEvents);
        // The fake gives every repository one star.
        Assert.Equal(repositories, analytics.Repositories.TotalStars);
    }

    [Fact]
    public async Task PrivateEventsOfTheTokenOwnerAreNotCounted()
    {
        using var gitHub = new FakeGitHubApi { EventCount = 2, PrivateEventCount = 3 };
        GitHubClient client = gitHub.CreateClient();
        var sut = new AnalyticsService(new GitHubService(client), client);

        GitHubAnalyticsDto analytics = await sut.GetAnalyticsAsync("octocat");

        Assert.Equal(2, analytics.Activity.TotalEvents);
        Assert.Equal(2, analytics.ContributionGraph.Sum(week => week.Count));
    }
}
