using System.Diagnostics;
using GitHubProfileAnalytics.Extensions;
using GitHubProfileAnalytics.Services.GitHub;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Octokit;

namespace GitHubProfileAnalytics.Tests;

public sealed class GitHubClientFactoryTests
{
    private static IConfiguration CreateConfiguration(string? timeoutSeconds)
    {
        return new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["GitHub:Token"] = "test-token",
                    ["GitHub:TimeoutSeconds"] = timeoutSeconds,
                }
            )
            .Build();
    }

    [Fact]
    public void TimeoutIs15SecondsByDefault()
    {
        Assert.Equal(
            TimeSpan.FromSeconds(15),
            CreateConfiguration(null).GetGitHubTimeout()
        );
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    public void TimeoutMustBePositive(string timeoutSeconds)
    {
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            CreateConfiguration(timeoutSeconds).GetGitHubTimeout()
        );

        Assert.Contains("GitHub:TimeoutSeconds", ex.Message);
    }

    [Fact]
    public async Task RequestIsAbandonedAfterConfiguredTimeout()
    {
        using var gitHub = new FakeGitHubApi { NeverResponds = true };
        GitHubClient client = GitHubClientFactory.Create(
            CreateConfiguration("1"),
            new HttpContextAccessor(),
            () => gitHub
        );
        var elapsed = Stopwatch.StartNew();

        TaskCanceledException ex = await Assert.ThrowsAsync<TaskCanceledException>(() =>
            client.User.Get("octocat")
        );

        _ = Assert.IsType<TimeoutException>(ex.InnerException);
        Assert.InRange(elapsed.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task RequestsAreSentWithConfiguredToken()
    {
        using var gitHub = new FakeGitHubApi();
        GitHubClient client = GitHubClientFactory.Create(
            CreateConfiguration(null),
            new HttpContextAccessor(),
            () => gitHub
        );

        _ = await client.User.Get("octocat");

        Assert.Equal("test-token", client.Credentials.GetToken());
        Assert.Equal(["https://api.github.com/users/octocat"], gitHub.Requests);
    }
}
