using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Xunit;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;

namespace Meziantou.Framework.Win32.Tests;

public class OpenFolderDialogTests
{
    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void CreateOptions_PreservesCurrentDirectoryByDefault()
    {
        var options = OpenFolderDialog.CreateOptions(changeCurrentDirectory: false);

        Assert.Equal(FILEOPENDIALOGOPTIONS.FOS_FORCEFILESYSTEM | FILEOPENDIALOGOPTIONS.FOS_PICKFOLDERS | FILEOPENDIALOGOPTIONS.FOS_NOCHANGEDIR, options);
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void CreateOptions_AllowsChangingCurrentDirectory()
    {
        var options = OpenFolderDialog.CreateOptions(changeCurrentDirectory: true);

        Assert.Equal(FILEOPENDIALOGOPTIONS.FOS_FORCEFILESYSTEM | FILEOPENDIALOGOPTIONS.FOS_PICKFOLDERS, options);
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void TryCreateShellItem_ResolvesAnExistingDirectory()
    {
        var directory = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

        var item = unsafe(OpenFolderDialog.TryCreateShellItem(directory));

        Assert.NotEqual(0, (nint)item);
        try
        {
            Assert.Equal(directory, unsafe(OpenFolderDialog.GetFileSystemPath(item)), ignoreCase: true);
        }
        finally
        {
            unsafe
            {
                item->Release();
            }
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void TryCreateShellItem_ResolvesADirectoryWrittenWithForwardSlashes()
    {
        // The shell parser rejects "C:/Windows" with E_INVALIDARG even though Directory.Exists
        // returns true for it, so the value has to be normalized before it is resolved.
        var directory = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var forwardSlashes = directory.Replace('\\', '/');

        var item = unsafe(OpenFolderDialog.TryCreateShellItem(forwardSlashes));

        Assert.NotEqual(0, (nint)item);
        try
        {
            Assert.Equal(directory, unsafe(OpenFolderDialog.GetFileSystemPath(item)), ignoreCase: true);
        }
        finally
        {
            unsafe
            {
                item->Release();
            }
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void TryCreateShellItem_ReturnsNullForADriveThatIsNotMounted()
    {
        var mounted = DriveInfo.GetDrives().Select(drive => char.ToUpperInvariant(drive.Name[0])).ToHashSet();
        var letter = "ZYXWVU".FirstOrDefault(candidate => !mounted.Contains(candidate));
        global::Xunit.Assert.SkipWhen(letter is '\0', "Every candidate drive letter is in use on this machine");

        Assert.Equal(0, (nint)unsafe(OpenFolderDialog.TryCreateShellItem($@"{letter}:\some\folder")));
    }

    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData(@"C:\this-directory-does-not-exist")]
    [InlineData(@"C:\this-directory\does-not\exist")]
    [InlineData(@"C:\invalid|character")]
    [InlineData("   ")]
    public void TryCreateShellItem_ReturnsNullForAnUnresolvableValue(string path)
    {
        Assert.Equal(0, (nint)unsafe(OpenFolderDialog.TryCreateShellItem(path)));
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void TryCreateShellItem_ResolvesAShellLocation()
    {
        // "This PC" is not a file system path, so it only resolves because the value goes through
        // the shell namespace parser rather than a path parser.
        var item = unsafe(OpenFolderDialog.TryCreateShellItem("::{20D04FE0-3AEA-1069-A2D8-08002B30309D}"));

        Assert.NotEqual(0, (nint)item);
        unsafe
        {
            item->Release();
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void SelectedPath_IsNullBeforeTheDialogHasBeenShown()
    {
        var dialog = new OpenFolderDialog { InitialDirectory = @"C:\Windows" };

        Assert.Null(dialog.SelectedPath);
        Assert.Equal(0, dialog.LastHResult);
    }

    [Fact]
    public void SelectedPath_IsNotPubliclySettable()
    {
        // ShowDialog resets SelectedPath on every call, so a caller must not be able to seed it
        // and read back a value the user never chose.
        var setter = typeof(OpenFolderDialog).GetProperty(nameof(OpenFolderDialog.SelectedPath))!.SetMethod;

        Assert.NotNull(setter);
        Assert.False(setter.IsPublic);
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void ShowDialog_ReturnsTheSelectedPath()
    {
        FakeDialog.Reset();
        var dialog = CreateDialog();

        Assert.Equal(DialogResult.OK, ShowFakeDialog(dialog));
        Assert.Equal(FakeDialog.SelectedPath, dialog.SelectedPath, ignoreCase: true);
        Assert.Equal(0, dialog.LastHResult);
        Assert.Equal(["SetOptions", "SetFolder", "SetTitle", "SetOkButtonLabel", "Show", "GetResult", "Release"], FakeDialog.Calls);
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void ShowDialog_ReturnsCancelWhenTheUserClosesTheDialog()
    {
        const int ErrorCancelled = unchecked((int)0x800704C7);

        FakeDialog.Reset();
        FakeDialog.Failures["Show"] = ErrorCancelled;
        var dialog = CreateDialog();

        Assert.Equal(DialogResult.Cancel, ShowFakeDialog(dialog));
        Assert.Null(dialog.SelectedPath);
        Assert.Equal(ErrorCancelled, dialog.LastHResult);
        Assert.Equal("Release", FakeDialog.Calls[^1]);
    }

    // The runtime maps each of these values to another type of exception
    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData(unchecked((int)0x80040154))] // REGDB_E_CLASSNOTREG
    [InlineData(unchecked((int)0x80070057))] // E_INVALIDARG
    [InlineData(unchecked((int)0x80070005))] // E_ACCESSDENIED
    [InlineData(unchecked((int)0x8007000E))] // E_OUTOFMEMORY
    [InlineData(unchecked((int)0x80004001))] // E_NOTIMPL
    public void ShowDialog_DoesNotThrowWhenACallFails(int hresult)
    {
        foreach (var call in (string[])["Create", "SetOptions", "SetTitle", "SetOkButtonLabel", "Show", "GetResult"])
        {
            FakeDialog.Reset();
            var dialog = CreateDialog();
            Assert.Equal(DialogResult.OK, ShowFakeDialog(dialog));

            FakeDialog.Reset();
            FakeDialog.Failures[call] = hresult;

            Assert.Equal(DialogResult.Abort, ShowFakeDialog(dialog));
            Assert.Null(dialog.SelectedPath);
            Assert.Equal(hresult, dialog.LastHResult);
            Assert.Equal(call is "Create" ? 0 : 1, FakeDialog.Calls.Count(name => name is "Release"));

            // The error of a call does not remain after the next one
            FakeDialog.Reset();
            Assert.Equal(DialogResult.OK, ShowFakeDialog(dialog));
            Assert.Equal(0, dialog.LastHResult);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void ShowDialog_IgnoresAnInitialDirectoryTheDialogRejects()
    {
        FakeDialog.Reset();
        FakeDialog.Failures["SetFolder"] = unchecked((int)0x80070057);
        var dialog = CreateDialog();

        Assert.Equal(DialogResult.OK, ShowFakeDialog(dialog));
        Assert.Equal(0, dialog.LastHResult);
        Assert.Contains("Show", FakeDialog.Calls);
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void ShowDialog_AbortsWhenTheSelectedItemHasNoPath()
    {
        // "This PC" is not in the file system
        FakeDialog.Reset();
        FakeDialog.SelectedPath = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";
        var dialog = CreateDialog();

        Assert.Equal(DialogResult.Abort, ShowFakeDialog(dialog));
        Assert.Null(dialog.SelectedPath);
        Assert.True(dialog.LastHResult < 0);
        Assert.Equal("Release", FakeDialog.Calls[^1]);
    }

    private static OpenFolderDialog CreateDialog() => new()
    {
        Title = "Title",
        OkButtonLabel = "OK",
        InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
    };

    private static DialogResult ShowFakeDialog(OpenFolderDialog dialog) => unsafe(dialog.ShowDialog(1, &FakeDialog.Create));

    /// <summary>A dialog that shows no window, so the tests can make each of its methods fail.</summary>
    private static class FakeDialog
    {
        private static readonly nint[] Instance = CreateInstance();

        // The tests run in parallel, and each of them shows its dialog on its own thread
        [ThreadStatic]
        private static Dictionary<string, int>? s_failures;

        [ThreadStatic]
        private static List<string>? s_calls;

        [ThreadStatic]
        private static string? s_selectedPath;

        public static Dictionary<string, int> Failures => s_failures ??= new(StringComparer.Ordinal);

        public static List<string> Calls => s_calls ??= [];

        public static string SelectedPath
        {
            get => s_selectedPath ??= Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            set => s_selectedPath = value;
        }

        public static void Reset()
        {
            s_failures = null;
            s_calls = null;
            s_selectedPath = null;
        }

        public static HRESULT Create(out IFileOpenDialog* dialog)
        {
            unsafe
            {
                dialog = null;
                if (Failures.TryGetValue(nameof(Create), out var hresult))
                    return new HRESULT(hresult);

                dialog = (IFileOpenDialog*)Unsafe.AsPointer(ref Instance[0]);
                return new HRESULT(0);
            }
        }

        // The first field of a COM object is the address of its method table. Both are in the same pinned array.
        private static nint[] CreateInstance()
        {
            unsafe
            {
                var instance = GC.AllocateUninitializedArray<nint>(1 + 27, pinned: true);
                Array.Clear(instance);
                instance[0] = (nint)Unsafe.AsPointer(ref instance[1]);
                instance[1 + 2] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&Release;
                instance[1 + 3] = (nint)(delegate* unmanaged[Stdcall]<nint, nint, int>)&Show;
                instance[1 + 9] = (nint)(delegate* unmanaged[Stdcall]<nint, uint, int>)&SetOptions;
                instance[1 + 12] = (nint)(delegate* unmanaged[Stdcall]<nint, nint, int>)&SetFolder;
                instance[1 + 17] = (nint)(delegate* unmanaged[Stdcall]<nint, nint, int>)&SetTitle;
                instance[1 + 18] = (nint)(delegate* unmanaged[Stdcall]<nint, nint, int>)&SetOkButtonLabel;
                instance[1 + 20] = (nint)(delegate* unmanaged[Stdcall]<nint, IShellItem**, int>)&GetResult;
                return instance;
            }
        }

        private static int Call([CallerMemberName] string name = "")
        {
            Calls.Add(name);
            return Failures.GetValueOrDefault(name);
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static uint Release(nint instance)
        {
            _ = Call();
            return 0;
        }

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int Show(nint instance, nint owner) => Call();

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int SetOptions(nint instance, uint options) => Call();

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int SetFolder(nint instance, nint item) => Call();

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int SetTitle(nint instance, nint title) => Call();

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int SetOkButtonLabel(nint instance, nint label) => Call();

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int GetResult(nint instance, IShellItem** item)
        {
            unsafe
            {
                *item = null;
                var hresult = Call();
                if (hresult >= 0)
                {
                    *item = OpenFolderDialog.TryCreateShellItem(SelectedPath);
                }

                return hresult;
            }
        }
    }
}
