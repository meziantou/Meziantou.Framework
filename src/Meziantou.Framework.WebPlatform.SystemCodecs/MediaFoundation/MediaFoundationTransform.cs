using System.Runtime.Versioning;
using static Meziantou.Framework.WebPlatform.SystemCodecs.MediaFoundation.MediaFoundationInterop;

namespace Meziantou.Framework.WebPlatform.SystemCodecs.MediaFoundation;

/// <summary>
/// A synchronous decoder transform of Media Foundation (<c>IMFTransform</c>): it is found by its input subtype, receives
/// samples (<c>ProcessInput</c>) and gives the decoded samples (<c>ProcessOutput</c>), and renegotiates its output type
/// when the format of the stream changes.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class MediaFoundationTransform : IDisposable
{
    // A transform that never asks for more input would block the caller
    private const int MaxOutputsPerCall = 4096;

    private nint _activate;
    private nint _transform;

    private MediaFoundationTransform(nint activate, nint transform)
    {
        _activate = activate;
        _transform = transform;
    }

    public nint Handle => _transform;

    /// <summary>Returns whether a decoder of a subtype is registered.</summary>
    public static bool Exists(Guid category, Guid majorType, Guid subtype)
    {
        if (!EnsureStarted())
            return false;

        var activates = Enumerate(category, majorType, subtype);
        foreach (var activate in activates)
        {
            Release(activate);
        }

        return activates.Count > 0;
    }

    /// <summary>Creates the first registered decoder of a subtype that accepts an input type.</summary>
    /// <param name="category">The category of the transform (a decoder of audio or video).</param>
    /// <param name="majorType">The major type of the input type.</param>
    /// <param name="subtype">The subtype of the input type: the compressed format.</param>
    /// <param name="configureInput">Sets the attributes of the input type (the major type and the subtype are set).</param>
    /// <returns>The transform, or null when no decoder accepts the input type.</returns>
    public static MediaFoundationTransform? Create(Guid category, Guid majorType, Guid subtype, Action<nint> configureInput)
    {
        if (!EnsureStarted())
            return null;

        var activates = Enumerate(category, majorType, subtype);
        MediaFoundationTransform? result = null;
        var index = 0;
        try
        {
            for (; index < activates.Count && result is null; index++)
            {
                var activate = activates[index];
                if (ActivateObject(activate, IidImfTransform, out var transform) < 0)
                {
                    Release(activate);
                    continue;
                }

                var accepted = false;
                try
                {
                    var mediaType = CreateMediaType(majorType, subtype);
                    try
                    {
                        configureInput(mediaType);
                        accepted = SetInputType(transform, mediaType) >= 0;
                    }
                    finally
                    {
                        Release(mediaType);
                    }
                }
                finally
                {
                    // The transform that does not accept the stream, or whose configuration failed, is released with its activation object
                    if (accepted)
                    {
                        result = new MediaFoundationTransform(activate, transform);
                    }
                    else
                    {
                        Release(transform);
                        ShutdownObject(activate);
                        Release(activate);
                    }
                }
            }
        }
        finally
        {
            // The activation objects that were not tried
            for (; index < activates.Count; index++)
            {
                Release(activates[index]);
            }
        }

        return result;
    }

    private static List<nint> Enumerate(Guid category, Guid majorType, Guid subtype)
    {
        var result = new List<nint>();
        unsafe
        {
            var input = new MftRegisterTypeInfo { MajorType = majorType, Subtype = subtype };
            nint* activates;
            uint count;
            if (MFTEnumEx(category, MftEnumFlagSyncMft | MftEnumFlagLocalMft | MftEnumFlagSortAndFilter, &input, null, &activates, &count) < 0)
                return result;

            for (var i = 0; i < count; i++)
            {
                result.Add(activates[i]);
            }

            CoTaskMemFree((nint)activates);
        }

        return result;
    }

    public static nint CreateMediaType(Guid majorType, Guid subtype)
    {
        nint mediaType;
        unsafe
        {
            Check(MFCreateMediaType(&mediaType), "MFCreateMediaType");
        }

        SetGuid(mediaType, MfMtMajorType, majorType);
        SetGuid(mediaType, MfMtSubtype, subtype);
        return mediaType;
    }

    /// <summary>Sets the output type with the best score (a score of 0 or less is not a candidate).</summary>
    /// <returns>False when no output type has a positive score.</returns>
    public bool SelectOutputType(Func<nint, int> score)
    {
        var bestIndex = -1;
        var bestScore = 0;
        for (uint index = 0; index < 256; index++)
        {
            if (GetOutputAvailableType(_transform, index, out var mediaType) < 0)
                break;

            var value = score(mediaType);
            Release(mediaType);
            if (value > bestScore)
            {
                bestScore = value;
                bestIndex = (int)index;
            }
        }

        if (bestIndex < 0 || GetOutputAvailableType(_transform, (uint)bestIndex, out var selected) < 0)
            return false;

        try
        {
            return SetOutputType(_transform, selected) >= 0;
        }
        finally
        {
            Release(selected);
        }
    }

    /// <summary>Gets the current output type: the caller releases it.</summary>
    public nint GetOutputType()
    {
        Check(GetOutputCurrentType(_transform, out var mediaType), "IMFTransform::GetOutputCurrentType");
        return mediaType;
    }

    public void StartStreaming()
    {
        _ = ProcessMessage(_transform, MftMessageNotifyBeginStreaming);
        _ = ProcessMessage(_transform, MftMessageNotifyStartOfStream);
    }

    /// <summary>Gives an input sample; the outputs the transform has to give first are passed to <paramref name="onOutput"/>.</summary>
    public void ProcessInput(nint sample, Action<nint> onOutput, Action onStreamChange)
    {
        var hr = MediaFoundationInterop.ProcessInput(_transform, sample);
        if (hr == MfENotAccepting)
        {
            ProcessOutputs(onOutput, onStreamChange);
            hr = MediaFoundationInterop.ProcessInput(_transform, sample);
        }

        Check(hr, "IMFTransform::ProcessInput");
    }

    /// <summary>Gives the decoded samples to <paramref name="onOutput"/> (which releases them) until the transform needs more input.</summary>
    public void ProcessOutputs(Action<nint> onOutput, Action onStreamChange)
    {
        for (var i = 0; i < MaxOutputsPerCall; i++)
        {
            GetOutputStreamInfo(_transform, out var info);
            nint allocated = 0;
            if ((info.Flags & (MftOutputStreamProvidesSamples | MftOutputStreamCanProvideSamples)) == 0)
            {
                allocated = CreateSample(Math.Max(info.Size, 1));
            }

            var buffer = new MftOutputDataBuffer { Sample = allocated };
            var hr = ProcessOutput(_transform, ref buffer);
            Release(buffer.Events);
            if (hr < 0)
            {
                Release(allocated);
                if (buffer.Sample != 0 && buffer.Sample != allocated)
                {
                    Release(buffer.Sample);
                }

                // A decoder whose output type is known once it has read the stream (e.g. an Annex B stream) asks for more input
                if (hr is MfETransformNeedMoreInput or MfETransformTypeNotSet)
                    return;

                if (hr == MfETransformStreamChange)
                {
                    onStreamChange();
                    continue;
                }

                Check(hr, "IMFTransform::ProcessOutput");
            }

            if (buffer.Sample != allocated)
            {
                Release(allocated);
            }

            if (buffer.Sample != 0)
            {
                onOutput(buffer.Sample);
            }
        }
    }

    /// <summary>Asks the transform to give the samples it holds (the end of the stream).</summary>
    public void Drain(Action<nint> onOutput, Action onStreamChange)
    {
        _ = ProcessMessage(_transform, MftMessageCommandDrain);
        ProcessOutputs(onOutput, onStreamChange);
    }

    /// <summary>Drops the samples the transform holds.</summary>
    public void Flush() => _ = ProcessMessage(_transform, MftMessageCommandFlush);

    /// <summary>Creates a sample with a memory buffer of a size.</summary>
    public static nint CreateSample(uint size)
    {
        nint sample;
        nint buffer;
        unsafe
        {
            Check(MFCreateSample(&sample), "MFCreateSample");
            var hr = MFCreateMemoryBuffer(size, &buffer);
            if (hr < 0)
            {
                Release(sample);
                Check(hr, "MFCreateMemoryBuffer");
            }
        }

        AddBuffer(sample, buffer);
        Release(buffer);
        return sample;
    }

    /// <summary>Creates an input sample from the bytes of a chunk.</summary>
    public static nint CreateSample(ReadOnlySpan<byte> data, long timestamp, ulong? duration, bool isKey)
    {
        var sample = CreateSample((uint)Math.Max(data.Length, 1));
        try
        {
            var buffer = ConvertToContiguousBuffer(sample);
            try
            {
                var pointer = Lock(buffer, out _);
                unsafe
                {
                    data.CopyTo(new Span<byte>((void*)pointer, data.Length));
                }

                Unlock(buffer);
                SetCurrentLength(buffer, data.Length);
            }
            finally
            {
                Release(buffer);
            }

            // The times of Media Foundation are in units of 100 nanoseconds
            SetSampleTime(sample, timestamp * 10);
            if (duration is { } value)
            {
                SetSampleDuration(sample, (long)value * 10);
            }

            if (isKey)
            {
                SetUInt32(sample, MfSampleExtensionCleanPoint, 1);
            }

            return sample;
        }
        catch
        {
            Release(sample);
            throw;
        }
    }

    public void Dispose()
    {
        if (_transform != 0)
        {
            _ = ProcessMessage(_transform, MftMessageNotifyEndStreaming);
            Release(_transform);
            _transform = 0;
        }

        if (_activate != 0)
        {
            ShutdownObject(_activate);
            Release(_activate);
            _activate = 0;
        }
    }
}
