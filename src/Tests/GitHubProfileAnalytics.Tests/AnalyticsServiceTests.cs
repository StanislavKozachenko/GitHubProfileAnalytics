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
        List<DateTimeOffset> events
    )
    {
        IGitHubService gitHubService = Substitute.For<IGitHubService>();
        _ = gitHubService.GetProfileAsync(Arg.Any<string>()).Returns(profile);
        _ = gitHubService
            .GetContributionCountsAsync(
                Arg.Any<string>(),
                Arg.Any<DateTimeOffset>(),
                Arg.Any<DateTimeOffset>()
            )
            .Returns(ContributionCounts.None);

        return CreateSut(gitHubService, repos, events);
    }

    private static AnalyticsService CreateSut(
        IGitHubService gitHubService,
        List<Repository> repos,
        List<DateTimeOffset> events
    )
    {
        IGitHubClient gitHubClient = Substitute.For<IGitHubClient>();
        _ = gitHubClient
            .Repository.GetAllForUser(Arg.Any<string>(), Arg.Any<ApiOptions>())
            .Returns((IReadOnlyList<Repository>)repos);
        _ = gitHubService.GetPublicEventTimesAsync(Arg.Any<string>()).Returns(events);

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
        DateTimeOffset now = DateTimeOffset.UtcNow;
        AnalyticsService sut = CreateSut(CreateProfile(), [], [now, now, now]);

        GitHubAnalyticsDto result = await sut.GetAnalyticsAsync("user");

        Assert.Equal(3, result.Activity.TotalEvents);
    }

    [Fact]
    public async Task CountsContributionsOfTheLast30Days()
    {
        IGitHubService gitHubService = Substitute.For<IGitHubService>();
        _ = gitHubService.GetProfileAsync("user").Returns(CreateProfile());
        DateTimeOffset from = default;
        DateTimeOffset to = default;
        _ = gitHubService
            .GetContributionCountsAsync(
                "user",
                Arg.Do<DateTimeOffset>(value => from = value),
                Arg.Do<DateTimeOffset>(value => to = value)
            )
            .Returns(new ContributionCounts(42, 7, 5, 3));
        AnalyticsService sut = CreateSut(
            gitHubService,
            [],
            [DateTimeOffset.UtcNow, DateTimeOffset.UtcNow]
        );

        GitHubAnalyticsDto result = await sut.GetAnalyticsAsync("user");

        Assert.Equal(2, result.Activity.TotalEvents);
        Assert.Equal(42, result.Activity.Commits);
        Assert.Equal(7, result.Activity.PullRequests);
        Assert.Equal(5, result.Activity.Reviews);
        Assert.Equal(3, result.Activity.Issues);
        Assert.Equal(TimeSpan.FromDays(30), to - from);
        Assert.InRange(
            DateTimeOffset.UtcNow - to,
            TimeSpan.Zero,
            TimeSpan.FromMinutes(1)
        );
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
        AnalyticsService sut = CreateSut(CreateProfile(), [], [.. eventTimes]);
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

    /// <summary>Week of the first day of the 30-day window.</summary>
    private static DateOnly FirstWeek()
    {
        DateTime firstDay = DateTime.UtcNow.Date.AddDays(-30);
        return DateOnly.FromDateTime(
            firstDay.AddDays(-((int)firstDay.DayOfWeek + 6) % 7)
        );
    }

    [Fact]
    public async Task OldStrayEventAddsNoWeeksToTheGraph()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;

        IReadOnlyList<ContributionWeek> graph = await GetGraphAsync([
            now,
            now.AddYears(-5),
            now,
        ]);

        Assert.Equal(FirstWeek(), graph[0].Week);
        Assert.Equal(2, graph[^1].Count);
        Assert.Equal(2, graph.Sum(w => w.Count));
    }

    [Theory]
    [InlineData(286)]
    [InlineData(299)]
    [InlineData(300)]
    public async Task GraphOfACutOffListStartsWhereTheListEnds(int events)
    {
        DateTimeOffset monday = ThisMonday().AddDays(-14);
        DateTimeOffset[] times = [.. Enumerable.Repeat(monday, events)];
        times[events / 2] = monday.AddYears(-5);
        times[^2] = monday.AddDays(-10);

        IReadOnlyList<ContributionWeek> graph = await GetGraphAsync(times);

        Assert.Equal(
            [(WeekBefore(monday, 0), events - 2), (WeekBefore(monday, -1), 0)],
            graph.Take(2).Select(w => (w.Week, w.Count))
        );
        Assert.Equal(3, graph.Count);
    }

    [Fact]
    public async Task ManyMisdatedLastEventsDoNotMoveTheEndOfACutOffList()
    {
        DateTimeOffset monday = ThisMonday().AddDays(-7);
        DateTimeOffset[] times = [.. Enumerable.Repeat(monday, 300)];
        Array.Fill(times, monday.AddDays(-7), 296, 4);

        IReadOnlyList<ContributionWeek> graph = await GetGraphAsync(times);

        Assert.Equal(WeekBefore(monday, 0), graph[0].Week);
    }

    [Fact]
    public async Task FewNewerLastEventsDoNotHideTheWeekACutOffListEndsIn()
    {
        DateTimeOffset monday = ThisMonday().AddDays(-7);
        DateTimeOffset[] times = [.. Enumerable.Repeat(monday, 300)];
        Array.Fill(times, monday.AddHours(-1), 250, 50);
        Array.Fill(times, monday, 295, 3);

        IReadOnlyList<ContributionWeek> graph = await GetGraphAsync(times);

        Assert.Equal((WeekBefore(monday, 1), 47), (graph[0].Week, graph[0].Count));
    }

    [Theory]
    [InlineData(269, true)]
    [InlineData(270, false)]
    public async Task OnlyAnAlmostFullListCountsAsCutOff(int events, bool coversPeriod)
    {
        IReadOnlyList<ContributionWeek> graph = await GetGraphAsync(
            Enumerable.Repeat(ThisMonday(), events)
        );

        Assert.Equal(coversPeriod, graph[0].Week == FirstWeek());
        Assert.Equal(coversPeriod, graph.Count > 1);
        Assert.Equal(events, graph[^1].Count);
    }

    [Fact]
    public async Task FullListReachingBeyondThePeriodAddsNoWeeks()
    {
        IReadOnlyList<ContributionWeek> graph = await GetGraphAsync(
            Enumerable.Repeat(DateTimeOffset.UtcNow.AddDays(-45), 300)
        );

        Assert.Equal(FirstWeek(), graph[0].Week);
        Assert.All(graph, week => Assert.Equal(0, week.Count));
    }

    [Fact]
    public async Task GraphCountsTheWholeFirstDayOfThePeriodButNothingBefore()
    {
        var firstDay = new DateTimeOffset(
            DateTime.UtcNow.Date.AddDays(-30),
            TimeSpan.Zero
        );

        IReadOnlyList<ContributionWeek> graph = await GetGraphAsync([
            firstDay,
            firstDay.AddTicks(-1),
        ]);

        Assert.Equal((FirstWeek(), 1), (graph[0].Week, graph[0].Count));
        Assert.Equal(1, graph.Sum(w => w.Count));
    }

    [Fact]
    public async Task GraphOfAnInactiveUserCoversOnlyThePeriod()
    {
        IReadOnlyList<ContributionWeek> graph = await GetGraphAsync([
            DateTimeOffset.UtcNow.AddDays(-60),
        ]);

        Assert.Equal(FirstWeek(), graph[0].Week);
        Assert.Equal(WeekBefore(ThisMonday(), 0), graph[^1].Week);
        Assert.All(graph, week => Assert.Equal(0, week.Count));
    }
}
