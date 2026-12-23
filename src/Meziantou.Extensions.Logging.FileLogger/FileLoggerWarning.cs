namespace Meziantou.Extensions.Logging;

/// <summary>Reports the errors of the provider, which cannot be written to the log files.</summary>
internal static class FileLoggerWarning
{
    public static void Write(string message)
    {
        try
        {
            Console.Error.WriteLine("Warning: " + message);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // The standard error stream can be a file on the same full disk, or a closed writer. The writer thread must
            // not fail, as an unhandled exception stops the application.
        }
    }
}
