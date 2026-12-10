using System.Text.Json;
using GitHubProfileAnalytics.Data;
using GitHubProfileAnalytics.Domain;
using GitHubProfileAnalytics.DTOs.Analytics;
using GitHubProfileAnalytics.Extensions;
using GitHubProfileAnalytics.Services.GitHub;
using Microsoft.EntityFrameworkCore;

namespace GitHubProfileAnalytics.Services.Analytics;

public class AnalyticsCacheService(
    AppDbContext context,
    IAnalyticsService analyticsService,
    IConfiguration configuration
) : IAnalyticsCacheService
{
    public async Task<GitHubAnalyticsDto> GetAnalyticsAsync(string username)
    {
        GitHubUsername.EnsureValid(username);

        // GitHub logins are case-insensitive, so the cache key is normalized.
        string cacheKey = username.ToLowerInvariant();
        DateTimeOffset threshold = CacheHelper.GetThreshold(
            configuration,
            "AnalyticsCache:TtlHours"
        );

        AnalyticsCache? cached = await context.AnalyticsCaches.FirstOrDefaultAsync(p =>
            p.GitHubUserName == cacheKey && p.CachedAt >= threshold
        );

        if (cached is not null)
        {
            return JsonSerializer.Deserialize<GitHubAnalyticsDto>(cached.Data)
                ?? throw new InvalidOperationException(
                    $"Corrupted cache entry for '{cached.GitHubUserName}'"
                );
        }

        GitHubAnalyticsDto profileAnalytics = await analyticsService.GetAnalyticsAsync(
            username
        );

        // Deleted by key instead of through a loaded entity, so that a concurrent
        // refresh of the same entry does not fail with a concurrency exception.
        _ = await context
            .AnalyticsCaches.Where(p => p.GitHubUserName == cacheKey)
            .ExecuteDeleteAsync();

        _ = context.AnalyticsCaches.Add(
            new AnalyticsCache(
                Guid.NewGuid(),
                cacheKey,
                JsonSerializer.Serialize(profileAnalytics),
                DateTimeOffset.UtcNow
            )
        );

        _ = await context.SaveChangesAsync();
        return profileAnalytics;
    }
}
