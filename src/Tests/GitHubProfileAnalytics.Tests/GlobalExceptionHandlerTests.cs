using System.Net;
using GitHubProfileAnalytics.Exceptions;
using Microsoft.AspNetCore.Http;
using NSubstitute;
using Octokit;

namespace GitHubProfileAnalytics.Tests;

public sealed class GlobalExceptionHandlerTests
{
    private static IResponse ForbiddenResponse(
        Dictionary<string, string>? headers = null,
        DateTimeOffset? rateLimitReset = null
    )
    {
        IResponse response = Substitute.For<IResponse>();
        _ = response.StatusCode.Returns(HttpStatusCode.Forbidden);
        _ = response.Headers.Returns(headers ?? []);
        _ = response.ApiInfo.Returns(
            new ApiInfo(
                new Dictionary<string, Uri>(),
                [],
                [],
                string.Empty,
                new RateLimit(
                    5000,
                    0,
                    (rateLimitReset ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds()
                )
            )
        );
        return response;
    }

    private static async Task<(
        HttpContext HttpContext,
        ProblemDetailsContext? Written
    )> HandleAsync(Exception exception)
    {
        ProblemDetailsContext? written = null;
        IProblemDetailsService problemDetailsService =
            Substitute.For<IProblemDetailsService>();
        _ = problemDetailsService
            .TryWriteAsync(Arg.Do<ProblemDetailsContext>(c => written = c))
            .Returns(true);
        var httpContext = new DefaultHttpContext();
        var sut = new GlobalExceptionHandler(problemDetailsService);

        bool handled = await sut.TryHandleAsync(
            httpContext,
            exception,
            CancellationToken.None
        );

        Assert.True(handled);
        return (httpContext, written);
    }

    [Fact]
    public async Task InvalidGitHubUsernameExceptionReturns400()
    {
        (HttpContext httpContext, ProblemDetailsContext? written) = await HandleAsync(
            new InvalidGitHubUsernameException()
        );

        Assert.Equal(StatusCodes.Status400BadRequest, httpContext.Response.StatusCode);
        Assert.NotNull(written);
        Assert.Equal(StatusCodes.Status400BadRequest, written.ProblemDetails.Status);
        Assert.Contains("GitHub username", written.ProblemDetails.Detail);
    }

    [Fact]
    public async Task NotFoundExceptionReturns404()
    {
        (HttpContext httpContext, ProblemDetailsContext? written) = await HandleAsync(
            new NotFoundException("Not found", HttpStatusCode.NotFound)
        );

        Assert.Equal(StatusCodes.Status404NotFound, httpContext.Response.StatusCode);
        Assert.NotNull(written);
        Assert.Equal(StatusCodes.Status404NotFound, written.ProblemDetails.Status);
        Assert.Null(written.ProblemDetails.Detail);
        Assert.False(httpContext.Response.Headers.ContainsKey("Retry-After"));
    }

    [Fact]
    public async Task RateLimitExceededReturns503WithRetryAfter()
    {
        var exception = new RateLimitExceededException(
            ForbiddenResponse(rateLimitReset: DateTimeOffset.UtcNow.AddSeconds(120))
        );

        (HttpContext httpContext, ProblemDetailsContext? written) = await HandleAsync(
            exception
        );

        Assert.Equal(
            StatusCodes.Status503ServiceUnavailable,
            httpContext.Response.StatusCode
        );
        int retryAfter = int.Parse(httpContext.Response.Headers.RetryAfter.ToString());
        Assert.InRange(retryAfter, 110, 120);
        Assert.NotNull(written);
        Assert.Equal(
            StatusCodes.Status503ServiceUnavailable,
            written.ProblemDetails.Status
        );
        Assert.Contains("rate limit", written.ProblemDetails.Detail);
        Assert.Same(exception, written.Exception);
    }

    [Fact]
    public async Task AbuseExceptionReturns503WithRetryAfterFromGitHub()
    {
        (HttpContext httpContext, _) = await HandleAsync(
            new AbuseException(
                ForbiddenResponse(
                    new Dictionary<string, string> { ["Retry-After"] = "30" }
                )
            )
        );

        Assert.Equal(
            StatusCodes.Status503ServiceUnavailable,
            httpContext.Response.StatusCode
        );
        Assert.Equal("30", httpContext.Response.Headers.RetryAfter.ToString());
    }

    [Fact]
    public async Task AbuseExceptionWithoutRetryAfterReturns503WithoutHeader()
    {
        (HttpContext httpContext, _) = await HandleAsync(
            new AbuseException(ForbiddenResponse())
        );

        Assert.Equal(
            StatusCodes.Status503ServiceUnavailable,
            httpContext.Response.StatusCode
        );
        Assert.False(httpContext.Response.Headers.ContainsKey("Retry-After"));
    }

    [Fact]
    public async Task SecondaryRateLimitExceededReturns503()
    {
        (HttpContext httpContext, ProblemDetailsContext? written) = await HandleAsync(
            new SecondaryRateLimitExceededException(ForbiddenResponse())
        );

        Assert.Equal(
            StatusCodes.Status503ServiceUnavailable,
            httpContext.Response.StatusCode
        );
        Assert.NotNull(written);
        Assert.Contains("rate limit", written.ProblemDetails.Detail);
    }

    [Fact]
    public async Task OtherGitHubApiErrorReturns502()
    {
        (HttpContext httpContext, ProblemDetailsContext? written) = await HandleAsync(
            new AuthorizationException(HttpStatusCode.Unauthorized, null)
        );

        Assert.Equal(StatusCodes.Status502BadGateway, httpContext.Response.StatusCode);
        Assert.NotNull(written);
        Assert.Equal(StatusCodes.Status502BadGateway, written.ProblemDetails.Status);
        Assert.Equal("GitHub API request failed.", written.ProblemDetails.Detail);
        Assert.False(httpContext.Response.Headers.ContainsKey("Retry-After"));
    }

    [Fact]
    public async Task GitHubNetworkFailureReturns502()
    {
        (HttpContext httpContext, ProblemDetailsContext? written) = await HandleAsync(
            new HttpRequestException("Name or service not known (api.github.com:443)")
        );

        Assert.Equal(StatusCodes.Status502BadGateway, httpContext.Response.StatusCode);
        Assert.NotNull(written);
        Assert.Equal(StatusCodes.Status502BadGateway, written.ProblemDetails.Status);
        Assert.Equal("GitHub API request failed.", written.ProblemDetails.Detail);
    }

    [Fact]
    public async Task GitHubTimeoutReturns504()
    {
        // Taken from the real client, so that the test fails if Octokit or
        // HttpClient starts reporting a timeout differently.
        using var gitHub = new FakeGitHubApi { NeverResponds = true };
        GitHubClient client = gitHub.CreateClient();
        client.SetRequestTimeout(TimeSpan.FromMilliseconds(1));
        Exception timeout = await Assert.ThrowsAnyAsync<Exception>(() =>
            client.User.Get("octocat")
        );

        (HttpContext httpContext, ProblemDetailsContext? written) = await HandleAsync(
            timeout
        );

        Assert.Equal(
            StatusCodes.Status504GatewayTimeout,
            httpContext.Response.StatusCode
        );
        Assert.NotNull(written);
        Assert.Equal(StatusCodes.Status504GatewayTimeout, written.ProblemDetails.Status);
        Assert.Equal(
            "GitHub API did not respond in time.",
            written.ProblemDetails.Detail
        );
        Assert.False(httpContext.Response.Headers.ContainsKey("Retry-After"));
    }

    [Fact]
    public async Task CancellationThatIsNotATimeoutReturns500()
    {
        (HttpContext httpContext, _) = await HandleAsync(new TaskCanceledException());

        Assert.Equal(
            StatusCodes.Status500InternalServerError,
            httpContext.Response.StatusCode
        );
    }

    [Fact]
    public async Task UnknownExceptionReturns500()
    {
        (HttpContext httpContext, ProblemDetailsContext? written) = await HandleAsync(
            new InvalidOperationException("boom")
        );

        Assert.Equal(
            StatusCodes.Status500InternalServerError,
            httpContext.Response.StatusCode
        );
        Assert.NotNull(written);
        Assert.Equal(
            StatusCodes.Status500InternalServerError,
            written.ProblemDetails.Status
        );
        Assert.Null(written.ProblemDetails.Detail);
    }
}
