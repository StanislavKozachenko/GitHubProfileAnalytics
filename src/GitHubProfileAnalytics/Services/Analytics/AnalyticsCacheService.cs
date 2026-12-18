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

        string data = JsonSerializer.Serialize(profileAnalytics);

        // A single statement, so that concurrent refreshes of the same entry neither
        // fail nor leave duplicates.
        _ = await context.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "AnalyticsCaches" ("Id", "GitHubUserName", "Data", "CachedAt")
            VALUES ({Guid.NewGuid()}, {cacheKey}, {data}, {DateTimeOffset.UtcNow})
            ON CONFLICT ("GitHubUserName")
            DO UPDATE SET "Data" = EXCLUDED."Data", "CachedAt" = EXCLUDED."CachedAt"
            """
        );

        return profileAnalytics;
    }
}
