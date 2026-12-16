using System.Net;
using System.Net.Http.Json;
using GitHubProfileAnalytics.Data;
using GitHubProfileAnalytics.DTOs.Auth;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace GitHubProfileAnalytics.Tests;

[Trait("Category", "Integration")]
[Collection("Database")]
public sealed class AuthControllerTests(DatabaseFixture fixture) : IAsyncLifetime
{
    public async Task InitializeAsync()
    {
        await fixture.TruncateAsync();
    }

    public async Task DisposeAsync()
    {
        await Task.CompletedTask;
    }

    private const string JwtKey =
        "test-jwt-secret-key-that-is-long-enough-for-hmac-sha256";
    private const string JwtIssuer = "test-issuer";
    private const string JwtAudience = "test-audience";

    private readonly WebApplicationFactory<Program> _factory =
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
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
                ServiceDescriptor? dbContextDescriptor = services.SingleOrDefault(d =>
                    d.ServiceType == typeof(AppDbContext)
                );
                _ = services.Remove(dbContextDescriptor!);

                ServiceDescriptor? dbOptionsDescriptor = services.SingleOrDefault(d =>
                    d.ServiceType == typeof(DbContextOptions<AppDbContext>)
                );
                _ = services.Remove(dbOptionsDescriptor!);

                _ = services.AddScoped(_ => new AppDbContext(
                    new DbContextOptionsBuilder<AppDbContext>()
                        .UseNpgsql(fixture.ConnectionString)
                        .Options
                ));
            });
        });

    [Fact]
    public async Task RegisterReturns200WithAccessToken()
    {
        HttpClient client = _factory.CreateClient();

        HttpResponseMessage response = await client.PostAsync(
            "/api/auth/register",
            JsonContent.Create(new { Email = "test@test.com", Password = "password" })
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AuthResponse? content = await response.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(content);
        Assert.NotEmpty(content.AccessToken);
        Assert.NotEmpty(content.RefreshToken);
    }

    [Fact]
    public async Task RegisterWithExistingEmailReturns409()
    {
        HttpClient client = _factory.CreateClient();

        _ = await client.PostAsync(
            "/api/auth/register",
            JsonContent.Create(new { Email = "test@test.com", Password = "password" })
        );

        HttpResponseMessage response = await client.PostAsync(
            "/api/auth/register",
            JsonContent.Create(new { Email = "test@test.com", Password = "password" })
        );

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task LoginReturns200WithAccessToken()
    {
        HttpClient client = _factory.CreateClient();

        _ = await client.PostAsync(
            "/api/auth/register",
            JsonContent.Create(new { Email = "test@test.com", Password = "password" })
        );

        HttpResponseMessage response = await client.PostAsync(
            "/api/auth/login",
            JsonContent.Create(new { Email = "test@test.com", Password = "password" })
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AuthResponse? content = await response.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(content);
        Assert.NotEmpty(content.AccessToken);
        Assert.NotEmpty(content.RefreshToken);
    }

    [Fact]
    public async Task LoginWithWrongPasswordReturns401()
    {
        HttpClient client = _factory.CreateClient();

        _ = await client.PostAsync(
            "/api/auth/register",
            JsonContent.Create(new { Email = "test@test.com", Password = "password" })
        );

        HttpResponseMessage response = await client.PostAsync(
            "/api/auth/login",
            JsonContent.Create(
                new { Email = "test@test.com", Password = "wrongpassword" }
            )
        );

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task LoginWithUnknownEmailReturns401()
    {
        HttpClient client = _factory.CreateClient();

        _ = await client.PostAsync(
            "/api/auth/register",
            JsonContent.Create(new { Email = "test@test.com", Password = "password" })
        );

        HttpResponseMessage response = await client.PostAsync(
            "/api/auth/login",
            JsonContent.Create(new { Email = "wrong@test.com", Password = "password" })
        );

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task RefreshWithValidTokenReturns200WithNewTokenPair()
    {
        HttpClient client = _factory.CreateClient();

        HttpResponseMessage registerResponse = await client.PostAsync(
            "/api/auth/register",
            JsonContent.Create(new { Email = "test@test.com", Password = "password" })
        );
        AuthResponse? auth =
            await registerResponse.Content.ReadFromJsonAsync<AuthResponse>();

        HttpResponseMessage response = await client.PostAsync(
            "/api/auth/refresh",
            JsonContent.Create(new { auth!.RefreshToken })
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AuthResponse? result = await response.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(result);
        Assert.NotEmpty(result.AccessToken);
        Assert.NotEmpty(result.RefreshToken);
        Assert.NotEqual(auth.RefreshToken, result.RefreshToken);
    }

    [Fact]
    public async Task RefreshWithUnknownTokenReturns401()
    {
        HttpClient client = _factory.CreateClient();

        HttpResponseMessage response = await client.PostAsync(
            "/api/auth/refresh",
            JsonContent.Create(new { RefreshToken = "nonexistent-token" })
        );

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task RefreshWithAlreadyUsedTokenReturns401()
    {
        HttpClient client = _factory.CreateClient();

        HttpResponseMessage registerResponse = await client.PostAsync(
            "/api/auth/register",
            JsonContent.Create(new { Email = "test@test.com", Password = "password" })
        );
        AuthResponse? auth =
            await registerResponse.Content.ReadFromJsonAsync<AuthResponse>();

        _ = await client.PostAsync(
            "/api/auth/refresh",
            JsonContent.Create(new { auth!.RefreshToken })
        );

        HttpResponseMessage response = await client.PostAsync(
            "/api/auth/refresh",
            JsonContent.Create(new { auth.RefreshToken })
        );

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static JsonContent Credentials(string email, string password)
    {
        return JsonContent.Create(new { Email = email, Password = password });
    }

    [Theory]
    [InlineData("not-an-email")]
    [InlineData("user@")]
    [InlineData("@test.com")]
    [InlineData("us er@test.com")]
    [InlineData("user@test@test.com")]
    public async Task RegisterWithInvalidEmailReturns400(string email)
    {
        HttpClient client = _factory.CreateClient();

        HttpResponseMessage response = await client.PostAsync(
            "/api/auth/register",
            Credentials(email, "password")
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync();
        Assert.Contains("Email", body);
        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.Users.AnyAsync());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task RegisterWithBlankPasswordReturns400(string password)
    {
        HttpClient client = _factory.CreateClient();

        HttpResponseMessage response = await client.PostAsync(
            "/api/auth/register",
            Credentials("test@test.com", password)
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(
            "application/problem+json",
            response.Content.Headers.ContentType?.MediaType
        );
        string body = await response.Content.ReadAsStringAsync();
        Assert.Contains("Password", body);
    }

    [Fact]
    public async Task RegisterWithPasswordLongerThanBcryptLimitReturns400()
    {
        HttpClient client = _factory.CreateClient();

        HttpResponseMessage response = await client.PostAsync(
            "/api/auth/register",
            Credentials("test@test.com", new string('a', 73))
        );

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task RegisterAcceptsOneCharacterPasswordByDefault()
    {
        HttpClient client = _factory.CreateClient();

        HttpResponseMessage response = await client.PostAsync(
            "/api/auth/register",
            Credentials("test@test.com", "p")
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task RegisterWithPasswordShorterThanConfiguredMinimumReturns400()
    {
        HttpClient client = _factory
            .WithWebHostBuilder(builder =>
                builder.ConfigureAppConfiguration(
                    (_, config) =>
                        config.AddInMemoryCollection(
                            new Dictionary<string, string?>
                            {
                                ["Auth:MinPasswordLength"] = "8",
                            }
                        )
                )
            )
            .CreateClient();

        HttpResponseMessage tooShort = await client.PostAsync(
            "/api/auth/register",
            Credentials("test@test.com", "1234567")
        );
        HttpResponseMessage longEnough = await client.PostAsync(
            "/api/auth/register",
            Credentials("test@test.com", "12345678")
        );

        Assert.Equal(HttpStatusCode.BadRequest, tooShort.StatusCode);
        Assert.Contains("8", await tooShort.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, longEnough.StatusCode);
    }

    [Fact]
    public async Task RegisterWithSameEmailInDifferentCaseReturns409()
    {
        HttpClient client = _factory.CreateClient();

        _ = await client.PostAsync(
            "/api/auth/register",
            Credentials("test@test.com", "password")
        );

        HttpResponseMessage response = await client.PostAsync(
            "/api/auth/register",
            Credentials(" Test@TEST.com ", "password")
        );

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task LoginIgnoresEmailCaseAndSurroundingWhitespace()
    {
        HttpClient client = _factory.CreateClient();

        _ = await client.PostAsync(
            "/api/auth/register",
            Credentials("Test@Test.com", "password")
        );

        HttpResponseMessage response = await client.PostAsync(
            "/api/auth/login",
            Credentials(" test@TEST.com ", "password")
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
