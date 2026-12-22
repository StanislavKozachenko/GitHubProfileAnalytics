using GitHubProfileAnalytics.DTOs.Analytics;
using GitHubProfileAnalytics.DTOs.GitHub;
using GitHubProfileAnalytics.Services.GitHub;
using Octokit;

namespace GitHubProfileAnalytics.Services.Analytics;

public class AnalyticsService(IGitHubService gitHubService, IGitHubClient gitHubClient)
    : IAnalyticsService
{
    // The largest page GitHub serves. Octokit's default leaves the choice to
    // GitHub, which then returns 30 items per request.
    private static readonly ApiOptions LargestPage = new() { PageSize = 100 };

    // GitHub lists events of the past 30 days. Commits are counted over the same
    // period, so that all activity metrics describe the same time.
    private const int ActivityDays = 30;

    // GitHub lists no more events than this. What happened before the oldest one of a
    // full list is not known.
    private const int MaxListedEvents = 300;

    // GitHub also reports every label, assignment, merge and closing as an event of
    // the pull request or issue.
    private const string Opened = "opened";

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
            LargestPage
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

        // Public events only: the unrestricted list also contains private events when
        // the configured token belongs to the requested user.
        IReadOnlyList<Activity> events =
            await gitHubClient.Activity.Events.GetAllUserPerformedPublic(
                username,
                LargestPage
            );

        // Push events do not say how many commits were pushed.
        DateTimeOffset now = DateTimeOffset.UtcNow;
        int commits = await gitHubService.GetCommitCountAsync(
            username,
            now.AddDays(-ActivityDays),
            now
        );

        var activityMetrics = new ActivityMetrics(
            events.Count,
            commits,
            events.Count(e => e.Payload is PullRequestEventPayload { Action: Opened }),
            events.Count(e => e.Type == "PullRequestReviewEvent"),
            events.Count(e => e.Payload is IssueEventPayload { Action: Opened })
        );

        List<ContributionWeek> contributionGraph = CreateContributionGraph(events, now);

        return new GitHubAnalyticsDto(
            profileMetrics,
            repositoryMetrics,
            activityMetrics,
            contributionGraph
        );
    }

    /// <summary>
    /// Counts the events of every week up to the current one, including the weeks
    /// without events.
    /// </summary>
    private static List<ContributionWeek> CreateContributionGraph(
        IReadOnlyList<Activity> events,
        DateTimeOffset now
    )
    {
        Dictionary<DateOnly, int> counts = events
            .CountBy(e => GetWeek(e.CreatedAt))
            .ToDictionary();

        // Some events are a little older than the period.
        List<DateOnly> weeks = [.. counts.Keys, GetWeek(now)];
        if (events.Count < MaxListedEvents)
        {
            weeks.Add(GetWeek(now.AddDays(-ActivityDays)));
        }

        List<ContributionWeek> graph = [];
        for (DateOnly week = weeks.Min(); week <= weeks.Max(); week = week.AddDays(7))
        {
            graph.Add(new ContributionWeek(week, counts.GetValueOrDefault(week)));
        }

        return graph;
    }

    /// <summary>Monday of the week in UTC.</summary>
    private static DateOnly GetWeek(DateTimeOffset time)
    {
        DateTime date = time.UtcDateTime;
        int daysFromMonday = (date.DayOfWeek - DayOfWeek.Monday + 7) % 7;
        return DateOnly.FromDateTime(date.AddDays(-daysFromMonday));
    }
}
