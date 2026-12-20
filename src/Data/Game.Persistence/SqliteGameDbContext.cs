using Core.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace QuantumCore.Game.Persistence;

internal class SqliteGameDbContext : GameDbContext
{
    private readonly IOptionsSnapshot<DatabaseOptions> _options;

    public SqliteGameDbContext(IOptionsSnapshot<DatabaseOptions> options, ILoggerFactory loggerFactory,
        IHostEnvironment hostEnvironment, IEnumerable<IInterceptor> interceptors) :
        base(loggerFactory, hostEnvironment, interceptors)
    {
        _options = options;
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        base.OnConfiguring(optionsBuilder);
        var opts = _options.Get(HostingOptions.MODE_GAME);
        optionsBuilder.UseSqlite(opts.ConnectionString);
    }
}