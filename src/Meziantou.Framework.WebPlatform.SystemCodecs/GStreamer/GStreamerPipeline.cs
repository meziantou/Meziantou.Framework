using System.Diagnostics;
using System.Runtime.Versioning;
using static Meziantou.Framework.WebPlatform.SystemCodecs.GStreamer.GStreamerInterop;

namespace Meziantou.Framework.WebPlatform.SystemCodecs.GStreamer;

/// <summary>
/// A decoding pipeline of GStreamer: <c>appsrc ! decodebin ! convert ! appsink</c>. The decoding runs on the threads of the
/// pipeline: a pushed buffer is decoded once the source queue is empty, and the decoded samples are pulled from the sink;
/// the end of the stream gives the samples the decoders hold.
/// </summary>
[SupportedOSPlatform("linux")]
internal sealed class GStreamerPipeline : IDisposable
{
    // The timestamps of GStreamer are unsigned: the chunks are shifted by an hour, so that the negative timestamps (the
    // priming of the audio codecs) are kept
    private const long TimestampOffsetMicroseconds = 3_600_000_000;

    // The time to wait for the decoders after a buffer is consumed, and at the end of the stream
    private static readonly TimeSpan OutputWait = TimeSpan.FromMilliseconds(5);
    private static readonly TimeSpan EndOfStreamWait = TimeSpan.FromSeconds(5);

    private nint _pipeline;
    private nint _source;
    private nint _sink;

    private GStreamerPipeline(nint pipeline, nint source, nint sink)
    {
        _pipeline = pipeline;
        _source = source;
        _sink = sink;
    }

    /// <summary>Creates and starts a pipeline whose source has the caps of the compressed stream.</summary>
    /// <param name="sourceCaps">The caps of the chunks.</param>
    /// <param name="conversion">The elements between <c>decodebin</c> and the sink, with the caps of the decoded samples.</param>
    public static GStreamerPipeline Create(string sourceCaps, string conversion)
    {
        if (!EnsureInitialized())
            throw new InvalidOperationException("GStreamer is not installed");

        unsafe
        {
            nint error = 0;
            nint pipeline;
            fixed (byte* description = Utf8($"appsrc name=src format=time ! decodebin ! {conversion} ! appsink name=sink sync=false"))
            {
                pipeline = gst_parse_launch(description, &error);
            }

            if (error != 0)
            {
                g_error_free(error);
            }

            if (pipeline == 0)
                throw new InvalidDataException("GStreamer cannot create the decoding pipeline");

            nint source;
            nint sink;
            fixed (byte* name = Utf8("src"))
            {
                source = gst_bin_get_by_name(pipeline, name);
            }

            fixed (byte* name = Utf8("sink"))
            {
                sink = gst_bin_get_by_name(pipeline, name);
            }

            var result = new GStreamerPipeline(pipeline, source, sink);
            if (source == 0 || sink == 0)
            {
                result.Dispose();
                throw new InvalidDataException("GStreamer cannot create the decoding pipeline");
            }

            var caps = CreateCaps(sourceCaps);
            if (caps == 0)
            {
                result.Dispose();
                throw new InvalidDataException("GStreamer does not accept the caps " + sourceCaps);
            }

            gst_app_src_set_caps(source, caps);
            gst_mini_object_unref(caps);
            if (gst_element_set_state(pipeline, GstStatePlaying) == GstStateChangeFailure)
            {
                result.Dispose();
                throw new InvalidDataException("GStreamer cannot start the decoding pipeline");
            }

            return result;
        }
    }

    /// <summary>Pushes a buffer, and gives the decoded samples to <paramref name="onSample"/> (which does not keep them).</summary>
    public void Push(ReadOnlySpan<byte> data, long? timestamp, ulong? duration, Action<nint> onSample)
    {
        unsafe
        {
            var buffer = gst_buffer_new_allocate(0, (nuint)data.Length, 0);
            if (buffer == 0)
                throw new InvalidDataException("GStreamer cannot allocate a buffer");

            fixed (byte* pointer = data)
            {
                _ = gst_buffer_fill(buffer, 0, pointer, (nuint)data.Length);
            }

            SetTimestamps(buffer, timestamp is { } value ? (ulong)(value + TimestampOffsetMicroseconds) * 1000 : GstClockTimeNone, duration is { } length ? length * 1000 : GstClockTimeNone);

            // The source takes the buffer
            if (gst_app_src_push_buffer(_source, buffer) != 0)
                throw new InvalidDataException(PopError(_pipeline) ?? "GStreamer does not accept the buffer");

            // The buffer is consumed by the decoder
            var stopwatch = Stopwatch.StartNew();
            while (gst_app_src_get_current_level_bytes(_source) > 0 && stopwatch.Elapsed < EndOfStreamWait)
            {
                ThrowIfError();
                Thread.Sleep(1);
            }
        }

        Pull(OutputWait, onSample);
    }

    /// <summary>Ends the stream and gives the samples the decoders hold. The pipeline cannot be used afterwards.</summary>
    public void EndOfStream(Action<nint> onSample)
    {
        unsafe
        {
            _ = gst_app_src_end_of_stream(_source);
            var stopwatch = Stopwatch.StartNew();
            while (gst_app_sink_is_eos(_sink) == 0)
            {
                // The samples the decoders hold would be lost: the end of the stream is an error, not a silent truncation
                if (stopwatch.Elapsed >= EndOfStreamWait)
                    throw new InvalidDataException("The GStreamer decoder did not reach the end of the stream");

                Pull(TimeSpan.FromMilliseconds(20), onSample);
            }

            Pull(TimeSpan.Zero, onSample);
        }
    }

    private void Pull(TimeSpan timeout, Action<nint> onSample)
    {
        unsafe
        {
            while (true)
            {
                ThrowIfError();
                var sample = gst_app_sink_try_pull_sample(_sink, (ulong)timeout.Ticks * 100);
                if (sample == 0)
                    return;

                try
                {
                    onSample(sample);
                }
                finally
                {
                    gst_mini_object_unref(sample);
                }
            }
        }
    }

    private void ThrowIfError()
    {
        if (PopError(_pipeline) is { } message)
            throw new InvalidDataException("GStreamer cannot decode the stream: " + message);
    }

    /// <summary>Gets the timestamp of a decoded buffer, in microseconds, or null.</summary>
    public static long? GetTimestamp(nint buffer)
    {
        var pts = GetPts(buffer);
        return pts == GstClockTimeNone ? null : ((long)(pts / 1000)) - TimestampOffsetMicroseconds;
    }

    public void Dispose()
    {
        unsafe
        {
            if (_pipeline != 0)
            {
                _ = gst_element_set_state(_pipeline, GstStateNull);
            }

            if (_source != 0)
            {
                gst_object_unref(_source);
                _source = 0;
            }

            if (_sink != 0)
            {
                gst_object_unref(_sink);
                _sink = 0;
            }

            if (_pipeline != 0)
            {
                gst_object_unref(_pipeline);
                _pipeline = 0;
            }
        }
    }
}
