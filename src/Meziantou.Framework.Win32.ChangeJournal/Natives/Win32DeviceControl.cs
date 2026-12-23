using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace Meziantou.Framework.Win32.Natives;

internal static class Win32DeviceControl
{
    /// <summary>
    ///     Size to grow to when the caller asked for no output buffer at all but the control code turns out to want one, so that
    ///     doubling has something to work from.
    /// </summary>
    private const int MinimumOutputBufferLength = 1024;

    /// <summary>
    ///     Upper bound on the output buffer, so a driver that keeps reporting ERROR_MORE_DATA cannot grow it without limit.
    /// </summary>
    private const int MaximumOutputBufferLength = 1024 * 1024;

    /// <summary>Sends a control code that returns no data.</summary>
    [SupportedOSPlatform("windows5.1.2600")]
    internal static void ControlWithInput<TStructure>(SafeFileHandle handle, Win32ControlCode code, ref TStructure structure) where TStructure : unmanaged
    {
        byte[] buffer = [];
        ControlWithInput(handle, code, ref structure, ref buffer);
    }

    /// <summary>Sends a control code and returns the part of <paramref name="buffer"/> that holds the data it returned.</summary>
    /// <param name="handle">The handle of the volume.</param>
    /// <param name="code">The control code.</param>
    /// <param name="structure">The input of the control code.</param>
    /// <param name="buffer">The buffer that receives the data. It is replaced by a larger one when it is too small.</param>
    [SupportedOSPlatform("windows5.1.2600")]
    internal static Span<byte> ControlWithInput<TStructure>(SafeFileHandle handle, Win32ControlCode code, ref TStructure structure, ref byte[] buffer) where TStructure : unmanaged
    {
        unsafe
        {
            var structureLength = (uint)sizeof(TStructure);

            fixed (void* structurePointer = &structure)
            {
                using var handleScope = new SafeHandleValue(handle);
                while (true)
                {
                    uint returnedSize;
                    bool controlResult;
                    fixed (void* bufferPointer = buffer)
                    {
                        controlResult = PInvoke.DeviceIoControl((HANDLE)handleScope.Value, (uint)code, structurePointer, structureLength, bufferPointer, (uint)buffer.Length, &returnedSize, lpOverlapped: null);
                    }

                    if (controlResult)
                        return buffer.AsSpan(0, (int)returnedSize);

                    var errorCode = Marshal.GetLastWin32Error();
                    if (errorCode is not (int)WIN32_ERROR.ERROR_MORE_DATA || buffer.Length >= MaximumOutputBufferLength)
                        throw new Win32Exception(errorCode);

                    // ERROR_MORE_DATA reports the number of bytes written, not the number required, so it is never larger than the
                    // buffer that just proved too small. Grow geometrically instead of trusting returnedSize to be large enough.
                    buffer = new byte[Math.Min(Math.Max(buffer.Length * 2, MinimumOutputBufferLength), MaximumOutputBufferLength)];
                }
            }
        }
    }

    [SupportedOSPlatform("windows5.1.2600")]
    internal static void ControlWithOutput<TStructure>(SafeFileHandle handle, Win32ControlCode code, ref TStructure structure) where TStructure : unmanaged
    {
        unsafe
        {
            var structureLength = (uint)sizeof(TStructure);
            fixed (void* pStructure = &structure)
            {
                uint returnedSize = 0;
                using var handleScope = new SafeHandleValue(handle);
                var controlResult = PInvoke.DeviceIoControl((HANDLE)handleScope.Value, (uint)code, lpInBuffer: null, 0u, pStructure, structureLength, &returnedSize, lpOverlapped: null);
                if (!controlResult)
                    throw new Win32Exception(Marshal.GetLastWin32Error());

                // A driver that does not know the whole structure fills in only the prefix it does know and reports how much it
                // wrote. Ignoring that would hand back a structure whose newer fields are zero, which is indistinguishable from a
                // driver that really did report zero for them.
                if (returnedSize < structureLength)
                    throw new InvalidDataException($"The device returned {returnedSize.ToString(CultureInfo.InvariantCulture)} bytes for a {structureLength.ToString(CultureInfo.InvariantCulture)}-byte structure");
            }
        }
    }
}
