using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Antimalware;

namespace Meziantou.Framework.Win32;

[SupportedOSPlatform("windows10.0.10240")]
internal static partial class Amsi
{
    internal static HRESULT AmsiInitialize(string appName, out AmsiContextSafeHandle amsiContext)
    {
        unsafe
        {
            HAMSICONTEXT context;
            HRESULT result;
            fixed (char* appNamePointer = appName)
            {
                result = PInvoke.AmsiInitialize(appNamePointer, &context);
            }

            // Only take ownership of the handle the call actually produced: on failure the out parameter
            // carries no handle the caller is allowed to pass back to AmsiUninitialize.
            amsiContext = result.Failed ? new AmsiContextSafeHandle() : new AmsiContextSafeHandle((nint)context);
            return result;
        }
    }

    internal static void AmsiUninitialize(IntPtr amsiContext)
    {
        unsafe
        {
            PInvoke.AmsiUninitialize((HAMSICONTEXT)amsiContext);
        }
    }

    internal static HRESULT AmsiOpenSession(AmsiContextSafeHandle amsiContext, out AmsiSessionSafeHandle session)
    {
        unsafe
        {
            var contextAddRef = false;
            try
            {
                amsiContext.DangerousAddRef(ref contextAddRef);
                var result = PInvoke.AmsiOpenSession((HAMSICONTEXT)amsiContext.DangerousGetHandle(), out var nativeSession);
                session = result.Failed ? new AmsiSessionSafeHandle() : new AmsiSessionSafeHandle(amsiContext, (nint)nativeSession);
                return result;
            }
            finally
            {
                if (contextAddRef)
                    amsiContext.DangerousRelease();
            }
        }
    }

    internal static void AmsiCloseSession(AmsiContextSafeHandle amsiContext, IntPtr session)
    {
        unsafe
        {
            // Called from AmsiSessionSafeHandle.ReleaseHandle, which already holds a reference on the context.
            PInvoke.AmsiCloseSession((HAMSICONTEXT)amsiContext.DangerousGetHandle(), (HAMSISESSION)session);
        }
    }

    internal static AmsiResult Scan(AmsiContextSafeHandle amsiContext, string payload, string contentName, AmsiSessionSafeHandle session)
    {
        // AmsiScanString reads the string up to its first null character: the rest would be reported as not detected
        // without being scanned. Scan the characters as a buffer instead, which includes the null characters.
        return Scan(amsiContext, unsafe(MemoryMarshal.AsBytes(payload.AsSpan())), contentName, session);
    }

    internal static AmsiResult Scan(AmsiContextSafeHandle amsiContext, ReadOnlySpan<byte> payload, string contentName, AmsiSessionSafeHandle session)
    {
        // AMSI rejects an empty buffer with E_INVALIDARG, although there is nothing to detect in it
        if (payload.IsEmpty)
            return AmsiResult.NotDetected;

        var hr = AmsiScanBuffer(amsiContext, payload, contentName, session, out var result);
        _ = unsafe(hr.ThrowOnFailure());
        return result;
    }

    private static HRESULT AmsiScanBuffer(AmsiContextSafeHandle amsiContext, ReadOnlySpan<byte> buffer, string contentName, AmsiSessionSafeHandle session, out AmsiResult result)
    {
        unsafe
        {
            var contextAddRef = false;
            var sessionAddRef = false;
            try
            {
                // DangerousGetHandle opts out of the lifetime guarantees SafeHandle exists to provide: the handles
                // are unreferenced in this frame once the raw pointers are read, so a collection during the scan
                // could run the critical finalizer and uninitialize the context while the provider is still using it.
                amsiContext.DangerousAddRef(ref contextAddRef);
                session.DangerousAddRef(ref sessionAddRef);

                var returnValue = PInvoke.AmsiScanBuffer((HAMSICONTEXT)amsiContext.DangerousGetHandle(), buffer, contentName, (HAMSISESSION)session.DangerousGetHandle(), out var nativeResult);
                result = (AmsiResult)nativeResult;
                return returnValue;
            }
            finally
            {
                if (sessionAddRef)
                    session.DangerousRelease();

                if (contextAddRef)
                    amsiContext.DangerousRelease();
            }
        }
    }
}
