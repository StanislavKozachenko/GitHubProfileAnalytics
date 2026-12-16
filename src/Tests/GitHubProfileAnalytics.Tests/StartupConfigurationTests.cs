using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace GitHubProfileAnalytics.Tests;

public sealed class StartupConfigurationTests
{
    private const string ValidKey = "0123456789abcdef0123456789abcdef";

    private static WebApplicationFactory<Program> CreateFactory(
        string? jwtKey = ValidKey,
        string? gitHubToken = "test-token",
        string? connectionString = "Host=unused"
    )
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration(
                (_, config) =>
                    config.AddInMemoryCollection(
                        new Dictionary<string, string?>
                        {
                            ["Jwt:Key"] = jwtKey,
                            ["Jwt:Issuer"] = "test-issuer",
                            ["Jwt:Audience"] = "test-audience",
                            ["GitHub:Token"] = gitHubToken,
                            ["ConnectionStrings:DefaultConnection"] = connectionString,
                        }
                    )
            )
        );
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void StartupFailsWhenJwtKeyIsMissing(string? jwtKey)
    {
        using WebApplicationFactory<Program> factory = CreateFactory(jwtKey);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            factory.CreateClient
        );

        Assert.Contains("Jwt:Key", ex.Message);
        Assert.Contains("not configured", ex.Message);
    }

    [Fact]
    public void StartupFailsWhenJwtKeyIsTooShortForHmacSha256()
    {
        using WebApplicationFactory<Program> factory = CreateFactory(ValidKey[..31]);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            factory.CreateClient
        );

        Assert.Contains("Jwt:Key", ex.Message);
        Assert.Contains("32", ex.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void StartupFailsWhenGitHubTokenIsMissing(string? token)
    {
        using WebApplicationFactory<Program> factory = CreateFactory(gitHubToken: token);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            factory.CreateClient
        );

        Assert.Equal("GitHub:Token is not configured", ex.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void StartupFailsWhenConnectionStringIsMissing(string? connectionString)
    {
        using WebApplicationFactory<Program> factory = CreateFactory(
            connectionString: connectionString
        );

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            factory.CreateClient
        );

        Assert.Equal("ConnectionStrings:DefaultConnection is not configured", ex.Message);
    }

    [Fact]
    public async Task StartsWithShortestValidJwtKey()
    {
        using WebApplicationFactory<Program> factory = CreateFactory(ValidKey);
        HttpClient client = factory.CreateClient();

        HttpResponseMessage response = await client.GetAsync("/api/github/someuser");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
