using System.Net;
using System.Text.Json;
using GitHubProfileAnalytics.Exceptions;
using GitHubProfileAnalytics.Services.GitHub;
using Octokit;

namespace GitHubProfileAnalytics.Tests;

public sealed class GitHubContributionCountsTests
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

    private static async Task<ContributionCounts> GetContributionCountsAsync(
        FakeGitHubApi gitHub
    )
    {
        using (gitHub)
        {
            return await new GitHubService(
                gitHub.CreateClient()
            ).GetContributionCountsAsync("octocat", From, To);
        }
    }

    [Fact]
    public async Task CountsOnlyContributionsToPublicRepositories()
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
                  ],
                  "totalPullRequestContributions":21,
                  "pullRequestContributionsByRepository":[
                    {"repository":{"isPrivate":false},"contributions":{"totalCount":20}},
                    {"repository":{"isPrivate":true},"contributions":{"totalCount":1}}
                  ],
                  "totalPullRequestReviewContributions":9,
                  "pullRequestReviewContributionsByRepository":[
                    {"repository":{"isPrivate":true},"contributions":{"totalCount":5}},
                    {"repository":{"isPrivate":false},"contributions":{"totalCount":4}}
                  ],
                  "totalIssueContributions":17,
                  "issueContributionsByRepository":[
                    {"repository":{"isPrivate":false},"contributions":{"totalCount":11}},
                    {"repository":{"isPrivate":true},"contributions":{"totalCount":6}}
                  ]}}}}
                """,
        };

        Assert.Equal(
            new ContributionCounts(7, 20, 4, 11),
            await GetContributionCountsAsync(gitHub)
        );
    }

    [Fact]
    public async Task SendsUsernameAndPeriodAsVariables()
    {
        var gitHub = new FakeGitHubApi();

        _ = await GetContributionCountsAsync(gitHub);

        Assert.Equal(["https://api.github.com/graphql"], gitHub.Requests);
        using JsonDocument request = JsonDocument.Parse(gitHub.GraphQLRequest!);
        JsonElement variables = request.RootElement.GetProperty("variables");
        Assert.Equal("octocat", variables.GetProperty("login").GetString());
        Assert.Equal("2026-11-01T00:00:00Z", variables.GetProperty("from").GetString());
        Assert.Equal("2026-12-01T00:00:00Z", variables.GetProperty("to").GetString());
    }

    [Fact]
    public async Task OrganizationsAndAppsHaveNoContributions()
    {
        var gitHub = new FakeGitHubApi
        {
            GraphQLResponse = /*lang=json,strict*/
                """
                {"data":{"user":null},"errors":[{"type":"NOT_FOUND","path":["user"],"message":"Could not resolve to a User with the login of 'dotnet'."}]}
                """,
        };

        Assert.Equal(
            new ContributionCounts(0, 0, 0, 0),
            await GetContributionCountsAsync(gitHub)
        );
    }

    [Theory]
    [InlineData("RATE_LIMITED")]
    [InlineData("RATE_LIMIT")]
    public async Task RateLimitReportedWithStatus200IsARateLimitError(string type)
    {
        var gitHub = new FakeGitHubApi
        {
            GraphQLResponse = $$"""
                {"errors":[{"type":"{{type}}","message":"API rate limit exceeded"}]}
                """,
        };

        RateLimitExceededException ex =
            await Assert.ThrowsAsync<RateLimitExceededException>(() =>
                GetContributionCountsAsync(gitHub)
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
            GetContributionCountsAsync(new FakeGitHubApi { GraphQLResponse = body })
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
            GetContributionCountsAsync(gitHub)
        );
    }

    [Fact]
    public async Task InvalidUsernameIsNotSentToGitHub()
    {
        using var gitHub = new FakeGitHubApi();

        _ = await Assert.ThrowsAsync<InvalidGitHubUsernameException>(() =>
            new GitHubService(gitHub.CreateClient()).GetContributionCountsAsync(
                "../user",
                From,
                To
            )
        );

        Assert.Empty(gitHub.Requests);
    }
}
