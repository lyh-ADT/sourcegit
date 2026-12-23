using System.Diagnostics;
using System.Text;
using System.Text.Json;
using SourceGit.Commands;
using SourceGit.Models;

namespace SourceGit.Tests;

[CollectionDefinition("RustSidecar", DisableParallelization = true)]
public sealed class RustSidecarCollection
{
}

[Collection("RustSidecar")]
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
        var expectedStatus = await WithSidecarDisabledAsync(() => new QueryLocalChanges(repo.Path, true, true).GetResultAsync());
        var expectedNumstat = await WithSidecarDisabledAsync(() => QueryCommitLineStats.RunAsync(repo.Path, shas));

        var change = new Change { Path = "a.txt", WorkTree = ChangeState.Modified };
        var diffResult = await WithSidecarDisabledAsync(() => new Diff(repo.Path, DiffOption.Combined(change), 0, false, false).ReadAsync());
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
        Environment.SetEnvironmentVariable("SOURCEGIT_RUST_SIDECAR", null);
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

            var sidecarDiff = await new Diff(repo.Path, DiffOption.Combined(change), 0, false, false).ReadAsync();
            AssertDiffResultsEqual(diffResult, sidecarDiff);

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
        var expected = await WithSidecarDisabledAsync(() => new QueryLocalChanges(repo.Path, true, true).GetResultAsync());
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

        var expected = await WithSidecarDisabledAsync(() => QueryCommitLineStats.RunAsync(repo.Path, shas));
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
            new DiffCase(
                "nonl-del.txt",
                "one\ntwo",
                "one\nTWO\n",
                Array.Empty<int>(),
                Array.Empty<int>()),
            new DiffCase(
                "inline.txt",
                "abc def ghi\n",
                "abc deg ghi\n",
                Array.Empty<int>(),
                Array.Empty<int>()),
            new DiffCase(
                "cjk.txt",
                "你好，世界\n",
                "你好，朋友\n",
                Array.Empty<int>(),
                Array.Empty<int>()),
            new DiffCase(
                "lfs.bin",
                "version https://git-lfs.github.com/spec/v1\noid sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\nsize 12\n",
                "version https://git-lfs.github.com/spec/v1\noid sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\nsize 34\n",
                Array.Empty<int>(),
                Array.Empty<int>(),
                true),
            new DiffCase(
                "lfs-new.bin",
                "",
                "version https://git-lfs.github.com/spec/v1\noid sha256:cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc\nsize 56\n",
                Array.Empty<int>(),
                Array.Empty<int>(),
                true),
            new DiffCase(
                "lfs-del.bin",
                "version https://git-lfs.github.com/spec/v1\noid sha256:dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd\nsize 78\n",
                "",
                Array.Empty<int>(),
                Array.Empty<int>(),
                true),
            new DiffCase(
                "sub.txt",
                "Subproject commit 1111111111111111111111111111111111111111\n",
                "Subproject commit 2222222222222222222222222222222222222222\n",
                Array.Empty<int>(),
                Array.Empty<int>(),
                true),
            new DiffCase(
                "inline-many.txt",
                string.Join("  ", Enumerable.Range(0, 20).Select(i => "old" + i)) + "\n",
                string.Join("  ", Enumerable.Range(0, 20).Select(i => "new" + i)) + "\n",
                Array.Empty<int>(),
                Array.Empty<int>(),
                true),
            new DiffCase(
                "inline-long.txt",
                new string('a', 1100) + "\n",
                new string('a', 1099) + "b\n",
                Array.Empty<int>(),
                Array.Empty<int>(),
                true),
            new DiffCase(
                "unicode.txt",
                "Привет мир 😀 café\n",
                "Привет мир 😃 cafe\n",
                Array.Empty<int>(),
                Array.Empty<int>(),
                true),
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
            var diffResult = await WithSidecarDisabledAsync(() => new Diff(repo.Path, DiffOption.Combined(change), 0, false, false).ReadAsync());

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
            AssertDiffMatches(diffResult, Encoding.UTF8.GetString(parseResult.Stdout));

            if (item.SkipPartial)
                continue;

            Assert.NotNull(diffResult.TextDiff);
            var parsed = diffResult.TextDiff;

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

    [Fact]
    public async Task InlineHighlighting_MatchesCSharp()
    {
        var pairs = new[]
        {
            ("abc", "abd"),
            ("abc def", "abc deg"),
            ("one two three four", "one TWO three FOUR"),
            ("Привет мир 😀 café", "Привет мир 😃 cafe"),
            ("你好，世界", "你好，朋友"),
            ("a,b;c!", "a.b:c?"),
            ("e\u0301", "e"),
            ("abc", "abcdef"),
            (
                string.Join("  ", Enumerable.Range(0, 20).Select(i => "old" + i)),
                string.Join("  ", Enumerable.Range(0, 20).Select(i => "new" + i))),
            (new string('a', 1100), new string('a', 1099) + "b"),
        };

        var cli = FindRustCli();
        if (cli == null)
            return;

        foreach (var pair in pairs)
        {
            var raw = Encoding.UTF8.GetBytes($"@@ -1 +1 @@\n-{pair.Item1}\n+{pair.Item2}\n");
            var result = await RunCliAsync(cli, new[] { "parse-diff" }, raw);
            Assert.True(result.ExitCode == 0, result.Stderr);
            using var document = JsonDocument.Parse(result.Stdout);
            var textDiff = document.RootElement.GetProperty("text_diff");
            Assert.Equal(JsonValueKind.Object, textDiff.ValueKind);
            var lines = textDiff.GetProperty("lines");
            Assert.Equal(3, lines.GetArrayLength());
            Assert.Equal("Deleted", lines[1].GetProperty("kind").GetString());
            Assert.Equal("Added", lines[2].GetProperty("kind").GetString());
            AssertHighlightsMatch(ExpectedHighlights(pair.Item1, pair.Item2, true), lines[1]);
            AssertHighlightsMatch(ExpectedHighlights(pair.Item1, pair.Item2, false), lines[2]);
        }
    }

    [Fact]
    public async Task DiffResultModesAndBinary_MatchCSharp()
    {
        using var repo = new TestRepo();
        repo.Write("old.txt", "old\n");
        repo.Write("mode.sh", "echo hi\n");
        repo.Write("binary.bin", "a\0b");
        repo.CommitAll("init");

        repo.Delete("old.txt");
        repo.Write("new.txt", "new line\nsecond line\n");
        repo.Git("add", "new.txt");
        repo.Write("binary.bin", "a\0c");
        repo.Git("update-index", "--chmod=+x", "mode.sh");

        var changes = new[]
        {
            new Change { Path = "old.txt", WorkTree = ChangeState.Deleted },
            new Change { Path = "new.txt", Index = ChangeState.Added },
            new Change { Path = "mode.sh", WorkTree = ChangeState.Modified },
            new Change { Path = "binary.bin", WorkTree = ChangeState.Modified },
        };

        var cli = FindRustCli();
        if (cli == null)
            return;

        foreach (var change in changes)
        {
            var expected = await WithSidecarDisabledAsync(() => new Diff(repo.Path, DiffOption.Combined(change), 0, false, false).ReadAsync());
            Assert.False(expected.IsTooLarge);
            var raw = repo.GitBytes(
                "diff",
                "--no-color",
                "--no-ext-diff",
                "--full-index",
                "--patch",
                "--unified=0",
                "HEAD",
                "--",
                change.Path);

            var result = await RunCliAsync(cli, new[] { "parse-diff" }, raw);
            Assert.True(result.ExitCode == 0, result.Stderr);
            AssertDiffMatches(expected, Encoding.UTF8.GetString(result.Stdout));
        }
    }

    [Fact]
    public async Task DiffSidecar_MatchesCSharpFallback()
    {
        const string lfsOld = "version https://git-lfs.github.com/spec/v1\noid sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\nsize 12\n";
        const string lfsNew = "version https://git-lfs.github.com/spec/v1\noid sha256:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\nsize 34\n";

        using var repo = new TestRepo();
        repo.Write("inline.txt", "abc def ghi\n");
        repo.Write("lfs.bin", lfsOld);
        repo.Write("sub.txt", "Subproject commit 1111111111111111111111111111111111111111\n");
        repo.Write("binary.bin", "a\0b");
        repo.Write("old.txt", "old\n");
        repo.Write("mode.sh", "echo hi\n");
        repo.CommitAll("init");

        repo.Write("inline.txt", "abc deg ghi\n");
        repo.Write("lfs.bin", lfsNew);
        repo.Write("sub.txt", "Subproject commit 2222222222222222222222222222222222222222\n");
        repo.Write("binary.bin", "a\0c");
        repo.Delete("old.txt");
        repo.Write("new.txt", "new line\n");
        repo.Git("add", "new.txt");
        repo.Git("update-index", "--chmod=+x", "mode.sh");

        var changes = new[]
        {
            new Change { Path = "inline.txt", WorkTree = ChangeState.Modified },
            new Change { Path = "lfs.bin", WorkTree = ChangeState.Modified },
            new Change { Path = "sub.txt", WorkTree = ChangeState.Modified },
            new Change { Path = "binary.bin", WorkTree = ChangeState.Modified },
            new Change { Path = "old.txt", WorkTree = ChangeState.Deleted },
            new Change { Path = "new.txt", Index = ChangeState.Added },
            new Change { Path = "mode.sh", WorkTree = ChangeState.Modified },
        };

        var cli = FindRustCli();
        if (cli == null)
            return;

        var expected = new List<DiffResult>();
        foreach (var change in changes)
            expected.Add(await WithSidecarDisabledAsync(() => new Diff(repo.Path, DiffOption.Combined(change), 0, false, false).ReadAsync()));

        var oldCli = Environment.GetEnvironmentVariable("SOURCEGIT_RUST_CLI");
        var oldSidecar = Environment.GetEnvironmentVariable("SOURCEGIT_RUST_SIDECAR");
        Environment.SetEnvironmentVariable("SOURCEGIT_RUST_CLI", cli);
        Environment.SetEnvironmentVariable("SOURCEGIT_RUST_SIDECAR", null);
        try
        {
            Assert.True(RustSidecar.IsEnabled);
            for (var i = 0; i < changes.Length; i++)
            {
                var actual = await new Diff(repo.Path, DiffOption.Combined(changes[i]), 0, false, false).ReadAsync();
                AssertDiffResultsEqual(expected[i], actual);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("SOURCEGIT_RUST_CLI", oldCli);
            Environment.SetEnvironmentVariable("SOURCEGIT_RUST_SIDECAR", oldSidecar);
        }
    }

    [Fact]
    public void SidecarEnabledByDefault_UnlessDisabled()
    {
        var cli = FindRustCli();
        if (cli == null)
            return;

        var oldCli = Environment.GetEnvironmentVariable("SOURCEGIT_RUST_CLI");
        var oldSidecar = Environment.GetEnvironmentVariable("SOURCEGIT_RUST_SIDECAR");
        try
        {
            Environment.SetEnvironmentVariable("SOURCEGIT_RUST_CLI", cli);
            Environment.SetEnvironmentVariable("SOURCEGIT_RUST_SIDECAR", null);
            Assert.True(RustSidecar.IsEnabled);

            foreach (var value in new[] { "0", "false", "FALSE", "off", "no" })
            {
                Environment.SetEnvironmentVariable("SOURCEGIT_RUST_SIDECAR", value);
                Assert.False(RustSidecar.IsEnabled);
            }

            Environment.SetEnvironmentVariable("SOURCEGIT_RUST_SIDECAR", "1");
            Assert.True(RustSidecar.IsEnabled);
        }
        finally
        {
            Environment.SetEnvironmentVariable("SOURCEGIT_RUST_CLI", oldCli);
            Environment.SetEnvironmentVariable("SOURCEGIT_RUST_SIDECAR", oldSidecar);
        }
    }

    private static List<(int Start, int End)> ExpectedHighlights(string oldValue, string newValue, bool deleted)
    {
        var result = new List<(int Start, int End)>();
        if (oldValue.Length > 1024 || newValue.Length > 1024)
            return result;

        var chunks = TextInlineChange.Compare(oldValue, newValue);
        if (chunks.Count > 16)
            return result;

        foreach (var chunk in chunks)
        {
            var start = deleted ? chunk.DeletedStart : chunk.AddedStart;
            var count = deleted ? chunk.DeletedCount : chunk.AddedCount;
            if (count > 0)
                result.Add((start, start + count - 1));
        }

        return result;
    }

    private static void AssertHighlightsMatch(List<(int Start, int End)> expected, JsonElement line)
    {
        var actual = line.GetProperty("highlights");
        Assert.Equal(expected.Count, actual.GetArrayLength());
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Equal(expected[i].Start, actual[i].GetProperty("start").GetInt32());
            Assert.Equal(expected[i].End, actual[i].GetProperty("end").GetInt32());
        }
    }

    private static void AssertDiffResultsEqual(DiffResult expected, DiffResult actual)
    {
        Assert.Equal(expected.IsBinary, actual.IsBinary);
        Assert.Equal(expected.IsSubmoduleChange, actual.IsSubmoduleChange);
        Assert.Equal(expected.IsTooLarge, actual.IsTooLarge);
        Assert.Equal(expected.OldHash, actual.OldHash);
        Assert.Equal(expected.NewHash, actual.NewHash);
        Assert.Equal(expected.OldMode, actual.OldMode);
        Assert.Equal(expected.NewMode, actual.NewMode);

        if (expected.LFSDiff == null)
        {
            Assert.Null(actual.LFSDiff);
        }
        else
        {
            Assert.NotNull(actual.LFSDiff);
            Assert.Equal(expected.LFSDiff.Old.Oid, actual.LFSDiff.Old.Oid);
            Assert.Equal(expected.LFSDiff.Old.Size, actual.LFSDiff.Old.Size);
            Assert.Equal(expected.LFSDiff.New.Oid, actual.LFSDiff.New.Oid);
            Assert.Equal(expected.LFSDiff.New.Size, actual.LFSDiff.New.Size);
        }

        if (expected.TextDiff == null)
        {
            Assert.Null(actual.TextDiff);
            return;
        }

        Assert.NotNull(actual.TextDiff);
        var expectedText = expected.TextDiff;
        var actualText = actual.TextDiff;
        Assert.Equal(expectedText.MaxLineNumber, actualText.MaxLineNumber);
        Assert.Equal(expectedText.AddedLines, actualText.AddedLines);
        Assert.Equal(expectedText.DeletedLines, actualText.DeletedLines);
        Assert.Equal(expectedText.OldMode, actualText.OldMode);
        Assert.Equal(expectedText.NewMode, actualText.NewMode);
        Assert.Equal(expectedText.OldHash, actualText.OldHash);
        Assert.Equal(expectedText.NewHash, actualText.NewHash);
        Assert.Equal(expectedText.Lines.Count, actualText.Lines.Count);

        for (var i = 0; i < expectedText.Lines.Count; i++)
        {
            var expectedLine = expectedText.Lines[i];
            var actualLine = actualText.Lines[i];
            Assert.Equal(expectedLine.Type, actualLine.Type);
            Assert.Equal(expectedLine.Content, actualLine.Content);
            Assert.Equal(expectedLine.OldLineNumber, actualLine.OldLineNumber);
            Assert.Equal(expectedLine.NewLineNumber, actualLine.NewLineNumber);
            Assert.Equal(expectedLine.NoNewLineEndOfFile, actualLine.NoNewLineEndOfFile);
            Assert.Equal(
                Convert.ToHexString(expectedLine.RawContent ?? Array.Empty<byte>()),
                Convert.ToHexString(actualLine.RawContent ?? Array.Empty<byte>()));
            Assert.Equal(expectedLine.Highlights.Count, actualLine.Highlights.Count);
            for (var j = 0; j < expectedLine.Highlights.Count; j++)
            {
                Assert.Equal(expectedLine.Highlights[j].Start, actualLine.Highlights[j].Start);
                Assert.Equal(expectedLine.Highlights[j].End, actualLine.Highlights[j].End);
            }
        }
    }

    private static void AssertDiffMatches(DiffResult expected, string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        AssertNullableString(expected.OldHash, root.GetProperty("old_hash"));
        AssertNullableString(expected.NewHash, root.GetProperty("new_hash"));
        AssertNullableInt(expected.OldMode, root.GetProperty("old_mode"));
        AssertNullableInt(expected.NewMode, root.GetProperty("new_mode"));
        Assert.Equal(expected.IsBinary, root.GetProperty("is_binary").GetBoolean());
        Assert.Equal(expected.IsSubmoduleChange, root.GetProperty("is_submodule_change").GetBoolean());

        var expectedLfs = expected.LFSDiff;
        var actualLfs = root.GetProperty("lfs_diff");
        if (expectedLfs == null)
        {
            Assert.Equal(JsonValueKind.Null, actualLfs.ValueKind);
        }
        else
        {
            Assert.Equal(JsonValueKind.Object, actualLfs.ValueKind);
            Assert.Equal(expectedLfs.Old.Oid, actualLfs.GetProperty("old").GetProperty("oid").GetString());
            Assert.Equal(expectedLfs.Old.Size, actualLfs.GetProperty("old").GetProperty("size").GetInt64());
            Assert.Equal(expectedLfs.New.Oid, actualLfs.GetProperty("new").GetProperty("oid").GetString());
            Assert.Equal(expectedLfs.New.Size, actualLfs.GetProperty("new").GetProperty("size").GetInt64());
        }

        var expectedText = expected.TextDiff;
        var actualText = root.GetProperty("text_diff");
        if (expectedText == null)
        {
            Assert.Equal(JsonValueKind.Null, actualText.ValueKind);
            return;
        }

        Assert.Equal(JsonValueKind.Object, actualText.ValueKind);
        AssertTextDiffMatches(expectedText, actualText);
    }

    private static void AssertTextDiffMatches(TextDiff expected, JsonElement actual)
    {
        Assert.Equal(expected.MaxLineNumber, actual.GetProperty("max_line_number").GetInt32());
        Assert.Equal(expected.AddedLines, actual.GetProperty("added_lines").GetInt32());
        Assert.Equal(expected.DeletedLines, actual.GetProperty("deleted_lines").GetInt32());
        AssertNullableInt(expected.OldMode, actual.GetProperty("old_mode"));
        AssertNullableInt(expected.NewMode, actual.GetProperty("new_mode"));
        AssertNullableString(expected.OldHash, actual.GetProperty("old_hash"));
        AssertNullableString(expected.NewHash, actual.GetProperty("new_hash"));
        Assert.Equal(expected.Lines.Count, actual.GetProperty("lines").GetArrayLength());

        var lines = actual.GetProperty("lines");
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

            var actualHighlights = actualLine.GetProperty("highlights");
            Assert.Equal(expectedLine.Highlights.Count, actualHighlights.GetArrayLength());
            for (var j = 0; j < expectedLine.Highlights.Count; j++)
            {
                Assert.Equal(expectedLine.Highlights[j].Start, actualHighlights[j].GetProperty("start").GetInt32());
                Assert.Equal(expectedLine.Highlights[j].End, actualHighlights[j].GetProperty("end").GetInt32());
            }
        }
    }

    private static void AssertNullableString(string expected, JsonElement actual)
    {
        var actualValue = actual.ValueKind == JsonValueKind.Null ? string.Empty : actual.GetString();
        Assert.Equal(expected ?? string.Empty, actualValue);
    }

    private static void AssertNullableInt(int expected, JsonElement actual)
    {
        var actualValue = actual.ValueKind == JsonValueKind.Null ? 0 : actual.GetInt32();
        Assert.Equal(expected, actualValue);
    }

    private static async Task<T> WithSidecarDisabledAsync<T>(Func<Task<T>> action)
    {
        var previous = Environment.GetEnvironmentVariable("SOURCEGIT_RUST_SIDECAR");
        Environment.SetEnvironmentVariable("SOURCEGIT_RUST_SIDECAR", "0");
        try
        {
            return await action();
        }
        finally
        {
            Environment.SetEnvironmentVariable("SOURCEGIT_RUST_SIDECAR", previous);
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
        int[] ExcludeDeletions,
        bool SkipPartial = false);

    private sealed record RustResult(int ExitCode, byte[] Stdout, string Stderr);
}
