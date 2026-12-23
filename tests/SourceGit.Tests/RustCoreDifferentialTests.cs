using System.Diagnostics;
using System.Text;
using System.Text.Json;
using SourceGit.Commands;
using SourceGit.Models;

namespace SourceGit.Tests;

public class RustCoreDifferentialTests
{
    [Fact]
    public async Task SidecarIntegration_MatchesCSharpFallback()
    {
        using var repo = new TestRepo();
        repo.Write("a.txt", "one\ntwo\n");
        repo.CommitAll("root");
        repo.Write("b.txt", "x\ny\n");
        repo.CommitAll("add");
        repo.Write("a.txt", "one\nTWO\n");

        var cli = FindRustCli();
        if (cli == null)
            return;

        var shas = repo.Git("rev-list", "--reverse", "HEAD")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var expectedStatus = await new QueryLocalChanges(repo.Path, true, true).GetResultAsync();
        var expectedNumstat = await QueryCommitLineStats.RunAsync(repo.Path, shas);

        var change = new Change { Path = "a.txt", WorkTree = ChangeState.Modified };
        var diffResult = await new Diff(repo.Path, DiffOption.Combined(change), 0, false, false).ReadAsync();
        Assert.NotNull(diffResult.TextDiff);
        var oldBytes = Encoding.UTF8.GetBytes("one\ntwo\n");
        var excludedAdditions = new HashSet<int> { 2 };
        var excludedDeletions = new HashSet<int>();
        var expectedPartial = PartialChangeBuilder.Build(
            oldBytes,
            diffResult.TextDiff,
            excludedAdditions,
            excludedDeletions);
        var rawDiff = repo.GitBytes(
            "diff",
            "--no-color",
            "--no-ext-diff",
            "--full-index",
            "--patch",
            "--unified=0",
            "HEAD",
            "--",
            "a.txt");

        var oldCli = Environment.GetEnvironmentVariable("SOURCEGIT_RUST_CLI");
        var oldSidecar = Environment.GetEnvironmentVariable("SOURCEGIT_RUST_SIDECAR");
        Environment.SetEnvironmentVariable("SOURCEGIT_RUST_CLI", cli);
        Environment.SetEnvironmentVariable("SOURCEGIT_RUST_SIDECAR", "1");
        try
        {
            Assert.True(RustSidecar.IsEnabled);

            var actualStatus = await new QueryLocalChanges(repo.Path, true, true).GetResultAsync();
            var expectedChanges = expectedStatus
                .Select(changeItem => (
                    Index: changeItem.Index.ToString(),
                    WorkTree: changeItem.WorkTree.ToString(),
                    Conflict: changeItem.ConflictReason.ToString(),
                    Path: changeItem.Path,
                    OriginalPath: changeItem.OriginalPath))
                .OrderBy(changeItem => changeItem.Path, StringComparer.Ordinal)
                .ToList();
            var actualChanges = actualStatus
                .Select(changeItem => (
                    Index: changeItem.Index.ToString(),
                    WorkTree: changeItem.WorkTree.ToString(),
                    Conflict: changeItem.ConflictReason.ToString(),
                    Path: changeItem.Path,
                    OriginalPath: changeItem.OriginalPath))
                .OrderBy(changeItem => changeItem.Path, StringComparer.Ordinal)
                .ToList();
            Assert.Equal(expectedChanges, actualChanges);

            var actualNumstat = await QueryCommitLineStats.RunAsync(repo.Path, shas);
            Assert.Equal(expectedNumstat.Count, actualNumstat.Count);
            foreach (var sha in shas)
            {
                Assert.Equal(expectedNumstat[sha].AddedLines, actualNumstat[sha].AddedLines);
                Assert.Equal(expectedNumstat[sha].DeletedLines, actualNumstat[sha].DeletedLines);
            }

            var sidecarPartial = await RustSidecar.TryBuildPartialAsync(
                oldBytes,
                rawDiff,
                excludedAdditions,
                excludedDeletions);
            Assert.Equal(expectedPartial, sidecarPartial);

            var diffCommand = new Diff(repo.Path, DiffOption.Combined(change), 0, false, false);
            await diffCommand.ReadAsync();
            Assert.NotNull(diffCommand.RawOutput);
            var commandPartial = await RustSidecar.TryBuildPartialAsync(
                oldBytes,
                diffCommand.RawOutput,
                excludedAdditions,
                excludedDeletions);
            Assert.Equal(expectedPartial, commandPartial);
        }
        finally
        {
            Environment.SetEnvironmentVariable("SOURCEGIT_RUST_CLI", oldCli);
            Environment.SetEnvironmentVariable("SOURCEGIT_RUST_SIDECAR", oldSidecar);
        }
    }

    [Fact]
    public async Task StatusParser_MatchesCSharp()
    {
        using var repo = new TestRepo();
        repo.Write("a.txt", "base");
        repo.Write("b.txt", "base");
        repo.CommitAll("init");
        repo.Write("a.txt", "changed");
        repo.Git("mv", "b.txt", "moved name.txt");
        repo.Write("moved name.txt", "changed");
        repo.Write("space name.txt", "untracked");

        var cli = FindRustCli();
        if (cli == null)
            return;

        var raw = repo.GitBytes(
            "--no-optional-locks",
            "-c",
            "core.untrackedCache=true",
            "-c",
            "status.showUntrackedFiles=all",
            "status",
            "-uall",
            "--ignore-submodules=dirty",
            "--porcelain=v2",
            "-z");
        var expected = await new QueryLocalChanges(repo.Path, true, true).GetResultAsync();
        var result = await RunCliAsync(cli, new[] { "parse-status" }, raw);

        Assert.True(result.ExitCode == 0, result.Stderr);
        using var document = JsonDocument.Parse(result.Stdout);
        var actual = document.RootElement.GetProperty("changes").EnumerateArray()
            .Select(element => (
                Index: element.GetProperty("index").GetString(),
                WorkTree: element.GetProperty("work_tree").GetString(),
                Conflict: element.GetProperty("conflict_reason").GetString(),
                Path: element.GetProperty("path").GetString(),
                OriginalPath: element.GetProperty("original_path").GetString()))
            .OrderBy(change => change.Path, StringComparer.Ordinal)
            .ToList();
        var wanted = expected
            .Select(change => (
                Index: change.Index.ToString(),
                WorkTree: change.WorkTree.ToString(),
                Conflict: change.ConflictReason.ToString(),
                Path: change.Path,
                OriginalPath: change.OriginalPath))
            .OrderBy(change => change.Path, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(wanted, actual);
    }

    [Fact]
    public async Task NumstatParser_MatchesCSharp()
    {
        using var repo = new TestRepo();
        repo.Write("a.txt", "one\n");
        repo.CommitAll("root");
        repo.Write("b.txt", "x\ny\nz\n");
        repo.CommitAll("add");
        repo.Write("a.txt", "one\nTWO\n");
        repo.CommitAll("modify");

        var cli = FindRustCli();
        if (cli == null)
            return;

        var shas = repo.Git("rev-list", "--reverse", "HEAD")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var args = new List<string> { "show", "--numstat", "--format=@@%H" };
        args.AddRange(shas);
        var raw = repo.GitBytes(args.ToArray());

        var expected = await QueryCommitLineStats.RunAsync(repo.Path, shas);
        var result = await RunCliAsync(cli, new[] { "parse-numstat" }, raw);

        Assert.True(result.ExitCode == 0, result.Stderr);
        using var document = JsonDocument.Parse(result.Stdout);
        var actual = document.RootElement.GetProperty("commits").EnumerateArray()
            .ToDictionary(
                element => element.GetProperty("sha").GetString(),
                element => (
                    Added: element.GetProperty("added_lines").GetInt32(),
                    Deleted: element.GetProperty("deleted_lines").GetInt32()));

        Assert.Equal(expected.Count, actual.Count);
        foreach (var sha in shas)
        {
            Assert.Equal(expected[sha].AddedLines, actual[sha].Added);
            Assert.Equal(expected[sha].DeletedLines, actual[sha].Deleted);
        }
    }

    [Fact]
    public async Task DiffParserAndPartialBuilder_MatchCSharp()
    {
        var cases = new[]
        {
            new DiffCase(
                "a.txt",
                "one\ntwo\nthree\nfour\n",
                "one\nTWO\nthree\nFOUR\n",
                new[] { 4 },
                new[] { 4 }),
            new DiffCase(
                "crlf.txt",
                "one\r\ntwo\r\n",
                "one\r\nTWO\r\n",
                Array.Empty<int>(),
                Array.Empty<int>()),
            new DiffCase(
                "nonl.txt",
                "one\ntwo\n",
                "one\ntwo\nthree",
                Array.Empty<int>(),
                Array.Empty<int>()),
        };

        using var repo = new TestRepo();
        foreach (var item in cases)
            repo.Write(item.Path, item.OldContent);
        repo.CommitAll("init");
        foreach (var item in cases)
            repo.Write(item.Path, item.NewContent);

        var cli = FindRustCli();
        if (cli == null)
            return;

        foreach (var item in cases)
        {
            var change = new Change { Path = item.Path, WorkTree = ChangeState.Modified };
            var diffResult = await new Diff(repo.Path, DiffOption.Combined(change), 0, false, false).ReadAsync();
            Assert.NotNull(diffResult.TextDiff);
            var parsed = diffResult.TextDiff;

            var rawBytes = repo.GitBytes(
                "diff",
                "--no-color",
                "--no-ext-diff",
                "--full-index",
                "--patch",
                "--unified=0",
                "HEAD",
                "--",
                item.Path);

            var parseResult = await RunCliAsync(cli, new[] { "parse-diff" }, rawBytes);
            Assert.True(parseResult.ExitCode == 0, parseResult.Stderr);
            AssertDiffMatches(parsed, Encoding.UTF8.GetString(parseResult.Stdout));

            var oldBytes = Encoding.UTF8.GetBytes(item.OldContent);
            var expected = PartialChangeBuilder.Build(
                oldBytes,
                parsed,
                new HashSet<int>(item.ExcludeAdditions),
                new HashSet<int>(item.ExcludeDeletions));

            var oldFile = Path.GetTempFileName();
            var diffFile = Path.GetTempFileName();
            try
            {
                await File.WriteAllBytesAsync(oldFile, oldBytes);
                await File.WriteAllBytesAsync(diffFile, rawBytes);
                var args = new List<string>
                {
                    "partial",
                    "--old",
                    oldFile,
                    "--diff",
                    diffFile,
                };
                if (item.ExcludeAdditions.Length > 0)
                {
                    args.Add("--exclude-additions");
                    args.Add(string.Join(',', item.ExcludeAdditions));
                }
                if (item.ExcludeDeletions.Length > 0)
                {
                    args.Add("--exclude-deletions");
                    args.Add(string.Join(',', item.ExcludeDeletions));
                }

                var partialResult = await RunCliAsync(cli, args.ToArray());
                Assert.True(partialResult.ExitCode == 0, partialResult.Stderr);
                Assert.Equal(expected, partialResult.Stdout);
            }
            finally
            {
                File.Delete(oldFile);
                File.Delete(diffFile);
            }
        }
    }

    private static void AssertDiffMatches(TextDiff expected, string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal(expected.OldHash, root.GetProperty("old_hash").GetString());
        Assert.Equal(expected.NewHash, root.GetProperty("new_hash").GetString());
        Assert.Equal(expected.AddedLines, root.GetProperty("added_lines").GetInt32());
        Assert.Equal(expected.DeletedLines, root.GetProperty("deleted_lines").GetInt32());
        Assert.Equal(expected.Lines.Count, root.GetProperty("lines").GetArrayLength());

        var lines = root.GetProperty("lines");
        for (var i = 0; i < expected.Lines.Count; i++)
        {
            var expectedLine = expected.Lines[i];
            var actualLine = lines[i];
            Assert.Equal(expectedLine.Type.ToString(), actualLine.GetProperty("kind").GetString());
            Assert.Equal(expectedLine.Content, actualLine.GetProperty("content").GetString());
            Assert.Equal(expectedLine.OldLineNumber, actualLine.GetProperty("old_line_number").GetInt32());
            Assert.Equal(expectedLine.NewLineNumber, actualLine.GetProperty("new_line_number").GetInt32());
            Assert.Equal(expectedLine.NoNewLineEndOfFile, actualLine.GetProperty("no_newline_at_eof").GetBoolean());
            Assert.Equal(
                Convert.ToHexString(expectedLine.RawContent ?? Array.Empty<byte>()).ToLowerInvariant(),
                actualLine.GetProperty("raw_content_hex").GetString());
        }
    }

    private static string FindRustCli()
    {
        var explicitPath = Environment.GetEnvironmentVariable("SOURCEGIT_RUST_CLI");
        if (!string.IsNullOrEmpty(explicitPath) && File.Exists(explicitPath))
            return explicitPath;

        var fileNames = OperatingSystem.IsWindows()
            ? new[] { "sourcegit-cli.exe", "sourcegit-cli" }
            : new[] { "sourcegit-cli" };
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            foreach (var profile in new[] { "release", "debug" })
            {
                foreach (var fileName in fileNames)
                {
                    var candidate = Path.Combine(directory.FullName, "rust", "target", profile, fileName);
                    if (File.Exists(candidate))
                        return candidate;
                }
            }

            directory = directory.Parent;
        }

        if (Environment.GetEnvironmentVariable("SOURCEGIT_REQUIRE_RUST_CLI") == "1")
            throw new InvalidOperationException("SOURCEGIT_RUST_CLI is required by this test run, but the Rust CLI was not found.");

        return null;
    }

    private static async Task<RustResult> RunCliAsync(string cli, string[] args, byte[] stdin = null)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = cli,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var arg in args)
            startInfo.ArgumentList.Add(arg);

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start Rust CLI.");
        var stdoutTask = ReadAllBytesAsync(process.StandardOutput.BaseStream);
        var stderrTask = process.StandardError.ReadToEndAsync();
        if (stdin is { Length: > 0 })
            await process.StandardInput.BaseStream.WriteAsync(stdin.AsMemory());
        process.StandardInput.Close();
        await process.WaitForExitAsync();

        return new RustResult(process.ExitCode, await stdoutTask, await stderrTask);
    }

    private static async Task<byte[]> ReadAllBytesAsync(Stream stream)
    {
        using var output = new MemoryStream();
        await stream.CopyToAsync(output);
        return output.ToArray();
    }

    private sealed record DiffCase(
        string Path,
        string OldContent,
        string NewContent,
        int[] ExcludeAdditions,
        int[] ExcludeDeletions);

    private sealed record RustResult(int ExitCode, byte[] Stdout, string Stderr);
}
