using GitHubProfileAnalytics.DTOs.Analytics;
using GitHubProfileAnalytics.Services.Analytics;
using GitHubProfileAnalytics.Services.GitHub;
using Octokit;

namespace GitHubProfileAnalytics.Tests;

public sealed class UnreadableEventTests
{
    private static async Task<GitHubAnalyticsDto> GetAnalyticsAsync(
        params object[] events
    )
    {
        using var gitHub = new FakeGitHubApi
        {
            EventCount = events.Length,
            CreateEvent = number => events[number - 1],
        };
        GitHubClient client = gitHub.CreateClient();
        var sut = new AnalyticsService(new GitHubService(client), client);

        return await sut.GetAnalyticsAsync("octocat");
    }

    private static object Event(DateTimeOffset? createdAt, object? payload = null)
    {
        return new
        {
            id = "1",
            type = "PullRequestEvent",
            created_at = createdAt,
            payload,
        };
    }

    [Fact]
    public async Task PullRequestOfADeletedForkIsCounted()
    {
        object payload = new
        {
            action = "opened",
            number = 1,
            pull_request = new
            {
                id = 1,
                head = new { repo = new { id = (long?)null, name = (string?)null } },
            },
        };

        DateTimeOffset now = DateTimeOffset.UtcNow;

        GitHubAnalyticsDto analytics = await GetAnalyticsAsync(
            Event(now, payload),
            Event(now.AddDays(-7))
        );

        Assert.Equal(2, analytics.Activity.TotalEvents);
        Assert.Equal(1, analytics.ContributionGraph[^1].Count);
        Assert.Equal(2, analytics.ContributionGraph.Sum(w => w.Count));
    }

    [Fact]
    public async Task EventWithoutADateIsSkipped()
    {
        GitHubAnalyticsDto analytics = await GetAnalyticsAsync(
            Event(null),
            Event(DateTimeOffset.UtcNow)
        );

        Assert.Equal(1, analytics.Activity.TotalEvents);
        Assert.Equal(1, analytics.ContributionGraph.Sum(w => w.Count));
    }
}
