using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SourceGit.Commands
{
    /// <summary>
    ///     Rust sidecar bridge. It is enabled by default when the CLI can be found; set
    ///     SOURCEGIT_RUST_SIDECAR to 0/false/off/no to use the C# implementation instead.
    /// </summary>
    public static class RustSidecar
    {
        public static bool IsEnabled
        {
            get
            {
                var value = Environment.GetEnvironmentVariable("SOURCEGIT_RUST_SIDECAR");
                if (string.Equals(value, "0", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(value, "false", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(value, "off", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(value, "no", StringComparison.OrdinalIgnoreCase))
                    return false;

                return !string.IsNullOrEmpty(FindExecutable());
            }
        }

        public static async Task<List<Models.Change>> TryParseStatusAsync(byte[] input, CancellationToken cancellationToken = default)
        {
            if (!IsEnabled)
                return null;

            var result = await RunAsync("parse-status", Array.Empty<string>(), input, cancellationToken).ConfigureAwait(false);
            if (result == null || result.ExitCode != 0)
                return null;

            try
            {
                using var document = JsonDocument.Parse(result.StdOut);
                if (!document.RootElement.TryGetProperty("changes", out var changes) || changes.ValueKind != JsonValueKind.Array)
                    return null;

                var output = new List<Models.Change>();
                foreach (var item in changes.EnumerateArray())
                {
                    if (!TryReadState(item, "index", out var index) ||
                        !TryReadState(item, "work_tree", out var workTree) ||
                        !TryReadConflictReason(item, "conflict_reason", out var conflictReason))
                        return null;

                    var change = new Models.Change()
                    {
                        Index = index,
                        WorkTree = workTree,
                        ConflictReason = conflictReason,
                        Path = item.TryGetProperty("path", out var path) ? path.GetString() ?? string.Empty : string.Empty,
                        OriginalPath = item.TryGetProperty("original_path", out var original) ? original.GetString() ?? string.Empty : string.Empty,
                    };
                    output.Add(change);
                }

                return output;
            }
            catch
            {
                return null;
            }
        }

        public static async Task<Dictionary<string, Models.CommitLineStats>> TryParseNumstatAsync(byte[] input, CancellationToken cancellationToken = default)
        {
            if (!IsEnabled)
                return null;

            var result = await RunAsync("parse-numstat", Array.Empty<string>(), input, cancellationToken).ConfigureAwait(false);
            if (result == null || result.ExitCode != 0)
                return null;

            try
            {
                using var document = JsonDocument.Parse(result.StdOut);
                if (!document.RootElement.TryGetProperty("commits", out var commits) || commits.ValueKind != JsonValueKind.Array)
                    return null;

                var output = new Dictionary<string, Models.CommitLineStats>(StringComparer.Ordinal);
                foreach (var item in commits.EnumerateArray())
                {
                    if (!item.TryGetProperty("sha", out var sha) ||
                        !item.TryGetProperty("added_lines", out var added) ||
                        !item.TryGetProperty("deleted_lines", out var deleted))
                        return null;

                    var key = sha.GetString();
                    if (string.IsNullOrEmpty(key))
                        return null;

                    output[key] = new Models.CommitLineStats()
                    {
                        AddedLines = added.GetInt32(),
                        DeletedLines = deleted.GetInt32(),
                    };
                }

                return output;
            }
            catch
            {
                return null;
            }
        }

        public static async Task<Models.DiffResult> TryParseDiffAsync(byte[] input, CancellationToken cancellationToken = default)
        {
            if (!IsEnabled)
                return null;

            var result = await RunAsync("parse-diff", Array.Empty<string>(), input, cancellationToken).ConfigureAwait(false);
            if (result == null || result.ExitCode != 0)
                return null;

            try
            {
                using var document = JsonDocument.Parse(result.StdOut);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    return null;

                var output = new Models.DiffResult()
                {
                    OldHash = ReadNullableString(root, "old_hash"),
                    NewHash = ReadNullableString(root, "new_hash"),
                    OldMode = ReadNullableInt(root, "old_mode"),
                    NewMode = ReadNullableInt(root, "new_mode"),
                    IsBinary = root.GetProperty("is_binary").GetBoolean(),
                    IsSubmoduleChange = root.GetProperty("is_submodule_change").GetBoolean(),
                };

                if (root.TryGetProperty("lfs_diff", out var lfs) && lfs.ValueKind != JsonValueKind.Null)
                {
                    if (lfs.ValueKind != JsonValueKind.Object)
                        return null;

                    var old = lfs.GetProperty("old");
                    var @new = lfs.GetProperty("new");
                    output.LFSDiff = new Models.LFSDiff()
                    {
                        Old = new Models.LFSObject()
                        {
                            Oid = old.GetProperty("oid").GetString() ?? string.Empty,
                            Size = old.GetProperty("size").GetInt64(),
                        },
                        New = new Models.LFSObject()
                        {
                            Oid = @new.GetProperty("oid").GetString() ?? string.Empty,
                            Size = @new.GetProperty("size").GetInt64(),
                        },
                    };
                }

                if (root.TryGetProperty("text_diff", out var textDiff) && textDiff.ValueKind != JsonValueKind.Null)
                    output.TextDiff = ParseTextDiff(textDiff);

                return output;
            }
            catch
            {
                return null;
            }
        }

        private static Models.TextDiff ParseTextDiff(JsonElement element)
        {
            var diff = new Models.TextDiff()
            {
                MaxLineNumber = element.GetProperty("max_line_number").GetInt32(),
                AddedLines = element.GetProperty("added_lines").GetInt32(),
                DeletedLines = element.GetProperty("deleted_lines").GetInt32(),
                OldMode = ReadNullableInt(element, "old_mode"),
                NewMode = ReadNullableInt(element, "new_mode"),
                OldHash = ReadNullableString(element, "old_hash"),
                NewHash = ReadNullableString(element, "new_hash"),
            };

            var lines = element.GetProperty("lines");
            if (lines.ValueKind != JsonValueKind.Array)
                throw new JsonException("text_diff.lines must be an array");

            foreach (var item in lines.EnumerateArray())
            {
                var kind = item.GetProperty("kind").GetString();
                if (!Enum.TryParse<Models.TextDiffLineType>(kind, out var type))
                    throw new JsonException("unknown diff line kind");

                var rawHex = item.GetProperty("raw_content_hex").GetString() ?? string.Empty;
                var rawContent = type == Models.TextDiffLineType.Indicator ? null : Convert.FromHexString(rawHex);
                var line = new Models.TextDiffLine(
                    type,
                    item.GetProperty("content").GetString() ?? string.Empty,
                    rawContent,
                    item.GetProperty("old_line_number").GetInt32(),
                    item.GetProperty("new_line_number").GetInt32())
                {
                    NoNewLineEndOfFile = item.GetProperty("no_newline_at_eof").GetBoolean(),
                };

                if (item.TryGetProperty("highlights", out var highlights) && highlights.ValueKind == JsonValueKind.Array)
                {
                    foreach (var highlight in highlights.EnumerateArray())
                    {
                        var start = highlight.GetProperty("start").GetInt32();
                        var end = highlight.GetProperty("end").GetInt32();
                        line.Highlights.Add(new Models.TextRange(start, end - start + 1));
                    }
                }

                diff.Lines.Add(line);
            }

            return diff;
        }

        private static string ReadNullableString(JsonElement element, string property)
        {
            if (!element.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null)
                return string.Empty;

            return value.GetString() ?? string.Empty;
        }

        private static int ReadNullableInt(JsonElement element, string property)
        {
            if (!element.TryGetProperty(property, out var value) || value.ValueKind == JsonValueKind.Null)
                return 0;

            return value.GetInt32();
        }

        public static async Task<byte[]> TryBuildPartialAsync(
            byte[] oldContent,
            byte[] diffContent,
            IReadOnlyCollection<int> excludedAdditions,
            IReadOnlyCollection<int> excludedDeletions,
            CancellationToken cancellationToken = default)
        {
            if (!IsEnabled)
                return null;

            var oldFile = Path.GetTempFileName();
            var diffFile = Path.GetTempFileName();
            try
            {
                await File.WriteAllBytesAsync(oldFile, oldContent, cancellationToken).ConfigureAwait(false);
                await File.WriteAllBytesAsync(diffFile, diffContent, cancellationToken).ConfigureAwait(false);

                var args = new List<string>()
                {
                    "--old",
                    oldFile,
                    "--diff",
                    diffFile,
                };
                if (excludedAdditions is { Count: > 0 })
                {
                    args.Add("--exclude-additions");
                    args.Add(string.Join(",", excludedAdditions));
                }
                if (excludedDeletions is { Count: > 0 })
                {
                    args.Add("--exclude-deletions");
                    args.Add(string.Join(",", excludedDeletions));
                }

                var result = await RunAsync("partial", args, null, cancellationToken).ConfigureAwait(false);
                return result is { ExitCode: 0 } ? result.StdOut : null;
            }
            catch
            {
                return null;
            }
            finally
            {
                try
                {
                    if (File.Exists(oldFile))
                        File.Delete(oldFile);
                    if (File.Exists(diffFile))
                        File.Delete(diffFile);
                }
                catch
                {
                    // Best effort cleanup for the temporary input files.
                }
            }
        }

        private static bool TryReadState(JsonElement item, string property, out Models.ChangeState state)
        {
            state = Models.ChangeState.None;
            if (!item.TryGetProperty(property, out var value))
                return false;

            return Enum.TryParse(value.GetString(), out state);
        }

        private static bool TryReadConflictReason(JsonElement item, string property, out Models.ConflictReason reason)
        {
            reason = Models.ConflictReason.None;
            if (!item.TryGetProperty(property, out var value))
                return false;

            return Enum.TryParse(value.GetString(), out reason);
        }

        private static string FindExecutable()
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
                foreach (var fileName in fileNames)
                {
                    var path = Path.Combine(directory.FullName, fileName);
                    if (File.Exists(path))
                        return path;
                }

                foreach (var profile in new[] { "release", "debug" })
                {
                    foreach (var fileName in fileNames)
                    {
                        var path = Path.Combine(directory.FullName, "rust", "target", profile, fileName);
                        if (File.Exists(path))
                            return path;
                    }
                }

                directory = directory.Parent;
            }

            return null;
        }

        private static async Task<SidecarResult> RunAsync(string command, IReadOnlyList<string> args, byte[] input, CancellationToken cancellationToken)
        {
            try
            {
                var executable = FindExecutable();
                if (string.IsNullOrEmpty(executable))
                    return null;

                var startInfo = new ProcessStartInfo()
                {
                    FileName = executable,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                startInfo.ArgumentList.Add(command);
                foreach (var arg in args)
                    startInfo.ArgumentList.Add(arg);

                using var process = Process.Start(startInfo);
                if (process == null)
                    return null;

                using var cancellationRegistration = cancellationToken.Register(() =>
                {
                    try
                    {
                        if (!process.HasExited)
                            process.Kill(true);
                    }
                    catch
                    {
                        // The process may have exited between the check and Kill.
                    }
                });

                var stdoutTask = ReadAllBytesAsync(process.StandardOutput.BaseStream, cancellationToken);
                var stderrTask = process.StandardError.ReadToEndAsync();
                if (input is { Length: > 0 })
                    await process.StandardInput.BaseStream.WriteAsync(input.AsMemory(), cancellationToken).ConfigureAwait(false);
                process.StandardInput.Close();

                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                var stdout = await stdoutTask.ConfigureAwait(false);
                await stderrTask.ConfigureAwait(false);
                return new SidecarResult(process.ExitCode, stdout);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch
            {
                // A sidecar failure must never break the C# fallback path.
                return null;
            }
        }

        private static async Task<byte[]> ReadAllBytesAsync(Stream stream, CancellationToken cancellationToken)
        {
            using var output = new MemoryStream();
            await stream.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            return output.ToArray();
        }

        private sealed class SidecarResult
        {
            public int ExitCode { get; }
            public byte[] StdOut { get; }

            public SidecarResult(int exitCode, byte[] stdOut)
            {
                ExitCode = exitCode;
                StdOut = stdOut;
            }
        }
    }
}
