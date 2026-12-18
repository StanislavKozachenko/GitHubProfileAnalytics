using System.Text.Json;
using GitHubProfileAnalytics.Data;
using GitHubProfileAnalytics.Domain;
using GitHubProfileAnalytics.DTOs.Analytics;
using GitHubProfileAnalytics.Services.Analytics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using NSubstitute;

namespace GitHubProfileAnalytics.Tests;

[Trait("Category", "Integration")]
[Collection("Database")]
public sealed class AnalyticsCacheServiceTests(DatabaseFixture fixture) : IAsyncLifetime
{
    public async Task InitializeAsync()
    {
        await fixture.TruncateAsync();
    }

    public async Task DisposeAsync()
    {
        await Task.CompletedTask;
    }

    private AppDbContext CreateDbContext()
    {
        return new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(fixture.ConnectionString)
                .Options
        );
    }

    private static IConfiguration CreateConfiguration(int ttlHours = 1)
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["AnalyticsCache:TtlHours"] = ttlHours.ToString(),
                }
            )
            .Build();
    }

    private static GitHubAnalyticsDto EmptyAnalyticsDto()
    {
        return new(
            new ProfileMetrics(0, 0, 0),
            new RepositoryMetrics(0, 0, 0, []),
            new ActivityMetrics(0, 0, 0, 0, 0),
            []
        );
    }

    [Fact]
    public async Task ReturnsCachedAnalyticsWithoutCallingAnalyticsService()
    {
        AppDbContext db = CreateDbContext();
        IAnalyticsService analyticsService = Substitute.For<IAnalyticsService>();
        IConfiguration config = CreateConfiguration();

        var cached = new AnalyticsCache(
            Guid.NewGuid(),
            "testuser",
            JsonSerializer.Serialize(EmptyAnalyticsDto()),
            DateTimeOffset.UtcNow
        );

        _ = db.AnalyticsCaches.Add(cached);
        _ = await db.SaveChangesAsync();

        var sut = new AnalyticsCacheService(db, analyticsService, config);

        GitHubAnalyticsDto result = await sut.GetAnalyticsAsync("testuser");

        Assert.NotNull(result);
        _ = await analyticsService.DidNotReceive().GetAnalyticsAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task FetchesFromAnalyticsServiceAndCreatesEntryWhenCacheEmpty()
    {
        AppDbContext db = CreateDbContext();
        IAnalyticsService analyticsService = Substitute.For<IAnalyticsService>();
        IConfiguration config = CreateConfiguration();
        GitHubAnalyticsDto analytics = EmptyAnalyticsDto();

        _ = analyticsService.GetAnalyticsAsync("testuser").Returns(analytics);

        var sut = new AnalyticsCacheService(db, analyticsService, config);

        _ = await sut.GetAnalyticsAsync("testuser");

        AnalyticsCache entry = db.AnalyticsCaches.Single();
        Assert.Equal("testuser", entry.GitHubUserName);
        Assert.Equal(JsonSerializer.Serialize(analytics), entry.Data);
    }

    [Fact]
    public async Task FetchesFromAnalyticsServiceAndUpdatesEntryWhenCacheExpired()
    {
        AppDbContext db = CreateDbContext();
        IAnalyticsService analyticsService = Substitute.For<IAnalyticsService>();
        IConfiguration config = CreateConfiguration(ttlHours: 1);

        _ = db.AnalyticsCaches.Add(
            new AnalyticsCache(
                Guid.NewGuid(),
                "testuser",
                JsonSerializer.Serialize(EmptyAnalyticsDto()),
                DateTimeOffset.UtcNow.AddHours(-2)
            )
        );
        _ = await db.SaveChangesAsync();

        _ = analyticsService.GetAnalyticsAsync("testuser").Returns(EmptyAnalyticsDto());

        var sut = new AnalyticsCacheService(db, analyticsService, config);

        _ = await sut.GetAnalyticsAsync("testuser");

        Assert.Equal(1, db.AnalyticsCaches.Count());
        _ = await analyticsService.Received(1).GetAnalyticsAsync("testuser");
    }

    [Fact]
    public async Task UpdatesCachedAtWhenCacheExpired()
    {
        AppDbContext db = CreateDbContext();
        IAnalyticsService analyticsService = Substitute.For<IAnalyticsService>();
        IConfiguration config = CreateConfiguration(ttlHours: 1);

        var expired = new AnalyticsCache(
            Guid.NewGuid(),
            "testuser",
            JsonSerializer.Serialize(EmptyAnalyticsDto()),
            DateTimeOffset.UtcNow.AddHours(-2)
        );

        _ = db.AnalyticsCaches.Add(expired);
        _ = await db.SaveChangesAsync();

        DateTimeOffset oldCachedAt = expired.CachedAt;

        _ = analyticsService.GetAnalyticsAsync("testuser").Returns(EmptyAnalyticsDto());

        var sut = new AnalyticsCacheService(db, analyticsService, config);

        _ = await sut.GetAnalyticsAsync("testuser");

        AnalyticsCache updatedEntry = db
            .AnalyticsCaches.AsNoTracking()
            .Single(p => p.GitHubUserName == "testuser");
        Assert.True(updatedEntry.CachedAt > oldCachedAt);
    }

    [Fact]
    public async Task ThrowsWhenCachedDataIsCorrupted()
    {
        AppDbContext db = CreateDbContext();
        IAnalyticsService analyticsService = Substitute.For<IAnalyticsService>();
        IConfiguration config = CreateConfiguration();

        var cached = new AnalyticsCache(
            Guid.NewGuid(),
            "testuser",
            "corruptedstring",
            DateTimeOffset.UtcNow
        );

        _ = db.AnalyticsCaches.Add(cached);
        _ = await db.SaveChangesAsync();

        var sut = new AnalyticsCacheService(db, analyticsService, config);

        _ = await Assert.ThrowsAsync<JsonException>(async () =>
            await sut.GetAnalyticsAsync("testuser")
        );
    }

    [Fact]
    public async Task ThrowsInvalidOperationWithUsernameWhenDeserializesNull()
    {
        AppDbContext db = CreateDbContext();
        IAnalyticsService analyticsService = Substitute.For<IAnalyticsService>();

        _ = db.AnalyticsCaches.Add(
            new AnalyticsCache(Guid.NewGuid(), "testuser", "null", DateTimeOffset.UtcNow)
        );
        _ = await db.SaveChangesAsync();

        var sut = new AnalyticsCacheService(db, analyticsService, CreateConfiguration());

        InvalidOperationException ex =
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                sut.GetAnalyticsAsync("testuser")
            );
        Assert.Contains("testuser", ex.Message);
    }

    [Fact]
    public async Task UsesTtlKeyFromConfigurationForFreshnessCheck()
    {
        AppDbContext db = CreateDbContext();
        IAnalyticsService analyticsService = Substitute.For<IAnalyticsService>();

        _ = db.AnalyticsCaches.Add(
            new AnalyticsCache(
                Guid.NewGuid(),
                "testuser",
                JsonSerializer.Serialize(EmptyAnalyticsDto()),
                DateTimeOffset.UtcNow.AddHours(-2)
            )
        );
        _ = await db.SaveChangesAsync();

        // TTL=24h → 2h-old entry is fresh → no service call
        var sut = new AnalyticsCacheService(
            db,
            analyticsService,
            CreateConfiguration(ttlHours: 24)
        );
        _ = await sut.GetAnalyticsAsync("testuser");

        _ = await analyticsService.DidNotReceive().GetAnalyticsAsync(Arg.Any<string>());
    }

    [Fact]
    public async Task ReturnsCachedAnalyticsWhenUsernameDiffersOnlyByCase()
    {
        AppDbContext db = CreateDbContext();
        IAnalyticsService analyticsService = Substitute.For<IAnalyticsService>();
        IConfiguration config = CreateConfiguration();

        _ = analyticsService.GetAnalyticsAsync("TestUser").Returns(EmptyAnalyticsDto());

        var sut = new AnalyticsCacheService(db, analyticsService, config);

        _ = await sut.GetAnalyticsAsync("TestUser");
        _ = await sut.GetAnalyticsAsync("testuser");

        AnalyticsCache entry = db.AnalyticsCaches.Single();
        Assert.Equal("testuser", entry.GitHubUserName);
        _ = await analyticsService.Received(1).GetAnalyticsAsync(Arg.Any<string>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentRefreshesLeaveOneEntry(bool expiredEntryExists)
    {
        if (expiredEntryExists)
        {
            await using AppDbContext seed = CreateDbContext();
            _ = seed.AnalyticsCaches.Add(
                new AnalyticsCache(
                    Guid.NewGuid(),
                    "testuser",
                    JsonSerializer.Serialize(EmptyAnalyticsDto()),
                    DateTimeOffset.UtcNow.AddHours(-2)
                )
            );
            _ = await seed.SaveChangesAsync();
        }

        // Holds every request between reading the cache and storing the result
        // until all of them are there.
        const int requests = 8;
        int waiting = 0;
        var allWaiting = new TaskCompletionSource();
        IAnalyticsService analyticsService = Substitute.For<IAnalyticsService>();
        _ = analyticsService
            .GetAnalyticsAsync("testuser")
            .Returns(async _ =>
            {
                if (Interlocked.Increment(ref waiting) == requests)
                {
                    allWaiting.SetResult();
                }

                await allWaiting.Task;
                return EmptyAnalyticsDto();
            });
        IConfiguration config = CreateConfiguration();

        await Task.WhenAll(
            Enumerable
                .Range(0, requests)
                .Select(async request =>
                {
                    await using AppDbContext db = CreateDbContext();
                    _ = await new AnalyticsCacheService(
                        db,
                        analyticsService,
                        config
                    ).GetAnalyticsAsync("testuser");
                })
        );

        await using AppDbContext verify = CreateDbContext();
        AnalyticsCache entry = await verify.AnalyticsCaches.SingleAsync();
        Assert.True(entry.CachedAt > DateTimeOffset.UtcNow.AddHours(-1));
    }
}
