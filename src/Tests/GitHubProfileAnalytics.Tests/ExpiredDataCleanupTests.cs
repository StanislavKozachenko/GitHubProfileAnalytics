using GitHubProfileAnalytics.Data;
using GitHubProfileAnalytics.Domain;
using GitHubProfileAnalytics.Services.Maintenance;
using Microsoft.EntityFrameworkCore;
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
