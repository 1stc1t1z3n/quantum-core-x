using AwesomeAssertions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using QuantumCore.Game.PlayerUtils;
using Xunit;

namespace Game.Tests;

/// <summary>The optional refine files (docs/design/melhoria-de-itens.md), with invented rows</summary>
public class RefineTablesTests
{
    [Fact]
    public void ParseRows_ReadsSetCostChanceAndMaterials()
    {
        var skipped = new List<int>();
        var rows = RefineTables.ParseRows("""
            # set cost prob  vnum count ...
            7  10000  60  9001 3  9002 1
            8  0      100
            9  5      0   9001 1          # chance 0 is not valid
            10 5      50  9001            # a material without count
            11 5      50  9001 0          # a count of 0
            12 5      50  1 1 2 1 3 1 4 1 5 1 6 1
            7  20000  70  9001 4          # the last line of a set counts
            x  1      1
            13 2147483648 50              # more than the client and the charge can hold
            14 2147483647 50
            """, (line, _) => skipped.Add(line));

        rows.Keys.Should().BeEquivalentTo(new ushort[] { 7, 8, 14 });
        rows[7].Should().BeEquivalentTo(new RefineRow(20000, 70, [new(9001, 4)]));
        rows[8].Materials.Should().BeEmpty();
        skipped.Should().Equal(4, 5, 6, 7, 9, 10);
    }

    [Fact]
    public void ParseScrolls_ByKind_SkipsTheRest()
    {
        var skipped = new List<int>();
        var scrolls = RefineTables.ParseScrolls("""
            9100 blessing
            9101 DESTROY
            9102 fixed 100 0 3
            9103 fixed 80
            9104 levels 100 90 80 70 60 50 40 30 20
            9105 levels 1 2 3
            9106 fixed 0
            9107 fixed 100 5 2
            9108 blessing 5
            9109 hyuniron
            9110
            """, (line, _) => skipped.Add(line));

        scrolls.Keys.Should().BeEquivalentTo(new uint[] { 9100, 9101, 9102, 9103, 9104 });
        scrolls[9102].Chances.Should().Equal(100);
        (scrolls[9102].MinLevel, scrolls[9102].MaxLevel).Should().Be((0, 3));
        scrolls[9104].Chances.Should().HaveCount(9);
        skipped.Should().Equal(6, 7, 8, 9, 10, 11);
    }

    [Fact]
    public async Task Load_MissingFiles_LeavesTheTablesEmpty()
    {
        var tables = new RefineTables(NullLogger<RefineTables>.Instance, new NullFileProvider());

        await tables.LoadAsync(TestContext.Current.CancellationToken);

        (tables.Rows, tables.Scrolls).Should().BeEquivalentTo((new Dictionary<ushort, RefineRow>(),
            new Dictionary<uint, RefineScroll>()));
    }

    /// <summary>A server without the files starts and says in the log, clearly, that refining is off</summary>
    [Fact]
    public async Task Load_WithoutFiles_LogsThatRefiningIsOff()
    {
        var logger = new CollectingLogger();
        var tables = new RefineTables(logger, new NullFileProvider());

        await tables.LoadAsync(TestContext.Current.CancellationToken);

        logger.Warnings.Should().Contain(x => x.Contains("refining is OFF", StringComparison.Ordinal));
    }

    private sealed class CollectingLogger : Microsoft.Extensions.Logging.ILogger<RefineTables>
    {
        public List<string> Warnings { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId,
            TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == Microsoft.Extensions.Logging.LogLevel.Warning) Warnings.Add(formatter(state, exception));
        }
    }
}
