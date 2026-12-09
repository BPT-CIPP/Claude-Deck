using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace ClaudeDeck;

/// <summary>What a program printed and how it ended.</summary>
internal sealed record ProcessOutput(bool Started, int? ExitCode, bool TimedOut, string Stdout, string Stderr, string? StartError, bool NotFound)
{
    /// <summary>It started, finished in time and exited with 0.</summary>
    public bool Ok => Started && !TimedOut && ExitCode == 0;
}

/// <summary>
/// Runs a program to its end and keeps what it printed (Node's execFile): Claude Code's own
/// commands, git and winget. No window, no shell, and nothing on standard input, so a program that
/// asks a question gets no answer instead of waiting for one.
/// </summary>
internal static class ProcessRun
{
    public static ProcessOutput Capture(string file, IEnumerable<string> args, int timeoutMs, string? cwd = null, Action<IDictionary<string, string?>>? environment = null)
    {
        var info = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (cwd is not null) info.WorkingDirectory = cwd;
        foreach (var arg in args) info.ArgumentList.Add(arg);
        environment?.Invoke(info.Environment);

        Process process;
        try
        {
            process = Process.Start(info) ?? throw new InvalidOperationException($"{file} did not start.");
        }
        catch (Exception ex)
        {
            // 2 and 3: Windows found no such file or folder (Node's ENOENT).
            var notFound = ex is Win32Exception { NativeErrorCode: 2 or 3 };
            return new ProcessOutput(false, null, false, "", "", ex.Message, notFound);
        }
        using (process)
        {
            try { process.StandardInput.Close(); } catch { /* already gone */ }
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            var readers = new[] { Drain(process.StandardOutput, stdout), Drain(process.StandardError, stderr) };
            var timedOut = !process.WaitForExit(timeoutMs);
            if (timedOut)
            {
                try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
                process.WaitForExit(5000);
            }
            // A program it left running can keep the pipes open: what was printed so far is enough.
            try { Task.WaitAll(readers, 2000); } catch { /* a pipe that broke */ }
            int? code = null;
            try { if (process.HasExited) code = process.ExitCode; } catch { /* unknown */ }
            return new ProcessOutput(true, code, timedOut, Text(stdout), Text(stderr), null, false);
        }
    }

    private static Task Drain(StreamReader reader, StringBuilder into) => Task.Run(() =>
    {
        var buffer = new char[4096];
        try
        {
            int read;
            while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
                lock (into) into.Append(buffer, 0, read);
        }
        catch { /* the pipe closed */ }
    });

    private static string Text(StringBuilder builder)
    {
        lock (builder) return builder.ToString();
    }
}
