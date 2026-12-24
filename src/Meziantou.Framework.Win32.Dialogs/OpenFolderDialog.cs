using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.Shell.Common;

namespace Meziantou.Framework.Win32;

/// <summary>Provides a modern Windows folder selection dialog using the IFileOpenDialog COM interface.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../samples/Meziantou.Framework.Win32.DialogsSamples/OpenFolderDialogExamples.cs" ref:region="OpenFolderDialog_ShowDialog" ref:dedent="true">
/// var dialog = new OpenFolderDialog
/// {
///     Title = "Select a folder",
///     InitialDirectory = @"C:\Users",
///     OkButtonLabel = "Select Folder",
/// };
///
/// if (dialog.ShowDialog() == DialogResult.OK)
/// {
///     Console.WriteLine($"Selected folder: {dialog.SelectedPath}");
/// }
/// </code>
/// </example>
/// <remarks>
/// This dialog provides a modern Windows folder picker experience similar to the one used in
/// File Explorer. It is only supported on Windows platforms.
/// </remarks>
[SupportedOSPlatform("windows6.0.6000")]
public sealed class OpenFolderDialog
{
    /// <summary>S_OK.</summary>
    private const int Ok = 0;

    /// <summary>HRESULT_FROM_WIN32(ERROR_CANCELLED), returned by Show when the user dismisses the dialog.</summary>
    private const int ErrorCancelled = unchecked((int)0x800704C7);

    /// <summary>Shows the folder selection dialog.</summary>
    /// <returns>A <see cref="DialogResult"/> indicating whether the user clicked OK, Cancel, or if the operation was aborted.</returns>
    public DialogResult ShowDialog()
    {
        return ShowDialog(IntPtr.Zero);
    }

    /// <summary>Shows the folder selection dialog with the specified owner window.</summary>
    /// <param name="owner">The handle to the owner window (HWND). Use <see cref="IntPtr.Zero"/> for no owner.</param>
    /// <returns>A <see cref="DialogResult"/> indicating whether the user clicked OK, Cancel, or if the operation was aborted.</returns>
    /// <remarks>This method does not throw when the dialog fails: it returns <see cref="DialogResult.Abort"/>, and <see cref="LastHResult"/> gives the error.</remarks>
    public DialogResult ShowDialog(IntPtr owner) // IWin32Window
    {
        return unsafe(ShowDialog(owner, &FileOpenDialog.CreateInstance<IFileOpenDialog>));
    }

    internal unsafe DialogResult ShowDialog(IntPtr owner, delegate*<out IFileOpenDialog*, HRESULT> createDialog)
    {
        unsafe
        {
            SelectedPath = null;
            LastHResult = Ok;

            try
            {
                using var comScope = ComInitializationScope.Enter();
                createDialog(out var dialog).ThrowOnFailure();
                try
                {
                    Configure(dialog);

                    var hr = dialog->Show(owner != IntPtr.Zero ? new HWND(owner) : PInvoke.GetActiveWindow());
                    LastHResult = hr;
                    if (hr == ErrorCancelled)
                        return DialogResult.Cancel;

                    if (hr != Ok)
                        return DialogResult.Abort;

                    IShellItem* item;
                    dialog->GetResult(&item);
                    try
                    {
                        SelectedPath = GetFileSystemPath(item);
                    }
                    finally
                    {
                        item->Release();
                    }

                    return DialogResult.OK;
                }
                finally
                {
                    dialog->Release();
                }
            }
            catch (Exception exception)
            {
                // The code above only calls COM. The type of the exception depends on the HRESULT of the call that failed:
                // COMException, but also ArgumentException, UnauthorizedAccessException, OutOfMemoryException, ...
                LastHResult = exception.HResult;
                return DialogResult.Abort;
            }
        }
    }

    /// <summary>Gets or sets the title text displayed in the dialog's title bar.</summary>
    public string? Title { get; set; }

    /// <summary>Gets or sets the label text for the OK button.</summary>
    public string? OkButtonLabel { get; set; }

    /// <summary>Gets or sets the initial directory to display when the dialog opens.</summary>
    /// <remarks>
    /// The value is resolved by the Windows shell, so it accepts a file system path as well as a
    /// shell location such as <c>shell:Downloads</c>. A path that uses <c>/</c> as a separator is
    /// normalized before being resolved. When the value cannot be resolved — it does not exist, it
    /// is malformed, or it names a drive that is not currently mounted — it is ignored and the
    /// dialog opens on the folder the shell would have chosen by default.
    /// </remarks>
    public string? InitialDirectory { get; set; }

    /// <summary>Gets the path of the folder selected by the user. This property is populated after <see cref="ShowDialog()"/> returns <see cref="DialogResult.OK"/>.</summary>
    /// <remarks>
    /// Each call to <see cref="ShowDialog()"/> resets this property, so it always reflects the most
    /// recent call and is <see langword="null"/> when that call did not return
    /// <see cref="DialogResult.OK"/>.
    /// </remarks>
    public string? SelectedPath { get; private set; }

    /// <summary>Gets the HRESULT of the last call to <see cref="ShowDialog()"/>.</summary>
    /// <remarks>
    /// <see cref="ShowDialog()"/> reports every failure as <see cref="DialogResult.Abort"/>, which
    /// says nothing about the cause: the dialog cannot be created, configured or shown, or the selected
    /// folder cannot be read. This property carries the underlying HRESULT so the caller can
    /// log it or turn it into an exception with
    /// <see cref="System.Runtime.InteropServices.Marshal.GetExceptionForHR(int)"/>. Each call to
    /// <see cref="ShowDialog()"/> resets it: it is <c>0</c> before the first call, and after a call that
    /// returned <see cref="DialogResult.OK"/>.
    /// </remarks>
    public int LastHResult { get; private set; }

    /// <summary>Gets or sets a value indicating whether to change the current working directory to the selected folder.</summary>
    /// <value>
    /// <see langword="true"/> to change the current directory to the selected folder;
    /// <see langword="false"/> to preserve the current working directory. The default is <see langword="false"/>.
    /// </value>
    public bool ChangeCurrentDirectory { get; set; }

    private unsafe void Configure(IFileOpenDialog* dialog)
    {
        unsafe
        {
            dialog->SetOptions(CreateOptions(ChangeCurrentDirectory));

            if (!string.IsNullOrEmpty(InitialDirectory))
            {
                var shellItem = TryCreateShellItem(InitialDirectory);
                if (shellItem is not null)
                {
                    try
                    {
                        dialog->SetFolder(shellItem);
                    }
                    catch (Exception)
                    {
                        // Same as a value that cannot be resolved: the dialog opens on its default folder
                    }
                    finally
                    {
                        // The dialog holds its own reference on the folder
                        shellItem->Release();
                    }
                }
            }

            if (Title is not null)
            {
                dialog->SetTitle(Title);
            }

            if (OkButtonLabel is not null)
            {
                dialog->SetOkButtonLabel(OkButtonLabel);
            }
        }
    }

    /// <summary>Resolves a path or shell location to a shell item, or <see langword="null"/> when the shell cannot parse it.</summary>
    /// <remarks>The caller owns the returned shell item and must release it.</remarks>
    internal static unsafe IShellItem* TryCreateShellItem(string path)
    {
        if (TryParse(path, out var shellItem))
        {
            return shellItem;
        }

        // The shell parser only accepts the canonical Windows form. "C:/Users" names an existing
        // directory as far as .NET is concerned but the shell rejects it, so retry once normalized.
        if (TryGetFullPath(path, out var fullPath) && !string.Equals(fullPath, path, StringComparison.Ordinal) && TryParse(fullPath, out shellItem))
        {
            return shellItem;
        }

        return null;

        static bool TryParse(string value, out IShellItem* item)
        {
            unsafe
            {
                var hr = PInvoke.SHCreateItemFromParsingName<IShellItem>(value, null, out item);
                if (hr != Ok)
                {
                    item = null;
                }

                return item is not null;
            }
        }

        static bool TryGetFullPath(string value, [NotNullWhen(true)] out string? fullPath)
        {
            try
            {
                fullPath = Path.GetFullPath(value);
                return true;
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
            {
                fullPath = null;
                return false;
            }
        }
    }

    internal static FILEOPENDIALOGOPTIONS CreateOptions(bool changeCurrentDirectory)
    {
        var result = FILEOPENDIALOGOPTIONS.FOS_FORCEFILESYSTEM | FILEOPENDIALOGOPTIONS.FOS_PICKFOLDERS;
        if (!changeCurrentDirectory)
        {
            result |= FILEOPENDIALOGOPTIONS.FOS_NOCHANGEDIR;
        }

        return result;
    }

    /// <summary>Reads the file system path out of a shell item and frees the buffer the shell allocated for it.</summary>
    internal static unsafe string GetFileSystemPath(IShellItem* item)
    {
        unsafe
        {
            PWSTR name = default;
            try
            {
                item->GetDisplayName(SIGDN.SIGDN_FILESYSPATH, &name);
                return name.ToString();
            }
            finally
            {
                Marshal.FreeCoTaskMem((IntPtr)name.Value);
            }
        }
    }
}
