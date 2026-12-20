using System.Diagnostics;
using Microsoft.Win32.SafeHandles;

namespace Meziantou.Framework;

public sealed class SystemProcessFactory : IProcessFactory
{
    public static SystemProcessFactory Instance { get; } = new();

    private SystemProcessFactory()
    {
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "SystemProcessHandle owns and disposes the Process instance.")]
    public IProcessHandle Create(ProcessStartInfo startInfo)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        return new SystemProcessHandle(new Process { StartInfo = startInfo });
    }

    internal sealed class SystemProcessHandle(Process process) : IProcessHandle, IProcessHandleWithEncoding
    {
        private Stream? _inputStream;
        private Stream? _outputStream;
        private Stream? _errorStream;

        public Process Process { get; } = process ?? throw new ArgumentNullException(nameof(process));

        public int Id => Process.Id;

        public bool HasExited => Process.HasExited;

        public int ExitCode => Process.ExitCode;

        public Stream InputStream => _inputStream ??= Process.StandardInput.BaseStream;

        public Stream OutputStream => _outputStream ??= Process.StandardOutput.BaseStream;

        public Stream ErrorStream => _errorStream ??= Process.StandardError.BaseStream;

        public SafeProcessHandle? SafeProcessHandle
        {
            get
            {
                try
                {
                    return Process.SafeHandle;
                }
                catch (InvalidOperationException)
                {
                    return null;
                }
            }
        }

        public Encoding OutputEncoding => Process.StandardOutput.CurrentEncoding;

        public Encoding ErrorEncoding => Process.StandardError.CurrentEncoding;

        public bool Start()
        {
            // Windows runs a batch file through cmd.exe, which would interpret the metacharacters of the arguments
            WindowsBatchFile.ApplyTo(Process.StartInfo);
            return Process.Start();
        }

        public Task WaitForExitAsync(CancellationToken cancellationToken) => Process.WaitForExitAsync(cancellationToken);

        public void Kill(bool entireProcessTree = true)
        {
            try
            {
                Process.Kill(entireProcessTree);
            }
            catch (AggregateException) when (entireProcessTree)
            {
                try
                {
                    Process.Kill();
                }
                catch (InvalidOperationException)
                {
                }
            }
            catch (InvalidOperationException) when (entireProcessTree)
            {
                try
                {
                    Process.Kill();
                }
                catch (InvalidOperationException)
                {
                }
            }
            catch (InvalidOperationException)
            {
            }
        }

        public void Dispose()
        {
            // Process.Dispose does not close a standard input that was used, nor a standard output or error that was read
            // synchronously. A background child of the process can keep them open after the process has exited: close
            // them, so the pending reads end and the handles are released.
            DisposeStream(_inputStream);
            DisposeStream(_outputStream);
            DisposeStream(_errorStream);
            Process.Dispose();
        }

        private static void DisposeStream(Stream? stream)
        {
            try
            {
                stream?.Dispose();
            }
            catch (IOException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }
}
