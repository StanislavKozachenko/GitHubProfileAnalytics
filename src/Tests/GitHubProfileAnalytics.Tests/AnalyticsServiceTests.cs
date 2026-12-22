using System.Runtime.CompilerServices;
using GitHubProfileAnalytics.DTOs.Analytics;
using GitHubProfileAnalytics.DTOs.GitHub;
using GitHubProfileAnalytics.Services.Analytics;
using GitHubProfileAnalytics.Services.GitHub;
using NSubstitute;
using Octokit;

namespace GitHubProfileAnalytics.Tests;

public sealed class AnalyticsServiceTests
{
    private static AnalyticsService CreateSut(
        GitHubProfileDto profile,
        List<Repository> repos,
        List<Activity> events
    )
    {
        IGitHubService gitHubService = Substitute.For<IGitHubService>();
        _ = gitHubService.GetProfileAsync(Arg.Any<string>()).Returns(profile);

        return CreateSut(gitHubService, repos, events);
    }

    private static AnalyticsService CreateSut(
        IGitHubService gitHubService,
        List<Repository> repos,
        List<Activity> events
    )
    {
        IGitHubClient gitHubClient = Substitute.For<IGitHubClient>();
        _ = gitHubClient
            .Repository.GetAllForUser(Arg.Any<string>(), Arg.Any<ApiOptions>())
            .Returns((IReadOnlyList<Repository>)repos);
        _ = gitHubClient
            .Activity.Events.GetAllUserPerformedPublic(
                Arg.Any<string>(),
                Arg.Any<ApiOptions>()
            )
            .Returns((IReadOnlyList<Activity>)events);

        return new AnalyticsService(gitHubService, gitHubClient);
    }

    private static Repository CreateRepo(
        int stars = 0,
        int forks = 0,
        string? language = null
    )
    {
        var repo = (Repository)RuntimeHelpers.GetUninitializedObject(typeof(Repository));
        Set(repo, "StargazersCount", stars);
        Set(repo, "ForksCount", forks);
        Set(repo, "Language", language);
        return repo;
    }

    private static Activity CreateEvent(
        string type,
        DateTimeOffset? createdAt = null,
        ActivityPayload? payload = null
    )
    {
        var activity = (Activity)RuntimeHelpers.GetUninitializedObject(typeof(Activity));
        Set(activity, "Type", type);
        Set(activity, "CreatedAt", createdAt ?? DateTimeOffset.UtcNow);
        Set(activity, "Payload", payload);
        return activity;
    }

    private static Activity PullRequestEvent(string action)
    {
        var payload = new PullRequestEventPayload();
        Set(payload, "Action", action);
        return CreateEvent("PullRequestEvent", payload: payload);
    }

    private static Activity IssuesEvent(string action)
    {
        var payload = new IssueEventPayload();
        Set(payload, "Action", action);
        return CreateEvent("IssuesEvent", payload: payload);
    }

    private static void Set(object obj, string name, object? value)
    {
        obj.GetType().GetProperty(name)!.SetValue(obj, value);
    }

    private static GitHubProfileDto CreateProfile(
        int followers = 0,
        int following = 0,
        int publicRepos = 0,
        DateTimeOffset? createdAt = null
    )
    {
        return new GitHubProfileDto(
            string.Empty,
            string.Empty,
            string.Empty,
            string.Empty,
            publicRepos,
            followers,
            following,
            createdAt ?? DateTimeOffset.UtcNow.AddDays(-365).AddHours(-1)
        );
    }

    [Fact]
    public async Task CalculatesAccountAgeDaysCorrectly()
    {
        DateTimeOffset createdAt = DateTimeOffset.UtcNow.AddDays(-100).AddHours(-1);
        AnalyticsService sut = CreateSut(CreateProfile(createdAt: createdAt), [], []);

        GitHubAnalyticsDto result = await sut.GetAnalyticsAsync("user");

        Assert.Equal(100, result.Profile.AccountAgeDays);
    }

    [Theory]
    [InlineData(10, 5, 2.0)]
    [InlineData(0, 5, 0.0)]
    [InlineData(7, 3, 2.33)]
    public async Task CalculatesFollowerRatioCorrectly(
        int followers,
        int following,
        double expected
    )
    {
        AnalyticsService sut = CreateSut(
            CreateProfile(followers: followers, following: following),
            [],
            []
        );

        GitHubAnalyticsDto result = await sut.GetAnalyticsAsync("user");

        Assert.Equal(expected, result.Profile.FollowerRatio);
    }

    [Fact]
    public async Task ReturnsFollowersAsFollowerRatioWhenFollowingIsZero()
    {
        AnalyticsService sut = CreateSut(
            CreateProfile(followers: 15, following: 0),
            [],
            []
        );

        GitHubAnalyticsDto result = await sut.GetAnalyticsAsync("user");

        Assert.Equal(15.0, result.Profile.FollowerRatio);
    }

    [Theory]
    [InlineData(365, 365, 365.0)]
    [InlineData(10, 365, 10.0)]
    [InlineData(5, 730, 2.5)]
    public async Task CalculatesReposPerYearCorrectly(
        int publicRepos,
        int ageDays,
        double expected
    )
    {
        DateTimeOffset createdAt = DateTimeOffset.UtcNow.AddDays(-ageDays).AddHours(-1);
        AnalyticsService sut = CreateSut(
            CreateProfile(publicRepos: publicRepos, createdAt: createdAt),
            [],
            []
        );

        GitHubAnalyticsDto result = await sut.GetAnalyticsAsync("user");

        Assert.Equal(expected, result.Profile.ReposPerYear);
    }

    [Fact]
    public async Task ReturnsZeroReposPerYearWhenAccountAgeIsZero()
    {
        AnalyticsService sut = CreateSut(
            CreateProfile(publicRepos: 10, createdAt: DateTimeOffset.UtcNow),
            [],
            []
        );

        GitHubAnalyticsDto result = await sut.GetAnalyticsAsync("user");

        Assert.Equal(0, result.Profile.ReposPerYear);
    }

    [Fact]
    public async Task CalculatesTotalStarsCorrectly()
    {
        var repos = new List<Repository>
        {
            CreateRepo(stars: 3),
            CreateRepo(stars: 5),
            CreateRepo(stars: 2),
        };
        AnalyticsService sut = CreateSut(CreateProfile(), repos, []);

        GitHubAnalyticsDto result = await sut.GetAnalyticsAsync("user");

        Assert.Equal(10, result.Repositories.TotalStars);
    }

    [Fact]
    public async Task CalculatesTotalForksCorrectly()
    {
        var repos = new List<Repository>
        {
            CreateRepo(forks: 1),
            CreateRepo(forks: 4),
            CreateRepo(forks: 2),
        };
        AnalyticsService sut = CreateSut(CreateProfile(), repos, []);

        GitHubAnalyticsDto result = await sut.GetAnalyticsAsync("user");

        Assert.Equal(7, result.Repositories.TotalForks);
    }

    [Fact]
    public async Task CalculatesAverageStarsPerRepoCorrectly()
    {
        var repos = new List<Repository>
        {
            CreateRepo(stars: 3),
            CreateRepo(stars: 5),
            CreateRepo(stars: 4),
        };
        AnalyticsService sut = CreateSut(CreateProfile(), repos, []);

        GitHubAnalyticsDto result = await sut.GetAnalyticsAsync("user");

        Assert.Equal(4.0, result.Repositories.AverageStarsPerRepo);
    }

    [Fact]
    public async Task ReturnsZeroAverageStarsWhenNoRepos()
    {
        AnalyticsService sut = CreateSut(CreateProfile(), [], []);

        GitHubAnalyticsDto result = await sut.GetAnalyticsAsync("user");

        Assert.Equal(0, result.Repositories.AverageStarsPerRepo);
    }

    [Fact]
    public async Task CalculatesTopLanguagePercentagesCorrectly()
    {
        var repos = new List<Repository>
        {
            CreateRepo(language: "C#"),
            CreateRepo(language: "C#"),
            CreateRepo(language: "C#"),
            CreateRepo(language: "TypeScript"),
        };
        AnalyticsService sut = CreateSut(CreateProfile(), repos, []);

        GitHubAnalyticsDto result = await sut.GetAnalyticsAsync("user");

        LanguageStat csharp = result.Repositories.TopLanguages.Single(l =>
            l.Name == "C#"
        );
        LanguageStat ts = result.Repositories.TopLanguages.Single(l =>
            l.Name == "TypeScript"
        );
        Assert.Equal(75.0, csharp.Percent);
        Assert.Equal(25.0, ts.Percent);
    }

    [Fact]
    public async Task LimitsTopLanguagesToFive()
    {
        var repos = Enumerable
            .Range(1, 6)
            .Select(i => CreateRepo(language: $"Lang{i}"))
            .ToList();
        AnalyticsService sut = CreateSut(CreateProfile(), repos, []);

        GitHubAnalyticsDto result = await sut.GetAnalyticsAsync("user");

        Assert.Equal(5, result.Repositories.TopLanguages.Count);
    }

    [Fact]
    public async Task OrdersTopLanguagesByPercentDescending()
    {
        var repos = new List<Repository>
        {
            CreateRepo(language: "C#"),
            CreateRepo(language: "C#"),
            CreateRepo(language: "TypeScript"),
        };
        AnalyticsService sut = CreateSut(CreateProfile(), repos, []);

        GitHubAnalyticsDto result = await sut.GetAnalyticsAsync("user");

        Assert.Equal("C#", result.Repositories.TopLanguages[0].Name);
    }

    [Fact]
    public async Task CalculatesTotalEventsCorrectly()
    {
        var events = new List<Activity>
        {
            CreateEvent("PushEvent"),
            CreateEvent("PullRequestEvent"),
            CreateEvent("IssuesEvent"),
        };
        AnalyticsService sut = CreateSut(CreateProfile(), [], events);

        GitHubAnalyticsDto result = await sut.GetAnalyticsAsync("user");

        Assert.Equal(3, result.Activity.TotalEvents);
    }

    [Fact]
    public async Task CountsCommitsOfTheLast30Days()
    {
        IGitHubService gitHubService = Substitute.For<IGitHubService>();
        _ = gitHubService.GetProfileAsync("user").Returns(CreateProfile());
        DateTimeOffset from = default;
        DateTimeOffset to = default;
        _ = gitHubService
            .GetCommitCountAsync(
                "user",
                Arg.Do<DateTimeOffset>(value => from = value),
                Arg.Do<DateTimeOffset>(value => to = value)
            )
            .Returns(42);
        AnalyticsService sut = CreateSut(gitHubService, [], []);

        GitHubAnalyticsDto result = await sut.GetAnalyticsAsync("user");

        Assert.Equal(42, result.Activity.Commits);
        Assert.Equal(TimeSpan.FromDays(30), to - from);
        Assert.InRange(
            DateTimeOffset.UtcNow - to,
            TimeSpan.Zero,
            TimeSpan.FromMinutes(1)
        );
    }

    [Fact]
    public async Task CountsOnlyOpenedPullRequests()
    {
        var events = new List<Activity>
        {
            PullRequestEvent("opened"),
            PullRequestEvent("opened"),
            PullRequestEvent("labeled"),
            PullRequestEvent("assigned"),
            PullRequestEvent("merged"),
            PullRequestEvent("closed"),
            PullRequestEvent("reopened"),
            IssuesEvent("opened"),
            CreateEvent("PushEvent"),
        };
        AnalyticsService sut = CreateSut(CreateProfile(), [], events);

        GitHubAnalyticsDto result = await sut.GetAnalyticsAsync("user");

        Assert.Equal(2, result.Activity.PullRequests);
    }

    [Fact]
    public async Task CountsReviewEventsCorrectly()
    {
        var events = new List<Activity>
        {
            CreateEvent("PullRequestReviewEvent"),
            CreateEvent("PullRequestReviewEvent"),
            CreateEvent("PullRequestReviewEvent"),
        };
        AnalyticsService sut = CreateSut(CreateProfile(), [], events);

        GitHubAnalyticsDto result = await sut.GetAnalyticsAsync("user");

        Assert.Equal(3, result.Activity.Reviews);
    }

    [Fact]
    public async Task CountsOnlyOpenedIssues()
    {
        var events = new List<Activity>
        {
            IssuesEvent("opened"),
            IssuesEvent("labeled"),
            IssuesEvent("assigned"),
            IssuesEvent("closed"),
            IssuesEvent("reopened"),
            PullRequestEvent("opened"),
        };
        AnalyticsService sut = CreateSut(CreateProfile(), [], events);

        GitHubAnalyticsDto result = await sut.GetAnalyticsAsync("user");

        Assert.Equal(1, result.Activity.Issues);
    }

    [Theory]
    [InlineData("PullRequestEvent", 2, 0)]
    [InlineData("IssuesEvent", 0, 2)]
    public async Task ReadsTheActionFromTheAnswerOfGitHub(
        string type,
        int pullRequests,
        int issues
    )
    {
        string[] actions = ["opened", "labeled", "opened", "merged", "closed"];
        using var api = new FakeGitHubApi
        {
            EventCount = actions.Length,
            CreateEvent = number => new
            {
                id = "1",
                type,
                payload = new { action = actions[number - 1] },
                created_at = "2026-12-01T00:00:00Z",
            },
        };
        GitHubClient client = api.CreateClient();
        var sut = new AnalyticsService(new GitHubService(client), client);

        GitHubAnalyticsDto result = await sut.GetAnalyticsAsync("user");

        Assert.Equal(actions.Length, result.Activity.TotalEvents);
        Assert.Equal(pullRequests, result.Activity.PullRequests);
        Assert.Equal(issues, result.Activity.Issues);
    }

    /// <summary>Midnight of the Monday of the current week.</summary>
    private static DateTimeOffset ThisMonday()
    {
        DateTime today = DateTime.UtcNow.Date;
        return new DateTimeOffset(
            today.AddDays(-((int)today.DayOfWeek + 6) % 7),
            TimeSpan.Zero
        );
    }

    private static DateOnly WeekBefore(DateTimeOffset monday, int weeks)
    {
        return DateOnly.FromDateTime(monday.UtcDateTime).AddDays(-7 * weeks);
    }

    private static async Task<IReadOnlyList<ContributionWeek>> GetGraphAsync(
        IEnumerable<DateTimeOffset> eventTimes
    )
    {
        AnalyticsService sut = CreateSut(
            CreateProfile(),
            [],
            [.. eventTimes.Select(time => CreateEvent("IssuesEvent", createdAt: time))]
        );
        return (await sut.GetAnalyticsAsync("user")).ContributionGraph;
    }

    [Fact]
    public async Task CountsEventsFromMondayToSundayInOneWeek()
    {
        DateTimeOffset monday = ThisMonday().AddDays(-14);

        IReadOnlyList<ContributionWeek> graph = await GetGraphAsync([
            monday.AddTicks(-1),
            monday,
            monday.AddDays(2),
            monday.AddDays(7).AddTicks(-1),
            monday.AddDays(7),
        ]);

        Assert.Equal(1, graph.Single(w => w.Week == WeekBefore(monday, 1)).Count);
        Assert.Equal(3, graph.Single(w => w.Week == WeekBefore(monday, 0)).Count);
        Assert.Equal(1, graph.Single(w => w.Week == WeekBefore(monday, -1)).Count);
        Assert.Equal(5, graph.Sum(w => w.Count));
    }

    [Fact]
    public async Task GraphCoversEveryWeekOfThePeriodInOrder()
    {
        DateTimeOffset monday = ThisMonday();

        IReadOnlyList<ContributionWeek> graph = await GetGraphAsync([
            monday,
            monday.AddDays(-14),
        ]);

        // 30 days before Monday or Tuesday are in the fifth week before, otherwise in
        // the fourth.
        int weeksBefore = (DateTimeOffset.UtcNow - monday).TotalDays < 2 ? 5 : 4;
        Assert.Equal(
            Enumerable
                .Range(0, weeksBefore + 1)
                .Reverse()
                .Select(weeks => (WeekBefore(monday, weeks), weeks is 0 or 2 ? 1 : 0)),
            graph.Select(week => (week.Week, week.Count))
        );
    }

    [Fact]
    public async Task GraphOfAUserWithoutEventsHasOnlyEmptyWeeks()
    {
        IReadOnlyList<ContributionWeek> graph = await GetGraphAsync([]);

        Assert.InRange(graph.Count, 5, 6);
        Assert.All(graph, week => Assert.Equal(0, week.Count));
        Assert.Equal(WeekBefore(ThisMonday(), 0), graph[^1].Week);
    }

    [Fact]
    public async Task GraphIncludesEventsOlderThanThePeriod()
    {
        DateTimeOffset monday = ThisMonday().AddDays(-49);

        IReadOnlyList<ContributionWeek> graph = await GetGraphAsync([monday]);

        Assert.Equal((WeekBefore(monday, 0), 1), (graph[0].Week, graph[0].Count));
        Assert.Equal(8, graph.Count);
    }

    [Theory]
    [InlineData(299, false)]
    [InlineData(300, true)]
    public async Task GraphOfAFullEventListStartsWithItsOldestEvent(
        int events,
        bool startsWithOldest
    )
    {
        DateTimeOffset monday = ThisMonday().AddDays(-14);

        IReadOnlyList<ContributionWeek> graph = await GetGraphAsync(
            Enumerable.Repeat(monday, events)
        );

        Assert.Equal(startsWithOldest, graph[0].Week == WeekBefore(monday, 0));
        Assert.Equal(startsWithOldest, graph.Count == 3);
        Assert.Equal(0, graph[^1].Count);
        Assert.Equal(events, graph.Sum(w => w.Count));
    }
}
