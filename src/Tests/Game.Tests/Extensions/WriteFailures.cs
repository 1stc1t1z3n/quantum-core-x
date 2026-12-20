using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Game.Tests.Extensions;

/// <summary>
/// The database refuses some writes, on any provider: what the SQLite triggers (RAISE(ABORT)) did, as an EF Core
/// interceptor registered in DI (<c>GameDbContext</c> takes it). A refused command throws a <see cref="DbException"/>
/// before it reaches the database, so the transaction rolls back like after a trigger; SELECTs (and the queue's
/// SELECT 1) still answer.
/// </summary>
internal sealed partial class WriteFailures : DbCommandInterceptor
{
    private volatile Func<DbCommand, bool>? _refuse;

    /// <summary>Refuses every <paramref name="statement"/> (INSERT, UPDATE or DELETE) on <paramref name="table"/></summary>
    public void On(string statement, string table) => When(Matches(statement, table));

    /// <summary>Refuses the commands <paramref name="refuse"/> picks; null refuses nothing</summary>
    public void When(Func<DbCommand, bool>? refuse) => _refuse = refuse;

    public void Stop() => _refuse = null;

    /// <summary>A command with this statement on this table, quoted as any provider quotes it (` " [])</summary>
    public static Func<DbCommand, bool> Matches(string statement, string table)
    {
        var pattern = statement.ToUpperInvariant() switch
        {
            "INSERT" => $@"\bINSERT\s+INTO\s+{table}\b",
            "UPDATE" => $@"\bUPDATE\s+{table}\b",
            "DELETE" => $@"\bDELETE\b[^;]*?\bFROM\s+{table}\b", // MySQL: DELETE `i` FROM `Items` AS `i`
            _ => throw new ArgumentOutOfRangeException(nameof(statement), statement, null),
        };
        var regex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return command => regex.IsMatch(Unquoted().Replace(command.CommandText, ""));
    }

    [GeneratedRegex("[`\"\\[\\]]")]
    private static partial Regex Unquoted();

    private void Check(DbCommand command)
    {
        if (_refuse?.Invoke(command) == true) throw new RefusedException();
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result)
    {
        Check(command);
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Check(command);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData,
        InterceptionResult<int> result)
    {
        Check(command);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Check(command);
        return ValueTask.FromResult(result);
    }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData,
        InterceptionResult<object> result)
    {
        Check(command);
        return result;
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command,
        CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Check(command);
        return ValueTask.FromResult(result);
    }

    /// <summary>What a trigger's RAISE(ABORT) gives: a provider error (EF wraps it in DbUpdateException on save)</summary>
    private sealed class RefusedException() : DbException("simulated failure");
}
