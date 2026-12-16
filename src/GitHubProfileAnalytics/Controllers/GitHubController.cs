using System.Security.Claims;
using GitHubProfileAnalytics.DTOs.Analytics;
using GitHubProfileAnalytics.DTOs.GitHub;
using GitHubProfileAnalytics.Services.Analytics;
using GitHubProfileAnalytics.Services.GitHub;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GitHubProfileAnalytics.Controllers;

[ApiController]
[Route("api/github")]
[Authorize]
public class GitHubController(
    IProfileCacheService profileCacheService,
    ISearchHistoryService searchHistoryService,
    IComparisonService comparisonService
) : ControllerBase
{
    public const int MaxHistoryLimit = 1000;

    // The second route also reaches the users named "history" and "compare", whose
    // names are taken by other endpoints in the first one.
    [HttpGet("{username}")]
    [HttpGet("users/{username}")]
    public async Task<ActionResult<GitHubProfileDto>> GetProfile(string username)
    {
        string? userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userIdClaim is null || !Guid.TryParse(userIdClaim, out Guid userId))
        {
            return Unauthorized();
        }

        GitHubProfileDto profile = await profileCacheService.GetProfileAsync(username);

        await searchHistoryService.AddAsync(userId, username);

        return profile;
    }

    [HttpGet("history")]
    public async Task<ActionResult<IReadOnlyList<SearchHistoryItemDto>>> SearchHistory(
        int limit = 100
    )
    {
        if (limit is <= 0 or > MaxHistoryLimit)
        {
            return BadRequest($"Limit must be between 1 and {MaxHistoryLimit}.");
        }

        string? userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return userIdClaim is null || !Guid.TryParse(userIdClaim, out Guid userId)
            ? Unauthorized()
            : Ok(await searchHistoryService.GetHistoryAsync(userId, limit));
    }

    [HttpGet("compare")]
    public async Task<ActionResult<ProfileComparisonDto>> Compare(
        [FromQuery] string users
    )
    {
        string? userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userIdClaim is null || !Guid.TryParse(userIdClaim, out Guid userId))
        {
            return Unauthorized();
        }

        string[] usernames = users?.Split(
            ',',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
        ) ?? [];
        if (usernames.Length != 2)
        {
            return BadRequest("Exactly 2 usernames are required.");
        }

        ProfileComparisonDto result = await comparisonService.CompareAsync(
            usernames[0],
            usernames[1]
        );

        await searchHistoryService.AddAsync(userId, usernames[0]);
        await searchHistoryService.AddAsync(userId, usernames[1]);

        return Ok(result);
    }
}
