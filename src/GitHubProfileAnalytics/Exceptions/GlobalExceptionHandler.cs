using System.Globalization;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Net.Http.Headers;
using Octokit;

namespace GitHubProfileAnalytics.Exceptions;

public sealed class GlobalExceptionHandler(IProblemDetailsService problemDetailsService)
    : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken
    )
    {
        httpContext.Response.StatusCode = exception switch
        {
            InvalidGitHubUsernameException => StatusCodes.Status400BadRequest,
            NotFoundException => StatusCodes.Status404NotFound,
            RateLimitExceededException
            or SecondaryRateLimitExceededException
            or AbuseException => StatusCodes.Status503ServiceUnavailable,
            // HttpRequestException: GitHub could not be reached at all
            ApiException or HttpRequestException => StatusCodes.Status502BadGateway,
            // HttpClient reports its timeout as a cancellation caused by a
            // TimeoutException. Nothing else in the application calls out over HTTP.
            TaskCanceledException { InnerException: TimeoutException } =>
                StatusCodes.Status504GatewayTimeout,
            _ => StatusCodes.Status500InternalServerError,
        };

        TimeSpan? retryAfter = exception switch
        {
            RateLimitExceededException rateLimit => rateLimit.GetRetryAfterTimeSpan(),
            AbuseException { RetryAfterSeconds: int seconds } => TimeSpan.FromSeconds(
                seconds
            ),
            _ => null,
        };

        if (retryAfter is TimeSpan delay)
        {
            httpContext.Response.Headers[HeaderNames.RetryAfter] = (
                (long)Math.Ceiling(delay.TotalSeconds)
            ).ToString(CultureInfo.InvariantCulture);
        }

        return await problemDetailsService.TryWriteAsync(
            new ProblemDetailsContext
            {
                HttpContext = httpContext,
                Exception = exception,
                ProblemDetails =
                {
                    Status = httpContext.Response.StatusCode,
                    Detail = httpContext.Response.StatusCode switch
                    {
                        StatusCodes.Status400BadRequest =>
                            "A GitHub username can contain only letters, digits, "
                                + "'-', '_', '[' and ']'.",
                        StatusCodes.Status503ServiceUnavailable =>
                            "GitHub API rate limit exceeded. Try again later.",
                        StatusCodes.Status502BadGateway => "GitHub API request failed.",
                        StatusCodes.Status504GatewayTimeout =>
                            "GitHub API did not respond in time.",
                        _ => null,
                    },
                },
            }
        );
    }
}
