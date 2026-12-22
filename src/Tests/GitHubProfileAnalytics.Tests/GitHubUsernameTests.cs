using GitHubProfileAnalytics.Exceptions;
using GitHubProfileAnalytics.Services.Analytics;
using GitHubProfileAnalytics.Services.GitHub;
using Octokit;

namespace GitHubProfileAnalytics.Tests;

public sealed class GitHubUsernameTests
{
    // Each of these would make Octokit request something other than
    // /users/{username}: another endpoint, the API root or a query string.
    public static TheoryData<string> UnsafeUsernames =>
        [
            "../user",
            "..\\user",
            "../orgs/acme",
            "../repos/acme/private-repo",
            "..",
            ".",
            "octocat/../../user",
            "octocat?per_page=1",
            "octocat#fragment",
            "%2E%2E",
            "..%2Fuser",
            "octo cat",
            " ",
            "",
        ];

    public static TheoryData<string> RealUsernames =>
        ["octocat", "Octo-Cat-1", "mona_acme", "dependabot[bot]", "a"];

    [Theory]
    [MemberData(nameof(UnsafeUsernames))]
    [InlineData(null)]
    [InlineData("octocat\n")]
    [InlineData("octocat:x")]
    [InlineData("octocat@github")]
    [InlineData("john.doe")]
    [InlineData("\u043e\u0441\u0442\u043e")]
    public void IsValidRejectsValuesThatCannotBeALogin(string? username)
    {
        Assert.False(GitHubUsername.IsValid(username));
    }

    [Theory]
    [MemberData(nameof(RealUsernames))]
    public void IsValidAcceptsLogins(string username)
    {
        Assert.True(GitHubUsername.IsValid(username));
        GitHubUsername.EnsureValid(username);
    }

    [Fact]
    public void EnsureValidThrowsForUnsafeUsername()
    {
        InvalidGitHubUsernameException exception =
            Assert.Throws<InvalidGitHubUsernameException>(() =>
                GitHubUsername.EnsureValid("../user")
            );

        // The message must not echo the input: it ends up in logs.
        Assert.Equal("Not a valid GitHub username", exception.Message);
    }

    [Theory]
    [MemberData(nameof(UnsafeUsernames))]
    public async Task GetProfileSendsNothingToGitHubForUnsafeUsername(string username)
    {
        using var gitHub = new FakeGitHubApi();
        var sut = new GitHubService(gitHub.CreateClient());

        _ = await Assert.ThrowsAsync<InvalidGitHubUsernameException>(() =>
            sut.GetProfileAsync(username)
        );

        Assert.Empty(gitHub.Requests);
    }

    [Theory]
    [MemberData(nameof(UnsafeUsernames))]
    public async Task GetPublicEventTimesSendsNothingToGitHubForUnsafeUsername(
        string username
    )
    {
        using var gitHub = new FakeGitHubApi();
        var sut = new GitHubService(gitHub.CreateClient());

        _ = await Assert.ThrowsAsync<InvalidGitHubUsernameException>(() =>
            sut.GetPublicEventTimesAsync(username)
        );

        Assert.Empty(gitHub.Requests);
    }

    [Theory]
    [MemberData(nameof(UnsafeUsernames))]
    public async Task GetAnalyticsSendsNothingToGitHubForUnsafeUsername(string username)
    {
        using var gitHub = new FakeGitHubApi();
        GitHubClient client = gitHub.CreateClient();
        var sut = new AnalyticsService(new GitHubService(client), client);

        _ = await Assert.ThrowsAsync<InvalidGitHubUsernameException>(() =>
            sut.GetAnalyticsAsync(username)
        );

        Assert.Empty(gitHub.Requests);
    }

    [Theory]
    [MemberData(nameof(RealUsernames))]
    public async Task GetAnalyticsRequestsOnlyTheUsersEndpointsForRealUsername(
        string username
    )
    {
        using var gitHub = new FakeGitHubApi();
        GitHubClient client = gitHub.CreateClient();
        var sut = new AnalyticsService(new GitHubService(client), client);

        _ = await sut.GetAnalyticsAsync(username);

        Assert.Equal(
            [
                $"https://api.github.com/users/{username}",
                $"https://api.github.com/users/{username}/repos?per_page=100",
                $"https://api.github.com/users/{username}/events/public?per_page=100",
                "https://api.github.com/graphql",
            ],
            gitHub.Requests
        );
    }
}
