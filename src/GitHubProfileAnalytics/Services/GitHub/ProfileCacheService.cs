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

        // Deleted by key instead of through a loaded entity, so that a concurrent
        // refresh of the same entry does not fail with a concurrency exception.
        _ = await context
            .ProfileCaches.Where(p => p.GitHubUserName == cacheKey)
            .ExecuteDeleteAsync();

        _ = context.ProfileCaches.Add(
            new ProfileCache(
                Guid.NewGuid(),
                cacheKey,
                JsonSerializer.Serialize(profile),
                DateTimeOffset.UtcNow
            )
        );

        _ = await context.SaveChangesAsync();
        return profile;
    }
}
