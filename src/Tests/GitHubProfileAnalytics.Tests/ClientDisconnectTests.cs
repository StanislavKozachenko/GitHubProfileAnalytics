using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using GitHubProfileAnalytics.Data;
using GitHubProfileAnalytics.Services.GitHub;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using NSubstitute;
using Octokit;

namespace GitHubProfileAnalytics.Tests;

/// <summary>
/// Clients that disconnect while the application waits for GitHub. The registrations
/// are the ones of the application, only the connection to GitHub is replaced.
/// </summary>
[Trait("Category", "Integration")]
[Collection("Database")]
public sealed class ClientDisconnectTests(DatabaseFixture fixture)
    : IAsyncLifetime,
        IDisposable
{
    private const string JwtKey = "0123456789abcdef0123456789abcdef";

    private readonly WebApplicationFactory<Program> _original = new();
    private readonly ILogger _logger = Substitute.For<ILogger>();
    private readonly TaskCompletionSource _gate = new(
        TaskCreationOptions.RunContinuationsAsynchronously
    );

    public async Task InitializeAsync()
    {
        await fixture.TruncateAsync();
    }

    public async Task DisposeAsync()
    {
        await Task.CompletedTask;
    }

    public void Dispose()
    {
        _original.Dispose();
    }

    private HttpClient CreateClient(FakeGitHubApi gitHub)
    {
        ILoggerProvider loggerProvider = Substitute.For<ILoggerProvider>();
        _ = loggerProvider.CreateLogger(Arg.Any<string>()).Returns(_logger);
        _ = _logger.IsEnabled(Arg.Any<LogLevel>()).Returns(true);

        // Disposed together with the original factory.
        HttpClient client = _original
            .WithWebHostBuilder(builder =>
            {
                _ = builder.UseSetting("Jwt:Key", JwtKey);
                _ = builder.UseSetting("Jwt:Issuer", "test-issuer");
                _ = builder.UseSetting("Jwt:Audience", "test-audience");
                _ = builder.UseSetting("GitHub:Token", "test-token");
                // Longer than the tests wait, so that it is not what ends a request.
                _ = builder.UseSetting("GitHub:TimeoutSeconds", "60");
                _ = builder.UseSetting(
                    "ConnectionStrings:DefaultConnection",
                    fixture.ConnectionString
                );
                _ = builder.ConfigureLogging(logging =>
                    logging.AddProvider(loggerProvider)
                );
                _ = builder.ConfigureServices(services =>
                    services.AddSingleton<IGitHubClient>(sp =>
                        GitHubClientFactory.Create(
                            sp.GetRequiredService<IConfiguration>(),
                            sp.GetRequiredService<IHttpContextAccessor>(),
                            () => gitHub
                        )
                    )
                );
            })
            .CreateClient();

        var token = new JwtSecurityToken(
            issuer: "test-issuer",
            audience: "test-audience",
            claims: [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString())],
            expires: DateTime.UtcNow.AddHours(1),
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtKey)),
                SecurityAlgorithms.HmacSha256
            )
        );
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            new JwtSecurityTokenHandler().WriteToken(token)
        );
        return client;
    }

    private AppDbContext CreateDbContext()
    {
        return new(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseNpgsql(fixture.ConnectionString)
                .Options
        );
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (int i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(50);
        }

        Assert.True(condition());
    }

    private bool HasLoggedError()
    {
        return _logger
            .ReceivedCalls()
            .Any(call =>
                call.GetMethodInfo().Name == nameof(ILogger.Log)
                && call.GetArguments()[0] is LogLevel.Error or LogLevel.Critical
            );
    }

    [Theory]
    [InlineData("/api/github/octocat", 0)]
    [InlineData("/api/analytics/octocat", 2)]
    [InlineData("/api/github/compare?users=octocat,hubot", 3)]
    public async Task NothingMoreIsRequestedOrStored(string path, int answered)
    {
        using var gitHub = new FakeGitHubApi
        {
            RepositoryCount = 250,
            Gate = _gate.Task,
            AnsweredImmediately = answered,
        };
        HttpClient client = CreateClient(gitHub);
        using var disconnect = new CancellationTokenSource();

        Task<HttpResponseMessage> request = client.GetAsync(path, disconnect.Token);
        await WaitUntilAsync(() => gitHub.Requests.Count == answered + 1);
        await disconnect.CancelAsync();

        await WaitUntilAsync(() => gitHub.CancelledRequests == 1);
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        _gate.SetResult();
        await Task.Delay(300);
        Assert.Equal(answered + 1, gitHub.Requests.Count);
        await using AppDbContext db = CreateDbContext();
        Assert.False(await db.ProfileCaches.AnyAsync());
        Assert.False(await db.AnalyticsCaches.AnyAsync());
        Assert.False(await db.SearchHistories.AnyAsync());
        Assert.False(HasLoggedError());
    }

    [Fact]
    public async Task AnotherRequestForTheSameUserIsNotAffected()
    {
        using var gitHub = new FakeGitHubApi { Gate = _gate.Task };
        HttpClient client = CreateClient(gitHub);
        using var disconnect = new CancellationTokenSource();

        Task<HttpResponseMessage> disconnected = client.GetAsync(
            "/api/analytics/octocat",
            disconnect.Token
        );
        await WaitUntilAsync(() => gitHub.Requests.Count == 1);
        Task<HttpResponseMessage> other = client.GetAsync("/api/analytics/octocat");
        await WaitUntilAsync(() => gitHub.Requests.Count == 2);
        await disconnect.CancelAsync();
        await WaitUntilAsync(() => gitHub.CancelledRequests == 1);
        _gate.SetResult();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => disconnected);
        HttpResponseMessage response = await other;
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, gitHub.CancelledRequests);
        await using AppDbContext db = CreateDbContext();
        Assert.Equal(
            await response.Content.ReadAsStringAsync(),
            (await db.AnalyticsCaches.SingleAsync()).Data,
            ignoreCase: true
        );
    }
}
