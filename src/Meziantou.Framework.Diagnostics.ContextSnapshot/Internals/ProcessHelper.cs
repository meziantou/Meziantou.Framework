using System.Diagnostics;

namespace Meziantou.Framework.Diagnostics.ContextSnapshot.Internals;

internal static class ProcessHelper
{
    /// <summary>
    /// Run external process and return the console output.
    /// In the case of any exception, or when the process does not end within the timeout, null will be returned.
    /// </summary>
    /// <param name="fileName">The full path of the executable. A bare name could be resolved to a file of the current directory.</param>
    /// <param name="arguments">The arguments of the process.</param>
    /// <param name="timeout">The time after which the process is stopped.</param>
    internal static string? RunAndReadOutput(string fileName, string arguments, TimeSpan timeout)
    {
        var processStartInfo = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = "",
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,

            // stderr is intentionally not redirected. Redirecting a stream nobody reads lets the
            // child block once the pipe buffer fills, which would deadlock the WaitForExit below.
            RedirectStandardError = false,
        };

        var startTimestamp = Stopwatch.GetTimestamp();
        using var process = new Process { StartInfo = processStartInfo };
        try
        {
            process.Start();
        }
        catch (Exception)
        {
            return null;
        }

        // The output ends when every process that has it closes it, so the timeout applies to the read too.
        // An asynchronous read needs the thread pool, which can be starved when a snapshot is captured: it would time out.
        var reader = process.StandardOutput;
        string? output = null;
        try
        {
            var thread = new Thread(ReadOutput) { IsBackground = true, Name = "ContextSnapshot process output" };
            thread.UnsafeStart();
            if (thread.Join(GetRemainingTime()) && process.WaitForExit(GetRemainingTime()))
                return output;
        }
        catch (Exception)
        {
        }

        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
        }

        return null;

        void ReadOutput()
        {
            // After the timeout, the read goes on until the output is closed. The reader is disposed here, and not by the caller,
            // because Dispose waits for the end of the read.
            try
            {
                using (reader)
                {
                    output = reader.ReadToEnd();
                }
            }
            catch (Exception)
            {
            }
        }

        TimeSpan GetRemainingTime()
        {
            var remainingTime = timeout - Stopwatch.GetElapsedTime(startTimestamp);
            return remainingTime > TimeSpan.Zero ? remainingTime : TimeSpan.Zero;
        }
    }
}
