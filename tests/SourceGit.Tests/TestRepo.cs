using System.Diagnostics;
using System.IO;
using System.Text;
using SourceGit.Native;

namespace SourceGit.Tests;

internal sealed class TestRepo : IDisposable
{
    private static readonly object Lock = new();
    private static string _gitExecutable;

    public string Path { get; }

    public string GitDir => System.IO.Path.Combine(Path, ".git");

    public TestRepo()
    {
        EnsureGitExecutable();
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sourcegit-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);

        Git("init", "-q");
        Git("config", "user.name", "SourceGit Tests");
        Git("config", "user.email", "tests@sourcegit.local");
        Git("config", "core.autocrlf", "false");
        Git("config", "core.filemode", "false");
        Git("config", "commit.gpgsign", "false");
        Git("config", "tag.gpgsign", "false");
    }

    public static void EnsureGitExecutable()
    {
        lock (Lock)
        {
            if (_gitExecutable == null)
            {
                var names = OperatingSystem.IsWindows() ? new[] { "git.exe", "git" } : new[] { "git" };
                var pathVar = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
                foreach (var dir in pathVar.Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                {
                    foreach (var name in names)
                    {
                        var candidate = System.IO.Path.Combine(dir.Trim('"'), name);
                        if (File.Exists(candidate))
                        {
                            _gitExecutable = candidate;
                            break;
                        }
                    }

                    if (_gitExecutable != null)
                        break;
                }

                if (_gitExecutable == null)
                    throw new InvalidOperationException("git executable was not found in PATH");
            }

            if (OS.GitExecutable != _gitExecutable)
                OS.GitExecutable = _gitExecutable;
        }
    }

    public string Git(params string[] args)
    {
        using var process = new Process();
        process.StartInfo.FileName = _gitExecutable;
        process.StartInfo.WorkingDirectory = Path;
        process.StartInfo.UseShellExecute = false;
        process.StartInfo.CreateNoWindow = true;
        process.StartInfo.RedirectStandardOutput = true;
        process.StartInfo.RedirectStandardError = true;
        process.StartInfo.StandardOutputEncoding = Encoding.UTF8;
        process.StartInfo.StandardErrorEncoding = Encoding.UTF8;
        foreach (var arg in args)
            process.StartInfo.ArgumentList.Add(arg);

        process.Start();
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();

        if (process.ExitCode != 0)
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed ({process.ExitCode}): {stderr.Trim()}");

        return stdout.TrimEnd('\r', '\n');
    }

    public byte[] GitBytes(params string[] args)
    {
        using var process = new Process();
        process.StartInfo.FileName = _gitExecutable;
        process.StartInfo.WorkingDirectory = Path;
        process.StartInfo.UseShellExecute = false;
        process.StartInfo.CreateNoWindow = true;
        process.StartInfo.RedirectStandardOutput = true;
        process.StartInfo.RedirectStandardError = true;
        foreach (var arg in args)
            process.StartInfo.ArgumentList.Add(arg);

        process.Start();
        using var output = new MemoryStream();
        var stderrTask = process.StandardError.ReadToEndAsync();
        process.StandardOutput.BaseStream.CopyTo(output);
        var stderr = stderrTask.GetAwaiter().GetResult();
        process.WaitForExit();

        if (process.ExitCode != 0)
            throw new InvalidOperationException($"git {string.Join(' ', args)} failed ({process.ExitCode}): {stderr.Trim()}");

        return output.ToArray();
    }

    public void Write(string relativePath, string content)
    {
        var fullPath = System.IO.Path.Combine(Path, relativePath);
        var dir = System.IO.Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(fullPath, content);
    }

    public void Delete(string relativePath)
    {
        File.Delete(System.IO.Path.Combine(Path, relativePath));
    }

    public void CommitAll(string message)
    {
        Git("add", "-A");
        Git("commit", "-q", "-m", message);
    }

    public string[] StatusLines()
    {
        var output = Git("status", "--porcelain");
        if (string.IsNullOrEmpty(output))
            return [];

        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.TrimEnd('\r'))
            .ToArray();
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, true);
        }
        catch
        {
            // Ignore cleanup failures (for example, on Windows when a handle is still open).
        }
    }
}
