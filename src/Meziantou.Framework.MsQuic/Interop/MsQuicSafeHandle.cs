using System.Runtime.InteropServices;

namespace Meziantou.Framework.MsQuic.Interop;

// An MsQuic handle (configuration, listener, connection, stream). A stream keeps a reference on its connection, so the
// connection is closed after its streams: MsQuic requires it.
//
// MsQuic aborts the process when it is called with a closed handle, so a call that can race the disposal of its object
// takes a reference with Acquire: checking that the object is not disposed is not enough, as the handle can close between
// the check and the call. The handle closes when the last reference is released, maybe after Dispose returns.
//
// The context of the callback of a listener, a connection or a stream is a strong GCHandle of its managed object, freed
// once MsQuic reports the last event of a connection or a stream (SHUTDOWN_COMPLETE), and at the latest after the handle
// is closed: closing an object that is not shut down reports its last events, during the close. A weak handle would
// let the garbage collector collect an object whose only references are the continuations of its pending operations
// (the tasks MsQuic completes): its finalizer would then close the handle and abort the stream or the connection.
internal sealed class MsQuicSafeHandle : SafeHandle
{
    private readonly delegate* unmanaged[Cdecl]<nint, void> _close;
    private readonly MsQuicSafeHandle? _parent;
    private GCHandle _context;
    private int _contextFreed;

    public MsQuicSafeHandle(nint handle, delegate* unmanaged[Cdecl]<nint, void> close, GCHandle context = default, MsQuicSafeHandle? parent = null)
        : base(invalidHandleValue: 0, ownsHandle: true)
    {
        _close = close;
        _context = context;
        if (parent is not null)
        {
            var success = false;
            parent.DangerousAddRef(ref success);
            _parent = parent;
        }

        SetHandle(handle);
    }

    public override bool IsInvalid => handle == 0;

    /// <summary>Keeps the handle open until the reference is disposed. When the handle is already closed, <see cref="Reference.IsOpen"/> is <see langword="false"/>.</summary>
    public Reference Acquire()
    {
        if (IsClosed)
            return default;

        var addedReference = false;
        try
        {
            DangerousAddRef(ref addedReference);
        }
        catch (ObjectDisposedException)
        {
            return default;
        }

        return new Reference(this);
    }

    /// <summary>Frees the context of the callback. MsQuic must not call the callback anymore: call it on the last event of the handle.</summary>
    public void FreeContext()
    {
        if (_context.IsAllocated && Interlocked.Exchange(ref _contextFreed, 1) == 0)
        {
            unsafe
            {
                _context.Free();
            }
        }
    }

    protected override bool ReleaseHandle()
    {
        unsafe
        {
            _close(handle);
        }

        // MsQuic calls no callback after its close function returns
        FreeContext();
        _parent?.DangerousRelease();
        return true;
    }

    public readonly ref struct Reference
    {
        private readonly MsQuicSafeHandle? _safeHandle;

        // The caller added the reference
        internal Reference(MsQuicSafeHandle safeHandle)
        {
            _safeHandle = safeHandle;
        }

        public bool IsOpen => _safeHandle is not null;

        public nint Value => _safeHandle!.handle;

        public void Dispose() => _safeHandle?.DangerousRelease();
    }
}
