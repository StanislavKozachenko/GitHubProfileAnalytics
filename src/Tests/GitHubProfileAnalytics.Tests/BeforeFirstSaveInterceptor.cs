using Microsoft.EntityFrameworkCore.Diagnostics;

namespace GitHubProfileAnalytics.Tests;

/// <summary>
/// Runs an action right before the first SaveChanges of a context, to simulate
/// a concurrent request that gets in between a read and the following write.
/// </summary>
public sealed class BeforeFirstSaveInterceptor(Func<Task> action) : SaveChangesInterceptor
{
    private bool _done;

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default
    )
    {
        if (!_done)
        {
            _done = true;
            await action();
        }

        return await base.SavingChangesAsync(eventData, result, cancellationToken);
    }
}
