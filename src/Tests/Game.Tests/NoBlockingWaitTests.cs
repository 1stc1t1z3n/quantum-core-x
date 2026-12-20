using System.Text.RegularExpressions;
using System.Xml.Linq;
using AwesomeAssertions;

namespace Game.Tests;

/// <summary>
/// S1-02 (rule 2): no sync-over-async. A <c>.Wait()</c>, <c>.Result</c> or <c>GetResult()</c> on a task blocks its
/// thread until the database or the cache answers: on the tick that froze the whole world, anywhere else it holds a
/// pool thread. A scan of the sources of every project in QuantumCore.slnx but the tests (so a new project is
/// covered by itself), not of the IL: every async method's state machine calls TaskAwaiter.GetResult.
/// </summary>
public partial class NoBlockingWaitTests
{
    // .Wait() with no argument: SemaphoreSlim.Wait(0) is a try-acquire, and the game's Wait(x, y) a move
    [GeneratedRegex(@"\.Wait\(\)|\.Result\b|\.GetResult\(\)|Task\.WaitAll\(|Task\.WaitAny\(")]
    private static partial Regex Blocking();

    /// <summary>A <c>.Result</c> that is not a task's: each one by its exact text</summary>
    private static readonly string[] NotATask =
    [
        "success.Result", // LoginSuccess.Result, the packet's byte (HeadlessClient)
    ];

    [Fact]
    public void TheServer_NeverBlocksOnATask()
    {
        var src = Src();
        var sep = Path.DirectorySeparatorChar;
        var found = Projects(src)
            .SelectMany(dir => Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{sep}bin{sep}", StringComparison.Ordinal) &&
                        !f.Contains($"{sep}obj{sep}", StringComparison.Ordinal))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (File: f, Line: i + 1, Text: line)))
            .Where(x => IsBlocking(x.Text))
            .Select(x => $"{Path.GetRelativePath(src, x.File)}:{x.Line}: {x.Text.Trim()}")
            .ToList();

        found.Should().BeEmpty("await it, or hand it off the caller's thread (S1-02)");
    }

    [Theory]
    [InlineData("WarpAsync(packet).Wait();", true)]
    [InlineData("var x = task.Result;", true)]
    [InlineData("task.GetAwaiter().GetResult();", true)]
    [InlineData("Task.WaitAll(a, b);", true)]
    [InlineData("Task.WaitAny(a, b);", true)]
    [InlineData("if (!_dbLock.Wait(0)) return;", false)]
    [InlineData("ctx.Connection.Player.Wait(x, y);", false)]
    [InlineData("LoginSuccess success => new LoginSuccess { Result = success.Result },", false)]
    [InlineData("// WarpAsync(packet).Wait() blocked here", false)]
    public void ThePattern_FindsTheBlockingCalls(string line, bool blocking)
    {
        ArgumentNullException.ThrowIfNull(line);
        IsBlocking(line).Should().Be(blocking);
    }

    private static bool IsBlocking(string line)
    {
        var code = line.TrimStart();
        if (code.StartsWith("//", StringComparison.Ordinal) || code.StartsWith("///", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var allowed in NotATask) code = code.Replace(allowed, "", StringComparison.Ordinal);
        return Blocking().IsMatch(code);
    }

    /// <summary>The folders of the solution's projects, the tests' own left out (a test may wait on a task)</summary>
    private static IEnumerable<string> Projects(string src) =>
        XDocument.Load(Path.Combine(src, "QuantumCore.slnx"))
            .Descendants("Project")
            .Select(p => (string)p.Attribute("Path")!)
            .Where(p => !p.StartsWith("Tests/", StringComparison.Ordinal))
            .Select(p => Path.GetDirectoryName(Path.Combine(src, p))!);

    /// <summary>src/, found from the test's own folder (src/Tests/Game.Tests/bin/...)</summary>
    private static string Src()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "QuantumCore.slnx"))) return dir.FullName;
        }

        throw new InvalidOperationException("QuantumCore.slnx not found above " + AppContext.BaseDirectory);
    }
}
