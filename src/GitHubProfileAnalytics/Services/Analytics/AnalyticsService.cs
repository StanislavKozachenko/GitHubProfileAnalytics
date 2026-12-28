using GitHubProfileAnalytics.DTOs.Analytics;
using GitHubProfileAnalytics.DTOs.GitHub;
using GitHubProfileAnalytics.Services.GitHub;
using Octokit;

namespace GitHubProfileAnalytics.Services.Analytics;

public class AnalyticsService(IGitHubService gitHubService, IGitHubClient gitHubClient)
    : IAnalyticsService
{
    // GitHub lists events of the past 30 days. Contributions are counted over the same
    // period, so that all activity metrics describe the same time.
    private const int ActivityDays = 30;

    // GitHub lists at most 300 events and often leaves a few of them out, so a list that
    // was cut off can be shorter: 286 is the lowest number seen. What happened before the
    // end of such a list is not known.
    private const int FullEventList = 270;

    // Enough to find out where a list ends although some of its last events are misdated,
    // and few enough not to span many days if the user is not that active.
    private const int LastEvents = 9;

    public async Task<GitHubAnalyticsDto> GetAnalyticsAsync(string username)
    {
        GitHubUsername.EnsureValid(username);

        GitHubProfileDto profile = await gitHubService.GetProfileAsync(username);

        int accountAgeDays = (int)(DateTimeOffset.UtcNow - profile.CreatedAt).TotalDays;

        double followersRatio =
            profile.Following > 0
                ? Math.Round((double)profile.Followers / profile.Following, 2)
                : profile.Followers;

        double reposPerYear =
            accountAgeDays > 0
                ? Math.Round((double)profile.PublicRepos / accountAgeDays * 365, 2)
                : 0;

        var profileMetrics = new ProfileMetrics(
            accountAgeDays,
            followersRatio,
            reposPerYear
        );

        IReadOnlyList<Repository> repos = await gitHubClient.Repository.GetAllForUser(
            username,
            GitHubService.LargestPage
        );

        int totalStars = repos.Sum(r => r.StargazersCount);
        int totalForks = repos.Sum(r => r.ForksCount);
        double averageStars =
            repos.Count > 0 ? Math.Round((double)totalStars / repos.Count, 2) : 0;

        List<LanguageStat> languages =
        [
            .. repos
                .Where(r => r.Language != null)
                .GroupBy(r => r.Language)
                .Select(g => new LanguageStat(
                    g.Key,
                    Math.Round((double)g.Count() / repos.Count * 100, 1)
                ))
                .OrderByDescending(l => l.Percent)
                .Take(5),
        ];

        var repositoryMetrics = new RepositoryMetrics(
            totalStars,
            totalForks,
            averageStars,
            languages
        );

        IReadOnlyList<DateTimeOffset> events =
            await gitHubService.GetPublicEventTimesAsync(username);

        // Not counted from the events: a full list may cover only a few days, and push
        // events do not say how many commits were pushed.
        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset periodStart = now.AddDays(-ActivityDays);
        ContributionCounts contributions = await gitHubService.GetContributionCountsAsync(
            username,
            periodStart,
            now
        );

        var activityMetrics = new ActivityMetrics(
            events.Count,
            contributions.Commits,
            contributions.PullRequests,
            contributions.Reviews,
            contributions.Issues
        );

        List<ContributionWeek> contributionGraph = CreateContributionGraph(
            events,
            periodStart,
            now
        );

        return new GitHubAnalyticsDto(
            profileMetrics,
            repositoryMetrics,
            activityMetrics,
            contributionGraph
        );
    }

    /// <summary>
    /// Counts the events of every week of the period, including the weeks without events.
    /// Weeks before the end of a list that was cut off are left out.
    /// </summary>
    private static List<ContributionWeek> CreateContributionGraph(
        IReadOnlyList<DateTimeOffset> events,
        DateTimeOffset periodStart,
        DateTimeOffset now
    )
    {
        // GitHub counts contributions by whole days, so the first day is complete.
        DateTime firstDay = periodStart.UtcDateTime.Date;
        Dictionary<DateOnly, int> counts = events
            .Where(time => time.UtcDateTime >= firstDay)
            .CountBy(GetWeek)
            .ToDictionary();

        DateOnly firstWeek = GetWeek(periodStart);
        if (
            events.Count >= FullEventList
            && GetEnd(events) is var end
            && end > periodStart
        )
        {
            firstWeek = GetWeek(end);
        }

        List<ContributionWeek> graph = [];
        for (DateOnly week = firstWeek; week <= GetWeek(now); week = week.AddDays(7))
        {
            graph.Add(new ContributionWeek(week, counts.GetValueOrDefault(week)));
        }

        return graph;
    }

    /// <summary>
    /// Time the list of events, newest first, goes back to. This is not its oldest date:
    /// GitHub gives some pull request events a date long before they happened, anywhere in
    /// the list. The median of the last events ignores such dates.
    /// </summary>
    private static DateTimeOffset GetEnd(IReadOnlyList<DateTimeOffset> events)
    {
        return events.TakeLast(LastEvents).Order().ElementAt(LastEvents / 2);
    }

    /// <summary>Monday of the week in UTC.</summary>
    private static DateOnly GetWeek(DateTimeOffset time)
    {
        DateTime date = time.UtcDateTime;
        int daysFromMonday = (date.DayOfWeek - DayOfWeek.Monday + 7) % 7;
        return DateOnly.FromDateTime(date.AddDays(-daysFromMonday));
    }
}
