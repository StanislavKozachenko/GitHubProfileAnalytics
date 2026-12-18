using System.Net;
using System.Text.Json;
using GitHubProfileAnalytics.Exceptions;
using GitHubProfileAnalytics.Services.GitHub;
using Octokit;

namespace GitHubProfileAnalytics.Tests;

public sealed class GitHubCommitCountTests
{
    private static readonly DateTimeOffset From = new(
        2026,
        11,
        1,
        0,
        0,
        0,
        TimeSpan.Zero
    );
    private static readonly DateTimeOffset To = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static async Task<int> GetCommitCountAsync(FakeGitHubApi gitHub)
    {
        using (gitHub)
        {
            return await new GitHubService(gitHub.CreateClient()).GetCommitCountAsync(
                "octocat",
                From,
                To
            );
        }
    }

    [Fact]
    public async Task CountsOnlyCommitsInPublicRepositories()
    {
        var gitHub = new FakeGitHubApi
        {
            GraphQLResponse = /*lang=json,strict*/
                """
                {"data":{"user":{"contributionsCollection":{
                  "totalCommitContributions":12,
                  "commitContributionsByRepository":[
                    {"repository":{"isPrivate":false},"contributions":{"totalCount":7}},
                    {"repository":{"isPrivate":true},"contributions":{"totalCount":3}},
                    {"repository":{"isPrivate":true},"contributions":{"totalCount":2}}
                  ]}}}}
                """,
        };

        Assert.Equal(7, await GetCommitCountAsync(gitHub));
    }

    [Fact]
    public async Task SendsUsernameAndPeriodAsVariables()
    {
        var gitHub = new FakeGitHubApi();

        _ = await GetCommitCountAsync(gitHub);

        Assert.Equal(["https://api.github.com/graphql"], gitHub.Requests);
        using JsonDocument request = JsonDocument.Parse(gitHub.GraphQLRequest!);
        JsonElement variables = request.RootElement.GetProperty("variables");
        Assert.Equal("octocat", variables.GetProperty("login").GetString());
        Assert.Equal("2026-11-01T00:00:00Z", variables.GetProperty("from").GetString());
        Assert.Equal("2026-12-01T00:00:00Z", variables.GetProperty("to").GetString());
    }

    [Fact]
    public async Task OrganizationsAndAppsHaveNoCommits()
    {
        var gitHub = new FakeGitHubApi
        {
            GraphQLResponse = /*lang=json,strict*/
                """
                {"data":{"user":null},"errors":[{"type":"NOT_FOUND","path":["user"],"message":"Could not resolve to a User with the login of 'dotnet'."}]}
                """,
        };

        Assert.Equal(0, await GetCommitCountAsync(gitHub));
    }

    [Fact]
    public async Task RateLimitReportedWithStatus200IsARateLimitError()
    {
        var gitHub = new FakeGitHubApi
        {
            GraphQLResponse = /*lang=json,strict*/
                """
                {"errors":[{"type":"RATE_LIMITED","message":"API rate limit exceeded"}]}
                """,
        };

        RateLimitExceededException ex =
            await Assert.ThrowsAsync<RateLimitExceededException>(() =>
                GetCommitCountAsync(gitHub)
            );

        Assert.InRange(
            ex.GetRetryAfterTimeSpan(),
            TimeSpan.FromMinutes(9),
            TimeSpan.FromMinutes(10)
        );
    }

    [Theory]
    [InlineData( /*lang=json,strict*/
        """{"errors":[{"type":"FORBIDDEN","message":"No access"}]}"""
    )]
    [InlineData( /*lang=json,strict*/
        """{"errors":[{"message":"Something went wrong"}],"data":null}"""
    )]
    [InlineData( /*lang=json,strict*/
        """{"data":{"user":null}}"""
    )]
    public async Task OtherGraphQLErrorsAreGitHubApiErrors(string body)
    {
        ApiException ex = await Assert.ThrowsAsync<ApiException>(() =>
            GetCommitCountAsync(new FakeGitHubApi { GraphQLResponse = body })
        );

        Assert.Contains("GraphQL", ex.Message);
    }

    [Fact]
    public async Task RejectedTokenIsAGitHubApiError()
    {
        var gitHub = new FakeGitHubApi
        {
            GraphQLStatus = HttpStatusCode.Unauthorized,
            GraphQLResponse = /*lang=json,strict*/
                """{"message":"Bad credentials"}""",
        };

        _ = await Assert.ThrowsAsync<AuthorizationException>(() =>
            GetCommitCountAsync(gitHub)
        );
    }

    [Fact]
    public async Task InvalidUsernameIsNotSentToGitHub()
    {
        using var gitHub = new FakeGitHubApi();

        _ = await Assert.ThrowsAsync<InvalidGitHubUsernameException>(() =>
            new GitHubService(gitHub.CreateClient()).GetCommitCountAsync(
                "../user",
                From,
                To
            )
        );

        Assert.Empty(gitHub.Requests);
    }
}
