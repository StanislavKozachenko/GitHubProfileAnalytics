using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using GitHubProfileAnalytics.Data;
using GitHubProfileAnalytics.Domain;
using GitHubProfileAnalytics.DTOs.Analytics;
using GitHubProfileAnalytics.DTOs.GitHub;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Octokit;

namespace GitHubProfileAnalytics.Tests;

/// <summary>
/// Runs the real controllers, caches and services against a fake api.github.com
/// to check which GitHub endpoints a username taken from the request can reach.
/// </summary>
[Trait("Category", "Integration")]
[Collection("Database")]
public sealed class GitHubUsernameEndpointTests : IAsyncLifetime, IDisposable
{
    private const string JwtKey =
        "test-jwt-secret-key-that-is-long-enough-for-hmac-sha256";
    private const string JwtIssuer = "test-issuer";
    private const string JwtAudience = "test-audience";

    private readonly DatabaseFixture _fixture;
    private readonly FakeGitHubApi _gitHub = new();
    private readonly WebApplicationFactory<Program> _factory;

    public GitHubUsernameEndpointTests(DatabaseFixture fixture)
    {
        _fixture = fixture;
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            _ = builder.ConfigureAppConfiguration(
                (_, config) =>
                    config.AddInMemoryCollection(
                        new Dictionary<string, string?>
                        {
                            ["Jwt:Key"] = JwtKey,
                            ["Jwt:Issuer"] = JwtIssuer,
                            ["Jwt:Audience"] = JwtAudience,
                            ["GitHub:Token"] = "test-token",
                            ["ConnectionStrings:DefaultConnection"] =
                                fixture.ConnectionString,
                        }
                    )
            );

            _ = builder.ConfigureServices(services =>
            {
                _ = services.Remove(
                    services.Single(d => d.ServiceType == typeof(AppDbContext))
                );
                _ = services.Remove(
                    services.Single(d =>
                        d.ServiceType == typeof(DbContextOptions<AppDbContext>)
                    )
                );
                _ = services.AddScoped(_ => CreateDbContext());

                _ = services.Remove(
                    services.Single(d => d.ServiceType == typeof(IGitHubClient))
                );
                _ = services.AddSingleton<IGitHubClient>(_gitHub.CreateClient());

                _ = services.PostConfigure<JwtBearerOptions>(
                    JwtBearerDefaults.AuthenticationScheme,
                    options =>
                        options.TokenValidationParameters = new TokenValidationParameters
                        {
                            ValidateIssuer = true,
                            ValidateAudience = true,
                            ValidateLifetime = true,
                            ValidateIssuerSigningKey = true,
                            ValidIssuer = JwtIssuer,
                            ValidAudience = JwtAudience,
                            IssuerSigningKey = new SymmetricSecurityKey(
                                Encoding.UTF8.GetBytes(JwtKey)
                            ),
                        }
                );
            });
        });
    }

    public async Task InitializeAsync()
    {
        await _fixture.TruncateAsync();
    }

    public async Task DisposeAsync()
    {
        await Task.CompletedTask;
    }

    public void Dispose()
    {
        _factory.Dispose();
        _gitHub.Dispose();
    }

    private AppDbContext CreateDbContext()
    {
        return new(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(_fixture.ConnectionString)
                .Options
        );
    }

    private HttpClient CreateAuthorizedClient()
    {
        string token = new JwtSecurityTokenHandler().WriteToken(
            new JwtSecurityToken(
                issuer: JwtIssuer,
                audience: JwtAudience,
                claims: [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())],
                expires: DateTime.UtcNow.AddHours(1),
                signingCredentials: new SigningCredentials(
                    new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtKey)),
                    SecurityAlgorithms.HmacSha256
                )
            )
        );

        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            token
        );
        return client;
    }

    // "%5C" is a backslash, which reaches the action as part of the username and
    // is treated as a path separator when the request to GitHub is built.
    [Theory]
    [InlineData("/api/github/..%5Cuser")]
    [InlineData("/api/github/..%5Corgs%5Cacme")]
    [InlineData("/api/github/octocat%3Fper_page=1")]
    [InlineData("/api/analytics/..%5Cuser")]
    [InlineData("/api/analytics/..%5Corgs%5Cacme")]
    [InlineData("/api/github/compare?users=../user,octocat")]
    [InlineData("/api/github/compare?users=octocat,../orgs/acme")]
    [InlineData("/api/github/compare?users=..,octocat")]
    public async Task UnsafeUsernameReturns400WithoutCallingGitHub(string url)
    {
        HttpClient client = CreateAuthorizedClient();

        HttpResponseMessage response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(_gitHub.Requests);

        await using AppDbContext db = CreateDbContext();
        Assert.False(await db.ProfileCaches.AnyAsync());
        Assert.False(await db.AnalyticsCaches.AnyAsync());
        Assert.False(await db.SearchHistories.AnyAsync());
    }

    [Fact]
    public async Task UnsafeUsernameIsNotServedFromAnExistingCacheEntry()
    {
        await using (AppDbContext db = CreateDbContext())
        {
            _ = db.ProfileCaches.Add(
                new ProfileCache(
                    Guid.NewGuid(),
                    "..\\user",
                    JsonSerializer.Serialize(
                        new GitHubProfileDto(
                            "token-owner",
                            string.Empty,
                            string.Empty,
                            string.Empty,
                            0,
                            0,
                            0,
                            DateTimeOffset.UtcNow
                        )
                    ),
                    DateTimeOffset.UtcNow
                )
            );
            _ = db.AnalyticsCaches.Add(
                new AnalyticsCache(
                    Guid.NewGuid(),
                    "..\\user",
                    JsonSerializer.Serialize(
                        new GitHubAnalyticsDto(
                            new ProfileMetrics(0, 0, 0),
                            new RepositoryMetrics(0, 0, 0, []),
                            new ActivityMetrics(0, 0, 0, 0, 0),
                            []
                        )
                    ),
                    DateTimeOffset.UtcNow
                )
            );
            _ = await db.SaveChangesAsync();
        }

        HttpClient client = CreateAuthorizedClient();

        HttpResponseMessage profile = await client.GetAsync("/api/github/..%5Cuser");
        HttpResponseMessage analytics = await client.GetAsync("/api/analytics/..%5Cuser");

        Assert.Equal(HttpStatusCode.BadRequest, profile.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, analytics.StatusCode);
    }

    [Theory]
    [InlineData("octocat")]
    [InlineData("mona_acme")]
    [InlineData("dependabot%5Bbot%5D")]
    public async Task RealUsernameIsLookedUpOnGitHub(string username)
    {
        HttpClient client = CreateAuthorizedClient();

        HttpResponseMessage profile = await client.GetAsync($"/api/github/{username}");
        HttpResponseMessage analytics = await client.GetAsync(
            $"/api/analytics/{username}"
        );

        Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
        Assert.Equal(HttpStatusCode.OK, analytics.StatusCode);
        string name = Uri.UnescapeDataString(username);
        Assert.Equal(
            [
                $"https://api.github.com/users/{name}",
                $"https://api.github.com/users/{name}",
                $"https://api.github.com/users/{name}/repos?per_page=100",
                $"https://api.github.com/users/{name}/events/public?per_page=100",
                "https://api.github.com/graphql",
            ],
            _gitHub.Requests
        );
    }

    // /api/github/history and /api/github/compare are endpoints of their own, so
    // these two logins can be looked up only under /api/github/users.
    [Theory]
    [InlineData("history")]
    [InlineData("compare")]
    [InlineData("octocat")]
    public async Task ProfileIsServedUnderUsers(string username)
    {
        HttpClient client = CreateAuthorizedClient();

        HttpResponseMessage response = await client.GetAsync(
            $"/api/github/users/{username}"
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([$"https://api.github.com/users/{username}"], _gitHub.Requests);
        await using AppDbContext db = CreateDbContext();
        Assert.Equal(username, (await db.SearchHistories.SingleAsync()).GitHubUserName);
    }
}
