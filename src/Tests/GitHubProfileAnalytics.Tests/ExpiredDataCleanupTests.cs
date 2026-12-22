using System.Globalization;
using GitHubProfileAnalytics.Data;
using GitHubProfileAnalytics.Domain;
using GitHubProfileAnalytics.Services.Maintenance;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace GitHubProfileAnalytics.Tests;

[Trait("Category", "Integration")]
[Collection("Database")]
public sealed class ExpiredDataCleanupTests(DatabaseFixture fixture) : IAsyncLifetime
{
    private readonly ILogger<ExpiredDataCleanup> _logger = CreateLogger();

    public async Task InitializeAsync()
    {
        await fixture.TruncateAsync();
    }

    public async Task DisposeAsync()
    {
        await Task.CompletedTask;
    }

    private static ILogger<ExpiredDataCleanup> CreateLogger()
    {
        ILogger<ExpiredDataCleanup> logger = Substitute.For<
            ILogger<ExpiredDataCleanup>
        >();
        _ = logger.IsEnabled(Arg.Any<LogLevel>()).Returns(true);
        return logger;
    }

    private static ServiceProvider CreateServices(string connectionString)
    {
        return new ServiceCollection()
            .AddDbContext<AppDbContext>(options => options.UseNpgsql(connectionString))
            .BuildServiceProvider();
    }

    private ExpiredDataCleanup CreateSut(ServiceProvider services)
    {
        return new ExpiredDataCleanup(
            services.GetRequiredService<IServiceScopeFactory>(),
            new ConfigurationBuilder()
                .AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["ProfileCache:TtlHours"] = "2",
                        ["AnalyticsCache:TtlHours"] = "5",
                    }
                )
                .Build(),
            _logger
        );
    }

    private static async Task SeedTokensAsync(
        AppDbContext db,
        params (string Name, TimeSpan ExpiredAgo)[] tokens
    )
    {
        var user = new User(Guid.NewGuid(), "a@b.com", "hash", DateTimeOffset.UtcNow);
        _ = db.Users.Add(user);
        db.RefreshTokens.AddRange(
            tokens.Select(token => new RefreshToken(
                Guid.NewGuid(),
                token.Name,
                user.Id,
                Guid.NewGuid(),
                DateTimeOffset.UtcNow.AddDays(-90),
                DateTimeOffset.UtcNow - token.ExpiredAgo
            ))
        );
        _ = await db.SaveChangesAsync();
    }

    [Fact]
    public async Task DeletesTokensThatExpiredBeforeTheRetentionPeriod()
    {
        await using ServiceProvider services = CreateServices(fixture.ConnectionString);
        await using AsyncServiceScope scope = services.CreateAsyncScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await SeedTokensAsync(
            db,
            ("valid", TimeSpan.FromDays(-7)),
            ("expired", TimeSpan.FromDays(1)),
            (
                "almost",
                ExpiredDataCleanup.RefreshTokenRetention - TimeSpan.FromMinutes(1)
            ),
            ("old", ExpiredDataCleanup.RefreshTokenRetention + TimeSpan.FromMinutes(1))
        );

        await CreateSut(services).DeleteExpiredAsync(CancellationToken.None);

        Assert.Equal(
            ["almost", "expired", "valid"],
            await db
                .RefreshTokens.Select(rt => rt.TokenHash)
                .OrderBy(name => name)
                .ToListAsync()
        );
        Assert.Equal(1, await db.Users.CountAsync());
    }

    [Fact]
    public async Task DeletesCacheRowsThatAreTooOldToBeServed()
    {
        await using ServiceProvider services = CreateServices(fixture.ConnectionString);
        await using AsyncServiceScope scope = services.CreateAsyncScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        double[] agesInHours = [0, 1.9, 2.1, 4.9, 5.1, 100];
        foreach (double age in agesInHours)
        {
            string name = age.ToString(CultureInfo.InvariantCulture);
            DateTimeOffset cachedAt = DateTimeOffset.UtcNow.AddHours(-age);
            _ = db.ProfileCaches.Add(
                new ProfileCache(Guid.NewGuid(), name, "{}", cachedAt)
            );
            _ = db.AnalyticsCaches.Add(
                new AnalyticsCache(Guid.NewGuid(), name, "{}", cachedAt)
            );
        }
        _ = await db.SaveChangesAsync();

        await CreateSut(services).DeleteExpiredAsync(CancellationToken.None);

        Assert.Equal(
            ["0", "1.9"],
            await db
                .ProfileCaches.OrderByDescending(p => p.CachedAt)
                .Select(p => p.GitHubUserName)
                .ToListAsync()
        );
        Assert.Equal(
            ["0", "1.9", "2.1", "4.9"],
            await db
                .AnalyticsCaches.OrderByDescending(a => a.CachedAt)
                .Select(a => a.GitHubUserName)
                .ToListAsync()
        );
    }

    [Fact]
    public async Task KeepsACacheRowThatIsRefreshedAtTheSameTime()
    {
        await using ServiceProvider services = CreateServices(fixture.ConnectionString);
        await using AsyncServiceScope scope = services.CreateAsyncScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        _ = db.ProfileCaches.Add(
            new ProfileCache(
                Guid.NewGuid(),
                "user",
                "old",
                DateTimeOffset.UtcNow.AddDays(-1)
            )
        );
        _ = await db.SaveChangesAsync();

        // The refresh has written the row but not committed yet, so the cleanup still
        // sees the old one and has to wait.
        await using IDbContextTransaction refresh =
            await db.Database.BeginTransactionAsync();
        _ = await db.Database.ExecuteSqlAsync(
            $"""UPDATE "ProfileCaches" SET "Data" = 'new', "CachedAt" = now()"""
        );
        Task cleanup = CreateSut(services).DeleteExpiredAsync(CancellationToken.None);
        await Task.Delay(500);
        Assert.False(cleanup.IsCompleted);
        await refresh.CommitAsync();
        await cleanup;

        Assert.Equal("new", (await db.ProfileCaches.AsNoTracking().SingleAsync()).Data);
    }

    [Fact]
    public async Task RunsAtStartup()
    {
        await using ServiceProvider services = CreateServices(fixture.ConnectionString);
        await using AsyncServiceScope scope = services.CreateAsyncScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await SeedTokensAsync(db, ("old", TimeSpan.FromDays(60)));
        using ExpiredDataCleanup sut = CreateSut(services);

        await sut.StartAsync(CancellationToken.None);
        for (int i = 0; i < 100 && await db.RefreshTokens.AnyAsync(); i++)
        {
            await Task.Delay(100);
        }
        await sut.StopAsync(CancellationToken.None);

        Assert.False(await db.RefreshTokens.AnyAsync());
        Assert.DoesNotContain(_logger.ReceivedCalls(), IsLog);
    }

    [Fact]
    public async Task KeepsRunningWhenTheDatabaseIsUnavailable()
    {
        await using ServiceProvider services = CreateServices(
            "Host=127.0.0.1;Port=1;Timeout=1"
        );
        using ExpiredDataCleanup sut = CreateSut(services);

        await sut.StartAsync(CancellationToken.None);
        for (int i = 0; i < 100 && !_logger.ReceivedCalls().Any(IsLog); i++)
        {
            await Task.Delay(100);
        }

        _ = Assert.Single(_logger.ReceivedCalls(), IsLog);
        Assert.False(sut.ExecuteTask!.IsCompleted);
        await sut.StopAsync(CancellationToken.None);
    }

    private static bool IsLog(NSubstitute.Core.ICall call)
    {
        return call.GetMethodInfo().Name == nameof(ILogger.Log);
    }
}
