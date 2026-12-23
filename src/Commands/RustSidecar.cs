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
    ///     Optional Rust sidecar bridge. It is deliberately opt-in so the existing C# implementation
    ///     remains the default until the Rust path has been validated on a target platform.
    /// </summary>
    public static class RustSidecar
    {
        public static bool IsEnabled
        {
            get
            {
                var value = Environment.GetEnvironmentVariable("SOURCEGIT_RUST_SIDECAR");
                if (!string.Equals(value, "1", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(value, "true", StringComparison.OrdinalIgnoreCase))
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
