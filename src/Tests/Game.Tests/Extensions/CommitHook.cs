using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Game.Tests.Extensions;

/// <summary>Runs something after a transaction committed, once, as a connection that fails right after it</summary>
internal sealed class CommitHook : DbTransactionInterceptor
{
    public Func<Task>? After;

    public override async Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        var after = Interlocked.Exchange(ref After, null);
        if (after is not null) await after();
    }
}
