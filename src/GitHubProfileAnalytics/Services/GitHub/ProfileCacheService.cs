using System.Text.Json;
using GitHubProfileAnalytics.Data;
using GitHubProfileAnalytics.Domain;
using GitHubProfileAnalytics.DTOs.GitHub;
using GitHubProfileAnalytics.Extensions;
using Microsoft.EntityFrameworkCore;

namespace GitHubProfileAnalytics.Services.GitHub;

public class ProfileCacheService(
    AppDbContext context,
    IGitHubService gitHubService,
    IConfiguration configuration
) : IProfileCacheService
{
    public async Task<GitHubProfileDto> GetProfileAsync(string username)
    {
        GitHubUsername.EnsureValid(username);

        // GitHub logins are case-insensitive, so the cache key is normalized.
        string cacheKey = username.ToLowerInvariant();
        DateTimeOffset threshold = CacheHelper.GetThreshold(
            configuration,
            "ProfileCache:TtlHours"
        );

        ProfileCache? cached = await context.ProfileCaches.FirstOrDefaultAsync(p =>
            p.GitHubUserName == cacheKey && p.CachedAt >= threshold
        );

        if (cached is not null)
        {
            return JsonSerializer.Deserialize<GitHubProfileDto>(cached.Data)
                ?? throw new InvalidOperationException(
                    $"Corrupted cache entry for '{cached.GitHubUserName}'"
                );
        }

        GitHubProfileDto profile = await gitHubService.GetProfileAsync(username);

        string data = JsonSerializer.Serialize(profile);

        // A single statement, so that concurrent refreshes of the same entry neither
        // fail nor leave duplicates.
        _ = await context.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "ProfileCaches" ("Id", "GitHubUserName", "Data", "CachedAt")
            VALUES ({Guid.NewGuid()}, {cacheKey}, {data}, {DateTimeOffset.UtcNow})
            ON CONFLICT ("GitHubUserName")
            DO UPDATE SET "Data" = EXCLUDED."Data", "CachedAt" = EXCLUDED."CachedAt"
            """
        );

        return profile;
    }
}
