namespace GitHubProfileAnalytics.Services.GitHub;

/// <summary>
/// Cancels requests to GitHub when the client whose request they serve disconnects.
/// </summary>
/// <remarks>
/// Most methods of Octokit, among them all that fetch several pages, do not take a
/// cancellation token. Everything after the last request to GitHub, such as writing
/// the cache, is deliberately completed: the data is there and is useful to others.
/// </remarks>
public sealed class ClientDisconnectHandler(IHttpContextAccessor httpContextAccessor)
    : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken
    )
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            httpContextAccessor.HttpContext?.RequestAborted ?? CancellationToken.None
        );
        return await base.SendAsync(request, linked.Token);
    }
}
