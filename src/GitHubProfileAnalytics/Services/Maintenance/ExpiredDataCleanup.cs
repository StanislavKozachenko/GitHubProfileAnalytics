using GitHubProfileAnalytics.Data;
using GitHubProfileAnalytics.Extensions;
using Microsoft.EntityFrameworkCore;

namespace GitHubProfileAnalytics.Services.Maintenance;

/// <summary>
/// Deletes rows nobody needs any more, at startup and then once an hour. Several
/// instances may do so at the same time.
/// </summary>
public sealed partial class ExpiredDataCleanup(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<ExpiredDataCleanup> logger
) : BackgroundService
{
    /// <summary>
    /// How long refresh tokens are kept after they expire. The reuse of a token can
    /// be noticed only while its row exists, and a stolen token may have descendants
    /// that are still valid when its owner comes back.
    /// </summary>
    public static readonly TimeSpan RefreshTokenRetention = TimeSpan.FromDays(30);

    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    public async Task DeleteExpiredAsync(CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        AppDbContext context = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        DateTimeOffset expiredBefore = DateTimeOffset.UtcNow - RefreshTokenRetention;
        _ = await context
            .RefreshTokens.Where(rt => rt.ExpiresAt < expiredBefore)
            .ExecuteDeleteAsync(cancellationToken);

        // The same limits as for reading, so only rows that are never served again are
        // deleted. A row that is being refreshed at this moment is kept: the database
        // checks its new age.
        DateTimeOffset profileThreshold = CacheHelper.GetThreshold(
            configuration,
            "ProfileCache:TtlHours"
        );
        _ = await context
            .ProfileCaches.Where(p => p.CachedAt < profileThreshold)
            .ExecuteDeleteAsync(cancellationToken);

        DateTimeOffset analyticsThreshold = CacheHelper.GetThreshold(
            configuration,
            "AnalyticsCache:TtlHours"
        );
        _ = await context
            .AnalyticsCaches.Where(a => a.CachedAt < analyticsThreshold)
            .ExecuteDeleteAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await DeleteExpiredAsync(stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // Must not stop the application. The next run tries again.
                LogFailure(ex);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Expired data could not be deleted. Trying again in an hour."
    )]
    private partial void LogFailure(Exception exception);
}
