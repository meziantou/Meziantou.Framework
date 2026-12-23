using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Ntp;

/// <summary>
/// Sends a datagram from a given local address, on a socket bound to a wildcard address. .NET reports the address a datagram
/// was sent to (<see cref="IPPacketInformation"/>), but has no API to choose the source address of a datagram, so this calls
/// the function of the operating system that takes it as ancillary data: <c>sendmsg</c>, or <c>WSASendMsg</c> on Windows.
/// </summary>
internal static class DatagramSender
{
    private const int ProtocolIPv4 = 0;
    private const int ProtocolIPv6 = 41;

    /// <summary>The size of the ancillary data, which is the largest for an IPv6 address on a 64-bit system: a 16-byte header, a 16-byte address and an interface index, padded to 8 bytes.</summary>
    private const int MaxControlSize = 40;

    /// <summary><c>EINTR</c>: a signal interrupted the call</summary>
    private const int InterruptedError = 4;

    /// <summary>How long to wait for some space in the send buffer of the socket.</summary>
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(1);

    /// <summary>The minimum time between two reads of the addresses of the machine.</summary>
    private static readonly TimeSpan LocalAddressesLifetime = TimeSpan.FromSeconds(1);

    private static LocalAddresses? s_localAddresses;

    /// <summary>Gets a value indicating whether the source address can be chosen on this operating system.</summary>
    public static bool IsSupported { get; } = OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() || OperatingSystem.IsWindows();

    /// <summary>Sends a datagram from <paramref name="source"/>.</summary>
    /// <param name="socket">The socket, bound to a wildcard address of the same family.</param>
    /// <param name="datagram">The content of the datagram.</param>
    /// <param name="destination">The address to send to.</param>
    /// <param name="source">The local address to send from, or <see langword="null"/> when the operating system did not report it.</param>
    /// <param name="interfaceIndex">The index of the interface of <paramref name="source"/>, used only for a link-local address.</param>
    /// <returns>
    /// <see langword="false"/> when the datagram was not sent, for instance because the address is a broadcast or multicast
    /// address, which cannot be a source address, or because it was removed from the machine.
    /// </returns>
    public static bool TrySend(Socket socket, ReadOnlySpan<byte> datagram, SocketAddress destination, IPAddress? source, int interfaceIndex)
    {
        if (!IsSupported || source is null || source.AddressFamily != socket.AddressFamily)
            return false;

        // A client ignores a reply that comes from a multicast or broadcast address. The operating systems refuse to send it,
        // but macOS checks the source address only for the first datagrams of a socket, then accepts any address.
        if (source.IsIPv6Multicast || (OperatingSystem.IsMacOS() && source.AddressFamily is AddressFamily.InterNetwork && !IsLocalUnicastAddress(source)))
            return false;

        Span<byte> control = stackalloc byte[MaxControlSize];
        control = control[..WriteControl(control, source, interfaceIndex)];

        unsafe
        {
            fixed (byte* datagramPointer = datagram)
            fixed (byte* destinationPointer = destination.Buffer.Span)
            fixed (byte* controlPointer = control)
            {
                if (OperatingSystem.IsWindows())
                {
                    var buffer = new WindowsBuffer { Length = (uint)datagram.Length, Pointer = datagramPointer };
                    var message = new WindowsMessage
                    {
                        Name = destinationPointer,
                        NameLength = destination.Size,
                        Buffers = &buffer,
                        BufferCount = 1,
                        Control = new WindowsBuffer { Length = (uint)control.Length, Pointer = controlPointer },
                    };

                    return NativeMethods.WSASendMsg(socket.SafeHandle, &message, 0, out _, 0, 0) is 0;
                }

                var vector = new UnixBuffer { Pointer = datagramPointer, Length = (nuint)datagram.Length };
                if (OperatingSystem.IsMacOS())
                {
                    var message = new MacOSMessage
                    {
                        Name = destinationPointer,
                        NameLength = (uint)destination.Size,
                        Buffers = &vector,
                        BufferCount = 1,
                        Control = controlPointer,
                        ControlLength = (uint)control.Length,
                    };

                    return SendMessage(socket, &message);
                }
                else
                {
                    var message = new LinuxMessage
                    {
                        Name = destinationPointer,
                        NameLength = (uint)destination.Size,
                        Buffers = &vector,
                        BufferCount = 1,
                        Control = controlPointer,
                        ControlLength = (nuint)control.Length,
                    };

                    return SendMessage(socket, &message);
                }
            }
        }
    }

    /// <summary>
    /// Calls <c>sendmsg</c>. The asynchronous receives make the socket non-blocking, so the call fails instead of waiting when
    /// the send buffer is full. This says nothing about the source address: wait, as <see cref="Socket.SendTo(ReadOnlySpan{byte}, SocketFlags, SocketAddress)"/> does.
    /// </summary>
    private static unsafe bool SendMessage(Socket socket, void* message)
    {
        // EAGAIN, which is also EWOULDBLOCK on these systems
        var wouldBlockError = OperatingSystem.IsMacOS() ? 35 : 11;
        while (true)
        {
            unsafe
            {
                if (NativeMethods.SendMsg(socket.SafeHandle, message, 0) >= 0)
                    return true;
            }

            var error = Marshal.GetLastPInvokeError();
            if (error is InterruptedError)
                continue;

            if (error != wouldBlockError || !socket.Poll(SendTimeout, SelectMode.SelectWrite))
                return false;
        }
    }

    /// <summary>
    /// Indicates whether an IPv4 address is assigned to an interface of the machine. Listing the addresses is slow, so they are
    /// read again only for an unknown address, and not at each datagram: an address added less than a second after the last
    /// read is unknown until then.
    /// </summary>
    private static bool IsLocalUnicastAddress(IPAddress address)
    {
        var localAddresses = Volatile.Read(ref s_localAddresses);
        if (localAddresses is not null && (localAddresses.Addresses.Contains(address) || Stopwatch.GetElapsedTime(localAddresses.Timestamp) < LocalAddressesLifetime))
            return localAddresses.Addresses.Contains(address);

        HashSet<IPAddress> addresses = [];
        try
        {
            foreach (var networkInterface in NetworkInterface.GetAllNetworkInterfaces())
            {
                foreach (var unicastAddress in networkInterface.GetIPProperties().UnicastAddresses)
                {
                    addresses.Add(unicastAddress.Address);
                }
            }
        }
        catch (NetworkInformationException)
        {
            // An interface was removed while it was read, for instance. The operating system chooses the source address of the
            // datagrams sent to the addresses that are missing, until the next read.
        }

        Volatile.Write(ref s_localAddresses, new LocalAddresses(addresses, Stopwatch.GetTimestamp()));
        return addresses.Contains(address);
    }

    /// <summary>
    /// Writes the ancillary data that sets the source address, a <c>cmsghdr</c> followed by an <c>in_pktinfo</c> or an
    /// <c>in6_pktinfo</c>, and returns its size.
    /// </summary>
    private static int WriteControl(Span<byte> destination, IPAddress source, int interfaceIndex)
    {
        destination.Clear();

        // The length is a size_t, and the data are aligned as it is, except on macOS, which uses a 32-bit length
        var alignment = OperatingSystem.IsMacOS() ? sizeof(uint) : IntPtr.Size;
        var headerSize = alignment + (2 * sizeof(int));
        var data = destination[headerSize..];

        int protocol;
        int type;
        int dataSize;
        if (source.AddressFamily is AddressFamily.InterNetworkV6)
        {
            protocol = ProtocolIPv6;
            type = OperatingSystem.IsWindows() ? 19 : OperatingSystem.IsMacOS() ? 46 : 50; // IPV6_PKTINFO
            dataSize = 16 + sizeof(uint);

            // A link-local address exists only on its interface. For the other addresses, let the operating system route the datagram.
            source.TryWriteBytes(data, out _);
            WriteInt32(data[16..], source.IsIPv6LinkLocal ? interfaceIndex : 0);
        }
        else
        {
            protocol = ProtocolIPv4;
            type = OperatingSystem.IsWindows() ? 19 : OperatingSystem.IsMacOS() ? 26 : 8; // IP_PKTINFO

            // Windows: source address, interface index. Others: interface index, source address, unused address.
            // Without an interface index, the operating system routes the datagram.
            dataSize = OperatingSystem.IsWindows() ? 8 : 12;
            source.TryWriteBytes(OperatingSystem.IsWindows() ? data : data[4..], out _);
        }

        // On a big-endian system, the low bits of a 64-bit length are the last ones
        WriteInt32(destination[(BitConverter.IsLittleEndian ? 0 : alignment - sizeof(uint))..], headerSize + dataSize);
        WriteInt32(destination[alignment..], protocol);
        WriteInt32(destination[(alignment + sizeof(int))..], type);

        return headerSize + ((dataSize + alignment - 1) / alignment * alignment);
    }

    private static void WriteInt32(Span<byte> destination, int value) => BitConverter.TryWriteBytes(destination, value);

    private sealed record LocalAddresses(HashSet<IPAddress> Addresses, long Timestamp);

    /// <summary><c>iovec</c></summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct UnixBuffer
    {
        public byte* Pointer;
        public nuint Length;
    }

    /// <summary><c>msghdr</c> of Linux</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct LinuxMessage
    {
        public byte* Name;
        public uint NameLength;
        public UnixBuffer* Buffers;
        public nuint BufferCount;
        public byte* Control;
        public nuint ControlLength;
        public int Flags;
    }

    /// <summary><c>msghdr</c> of macOS</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct MacOSMessage
    {
        public byte* Name;
        public uint NameLength;
        public UnixBuffer* Buffers;
        public int BufferCount;
        public byte* Control;
        public uint ControlLength;
        public int Flags;
    }

    /// <summary><c>WSABUF</c></summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsBuffer
    {
        public uint Length;
        public byte* Pointer;
    }

    /// <summary><c>WSAMSG</c></summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct WindowsMessage
    {
        public byte* Name;
        public int NameLength;
        public WindowsBuffer* Buffers;
        public uint BufferCount;
        public WindowsBuffer Control;
        public uint Flags;
    }

    private static class NativeMethods
    {
        [DllImport("libc", EntryPoint = "sendmsg", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        [SuppressMessage("Interoperability", "SYSLIB1054:Use 'LibraryImportAttribute' instead of 'DllImportAttribute' to generate P/Invoke marshalling code at compile time", Justification = "The code generated by the LibraryImport generator of .NET 10 does not compile under the updated memory safety rules")]
        internal static unsafe extern nint SendMsg(SafeSocketHandle socket, void* message, int flags);

        [DllImport("ws2_32.dll", EntryPoint = "WSASendMsg", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [SuppressMessage("Interoperability", "SYSLIB1054:Use 'LibraryImportAttribute' instead of 'DllImportAttribute' to generate P/Invoke marshalling code at compile time", Justification = "The code generated by the LibraryImport generator of .NET 10 does not compile under the updated memory safety rules")]
        internal static unsafe extern int WSASendMsg(SafeSocketHandle socket, WindowsMessage* message, uint flags, out uint sentByteCount, nint overlapped, nint completionRoutine);
    }
}
