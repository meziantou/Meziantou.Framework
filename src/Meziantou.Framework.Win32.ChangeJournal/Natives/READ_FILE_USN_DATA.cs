using System.Runtime.InteropServices;

namespace Meziantou.Framework.Win32.Natives;

/// <summary>The versions of the records that a caller of <c>FSCTL_READ_FILE_USN_DATA</c> accepts.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct READ_FILE_USN_DATA
{
    public ushort MinMajorVersion;
    public ushort MaxMajorVersion;
}
