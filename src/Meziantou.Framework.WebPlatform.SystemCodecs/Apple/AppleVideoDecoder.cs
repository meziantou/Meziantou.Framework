using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.SystemCodecs.Internals;
using Meziantou.Framework.WebPlatform.WebCodecs;
using static Meziantou.Framework.WebPlatform.SystemCodecs.Apple.AppleInterop;

namespace Meziantou.Framework.WebPlatform.SystemCodecs.Apple;

/// <summary>
/// A video decoder of VideoToolbox (<c>VTDecompressionSession</c>): AVC, HEVC, VP9 and AV1. The session is created on the
/// first key frame, and created again when the parameter sets of an Annex B stream change. VideoToolbox outputs the frames
/// in decoding order: <see cref="FrameReorderQueue"/> sorts them by timestamp.
/// </summary>
/// <remarks>
/// A hardware decoder can fail on a valid stream (the paravirtualized decoder of a virtual machine, a decoder that the
/// system takes back): when the hardware decoder of AVC or HEVC reports an error, the session is created again with the
/// software decoder, which decodes the samples from the last key frame again, as browsers fall back to software decoding.
/// VP9 and AV1 have a hardware decoder only: the session is created again with the hardware decoder, which decodes the
/// samples from the last key frame again, and the chunk fails when the new session reports an error too. The frames that
/// the previous session already output are not output twice. A virtual machine whose host does not answer in time reports
/// a timeout, which says nothing about the stream: a session that cannot be created or that fails on a frame for this
/// reason is created again, up to <see cref="MaxTimeoutsPerChunk"/> timeouts for a chunk. A group of pictures of more
/// than 32 MiB is not kept: an error of the hardware decoder in it fails the chunk.
/// </remarks>
[SupportedOSPlatform("macos")]
internal sealed class AppleVideoDecoder : MediaVideoDecoder
{
    private readonly Constants _symbols;
    private readonly MediaCodecString _codec;
    private readonly VideoDecoderConfig _config;
    private readonly SystemMediaCodecOptions _options;
    private readonly ParameterSets? _configuredParameterSets;
    private readonly byte[]? _description;
    private readonly FrameReorderQueue _reorderQueue;
    private readonly List<VideoFrame> _decodedFrames = [];

    // The samples since the last key frame are kept up to this size: a longer group of pictures is not decoded again
    private const int MaxSamplesSinceKeyFrameSize = 32 * 1024 * 1024;

    // The status that a session reports for a frame it cannot decode
    internal const int KVTVideoDecoderBadDataErr = -12909;

    // The status, missing from the headers of VideoToolbox, that the paravirtualized decoder of a virtual machine reports
    // when the host does not answer in time (about 2 seconds): for a frame, or for the creation of a session
    internal const int KVTParavirtualizationTimeoutErr = -19092;

    // The timeouts of the host after which a chunk fails: each one takes about 2 seconds
    internal const int MaxTimeoutsPerChunk = 4;

    // The samples since the last key frame, and the indexes in the list of the ones whose frame was output: what the
    // software decoder decodes again when the hardware decoder fails. The index of a sample is its sourceFrameRefCon
    private readonly List<(byte[] Sample, CMSampleTimingInfo Timing)> _samplesSinceKeyFrame = [];
    private readonly HashSet<nint> _outputSamples = [];
    private long _samplesSinceKeyFrameSize;
    private bool _samplesSinceKeyFrameTruncated;
    private bool _hardwareDecoderFailed;
    private bool _redecoding;
    private GCHandle _handle;
    private ParameterSets? _parameterSets;
    private nint _formatDescription;
    private nint _session;
    private Exception? _callbackException;
    private int _callbackStatus;
    private int _timeouts;

    public AppleVideoDecoder(Constants symbols, MediaCodecString codec, VideoDecoderConfig config, byte[]? description, SystemMediaCodecOptions options)
    {
        _symbols = symbols;
        _codec = codec;
        _config = config;
        _options = options;
        _description = description;
        _reorderQueue = new FrameReorderQueue(codec.Codec is MediaCodec.Avc or MediaCodec.Hevc);
        if (description is not null)
        {
            _configuredParameterSets = codec.Codec switch
            {
                MediaCodec.Avc => ParameterSets.ParseAvcDecoderConfigurationRecord(description),
                MediaCodec.Hevc => ParameterSets.ParseHevcDecoderConfigurationRecord(description),
                _ => null,
            };
        }

        _handle = GCHandle.Alloc(this, GCHandleType.Weak);
    }

    /// <summary>Gets or sets the number of the next frames of the hardware decoder that fail, as on a hardware decoder that fails on a valid stream: for the tests.</summary>
    internal int SimulatedFrameErrors { get; set; }

    /// <summary>Gets or sets the status of the frames that fail because of <see cref="SimulatedFrameErrors"/>: for the tests.</summary>
    internal int SimulatedFrameStatus { get; set; } = KVTVideoDecoderBadDataErr;

    /// <summary>Gets or sets the number of the next hardware sessions whose creation fails because the host does not answer in time: for the tests.</summary>
    internal int SimulatedSessionTimeouts { get; set; }

    /// <summary>
    /// Returns whether VideoToolbox creates a session for a codec that it may decode in hardware only (VP9, AV1): a virtual
    /// machine can report the hardware decoder without giving it (kVTCouldNotFindVideoDecoderErr).
    /// </summary>
    public static bool CanCreateSession(Constants symbols, MediaCodecString codec, SystemMediaCodecOptions options)
    {
        var config = new VideoDecoderConfig { Codec = codec.Value, CodedWidth = 64, CodedHeight = 64 };
        using var decoder = new AppleVideoDecoder(symbols, codec, config, description: null, options);
        try
        {
            if (codec.Codec == MediaCodec.Vp9)
            {
                decoder.CreateVideoFormatDescription(KCMVideoCodecTypeVp9, "vpcC", VideoBitstreams.CreateVpcC(codec), size: null);
            }
            else
            {
                decoder.CreateVideoFormatDescription(KCMVideoCodecTypeAv1, "av1C", VideoBitstreams.CreateAv1C(codec, []), size: null);
            }

            return true;
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    public override IReadOnlyList<VideoFrame> Decode(EncodedVideoChunk chunk)
    {
        _timeouts = 0;
        var sample = PrepareSample(chunk);
        if (sample is null)
            return [];

        var isKeyFrame = chunk.Type == EncodedVideoChunkType.Key;
        var timing = new CMSampleTimingInfo
        {
            PresentationTimeStamp = CMTime.FromMicroseconds(chunk.Timestamp),
            Duration = chunk.Duration is { } duration ? CMTime.FromMicroseconds((long)duration) : default,
            DecodeTimeStamp = default,
        };

        var canDecodeAgain = CanDecodeAgain;
        nint sampleIndex = -1;
        if (canDecodeAgain)
        {
            if (isKeyFrame)
            {
                ClearSamplesSinceKeyFrame();
            }

            if (!_samplesSinceKeyFrameTruncated && _samplesSinceKeyFrameSize + sample.Length <= MaxSamplesSinceKeyFrameSize)
            {
                sampleIndex = _samplesSinceKeyFrame.Count;
                _samplesSinceKeyFrame.Add((sample, timing));
                _samplesSinceKeyFrameSize += sample.Length;
            }
            else
            {
                // The group of pictures is too long to be decoded again: an error of the hardware decoder fails the chunk
                ClearSamplesSinceKeyFrame();
                _samplesSinceKeyFrameTruncated = true;
                canDecodeAgain = false;
            }
        }

        var status = DecodeSample(sample, timing, sampleIndex);
        if (canDecodeAgain && (status != 0 || _callbackException is not null))
        {
            status = DecodeAgainInNewSessions(status);
        }

        if (status != 0)
            throw new InvalidDataException($"VideoToolbox cannot decode the chunk ({FourCharCode(status)})");

        return TakeFrames(isKeyFrame, flush: false);
    }

    /// <summary>
    /// Gets whether the decoder creates a new session when the session fails: AVC and HEVC have a software decoder, used
    /// once the hardware decoder fails, unless the configuration asks for the hardware; VP9 and AV1 have a hardware decoder
    /// only, whose new session can decode the frames that the previous one failed on.
    /// </summary>
    private bool CanDecodeAgain => _codec.Codec switch
    {
        MediaCodec.Avc or MediaCodec.Hevc => !_hardwareDecoderFailed && !PreferSoftware && _config.HardwareAcceleration != HardwareAcceleration.PreferHardware,
        _ => true,
    };

    /// <summary>Gets whether the sessions may use the hardware decoder. VP9 and AV1 have no other decoder.</summary>
    private bool UsesHardwareDecoder => _codec.Codec is not (MediaCodec.Avc or MediaCodec.Hevc) || (!_hardwareDecoderFailed && !PreferSoftware);

    private bool PreferSoftware => _options.PreferSoftwareDecoding || _config.HardwareAcceleration == HardwareAcceleration.PreferSoftware;

    /// <summary>Decodes a sample and waits for its frames.</summary>
    /// <param name="sample">The bytes of the sample.</param>
    /// <param name="timing">The timestamps of the sample.</param>
    /// <param name="sampleIndex">The index of the sample in <see cref="_samplesSinceKeyFrame"/>, or -1.</param>
    /// <returns>The status of <c>VTDecompressionSessionDecodeFrame</c>; the errors of the frames are in <see cref="_callbackException"/>.</returns>
    private int DecodeSample(byte[] sample, CMSampleTimingInfo timing, nint sampleIndex)
    {
        unsafe
        {
            nint blockBuffer = 0;
            nint sampleBuffer = 0;
            try
            {
                Check(CMBlockBufferCreateWithMemoryBlock(0, null, (nuint)sample.Length, 0, null, 0, (nuint)sample.Length, KCMBlockBufferAssureMemoryNowFlag, &blockBuffer), "CMBlockBufferCreateWithMemoryBlock");
                fixed (byte* pointer = sample)
                {
                    Check(CMBlockBufferReplaceDataBytes(pointer, blockBuffer, 0, (nuint)sample.Length), "CMBlockBufferReplaceDataBytes");
                }

                var size = (nuint)sample.Length;
                Check(CMSampleBufferCreateReady(0, blockBuffer, _formatDescription, 1, 1, &timing, 1, &size, &sampleBuffer), "CMSampleBufferCreateReady");

                uint infoFlags;
                var status = VTDecompressionSessionDecodeFrame(_session, sampleBuffer, 0, (void*)sampleIndex, &infoFlags);
                _ = VTDecompressionSessionWaitForAsynchronousFrames(_session);
                return status;
            }
            finally
            {
                if (sampleBuffer != 0)
                {
                    CFRelease(sampleBuffer);
                }

                if (blockBuffer != 0)
                {
                    CFRelease(blockBuffer);
                }
            }
        }
    }

    /// <summary>
    /// Decodes the samples since the last key frame in new sessions, until one decodes them all: a session that fails on a
    /// frame gets one new session, and the timeouts of the host up to <see cref="MaxTimeoutsPerChunk"/>.
    /// </summary>
    /// <param name="status">The status of the sample that the current session cannot decode.</param>
    /// <returns>The status of the first sample that the last session cannot decode, or 0; the errors of the frames are in <see cref="_callbackException"/>.</returns>
    private int DecodeAgainInNewSessions(int status)
    {
        var succeeded = false;
        var frameErrors = 0;
        try
        {
            while (status != 0 || _callbackException is not null)
            {
                var error = status != 0 ? status : _callbackStatus;
                var canRetry = error == KVTParavirtualizationTimeoutErr ? ++_timeouts < MaxTimeoutsPerChunk : ++frameErrors == 1;
                if (!canRetry || !CanDecodeAgain)
                    return status;

                status = DecodeAgainInNewSession();
            }

            succeeded = true;
            return 0;
        }
        finally
        {
            // The new hardware session of VP9 and AV1 can fail too: the samples are kept to be decoded again
            if (!succeeded || !CanDecodeAgain)
            {
                ClearSamplesSinceKeyFrame();
            }
        }
    }

    /// <summary>
    /// Creates the session again, with the software decoder for AVC and HEVC, and decodes the samples since the last key
    /// frame again: the frames that the previous sessions output before their error are skipped.
    /// </summary>
    /// <returns>The status of the first sample that the new session cannot decode, or 0.</returns>
    private int DecodeAgainInNewSession()
    {
        if (_codec.Codec is MediaCodec.Avc or MediaCodec.Hevc)
        {
            _hardwareDecoderFailed = true;
        }

        _callbackException = null;
        InvalidateSession();
        CreateSession();

        _redecoding = true;
        try
        {
            for (var i = 0; i < _samplesSinceKeyFrame.Count; i++)
            {
                var (sample, timing) = _samplesSinceKeyFrame[i];
                var status = DecodeSample(sample, timing, i);
                if (status != 0 || _callbackException is not null)
                    return status;
            }

            return 0;
        }
        finally
        {
            _redecoding = false;
        }
    }

    private void ClearSamplesSinceKeyFrame()
    {
        _samplesSinceKeyFrame.Clear();
        _outputSamples.Clear();
        _samplesSinceKeyFrameSize = 0;
        _samplesSinceKeyFrameTruncated = false;
    }

    public override IReadOnlyList<VideoFrame> Flush()
    {
        unsafe
        {
            if (_session != 0)
            {
                _ = VTDecompressionSessionFinishDelayedFrames(_session);
                _ = VTDecompressionSessionWaitForAsynchronousFrames(_session);
            }

            return TakeFrames(isKeyFrame: false, flush: true);
        }
    }

    public override void Reset()
    {
        unsafe
        {
            if (_session != 0)
            {
                _ = VTDecompressionSessionWaitForAsynchronousFrames(_session);
            }

            _decodedFrames.Clear();
            _reorderQueue.Clear();
            _callbackException = null;
            ClearSamplesSinceKeyFrame();
        }
    }

    protected override void Dispose(bool disposing)
    {
        unsafe
        {
            DestroySession();
            if (_handle.IsAllocated)
            {
                _handle.Free();
            }

            base.Dispose(disposing);
        }
    }

    private List<VideoFrame> TakeFrames(bool isKeyFrame, bool flush)
    {
        if (_callbackException is { } exception)
        {
            _callbackException = null;
            _decodedFrames.Clear();
            throw new InvalidDataException("VideoToolbox cannot decode the chunk: " + exception.Message, exception);
        }

        var result = _reorderQueue.Push(_decodedFrames, isKeyFrame, flush);
        _decodedFrames.Clear();
        return result;
    }

    /// <summary>Gets the bytes of the sample buffer of a chunk, and creates the session if needed.</summary>
    private byte[]? PrepareSample(EncodedVideoChunk chunk)
    {
        var data = chunk.Data;
        switch (_codec.Codec)
        {
            case MediaCodec.Avc or MediaCodec.Hevc:
                var isHevc = _codec.Codec == MediaCodec.Hevc;
                var units = _configuredParameterSets is { } configured ? NalUnits.SplitLengthPrefixed(data, configured.LengthSize) : NalUnits.SplitAnnexB(data);
                var parameterSets = _configuredParameterSets ?? MergeParameterSets(isHevc, ParameterSets.FromUnits(isHevc, units));
                if (parameterSets is null || !parameterSets.HasRequiredUnits)
                {
                    if (_session == 0)
                        throw new InvalidDataException("The stream has no parameter sets before the first frame");

                    parameterSets = _parameterSets!;
                }

                if (_session == 0 || !ReferenceEquals(parameterSets, _parameterSets))
                {
                    CreateFormatDescription(parameterSets);
                }

                // The parameter sets are in the format description: the sample has the units of the picture, with 4-byte lengths
                units.RemoveAll(unit => parameterSets.IsParameterSet(unit.Span));
                return units.Count == 0 ? null : NalUnits.ToLengthPrefixed(units);

            case MediaCodec.Vp9:
                if (_session == 0)
                {
                    var size = VideoBitstreams.ReadVp9KeyFrameSize(data.Span);
                    CreateVideoFormatDescription(KCMVideoCodecTypeVp9, "vpcC", _description ?? VideoBitstreams.CreateVpcC(_codec), size);
                }

                return data.ToArray();

            case MediaCodec.Av1:
                if (_session == 0)
                {
                    var description = _description;
                    if (description is null)
                    {
                        var sequenceHeader = VideoBitstreams.FindAv1SequenceHeader(data.Span);
                        if (sequenceHeader.IsEmpty)
                            throw new InvalidDataException("The first chunk has no sequence header");

                        description = VideoBitstreams.CreateAv1C(_codec, sequenceHeader);
                    }

                    CreateVideoFormatDescription(KCMVideoCodecTypeAv1, "av1C", description, size: null);
                }

                return data.ToArray();

            default:
                throw new NotSupportedException($"The codec '{_codec}' is not supported");
        }
    }

    /// <summary>Gets the parameter sets of an Annex B stream: the current ones, unless the access unit has new ones.</summary>
    private ParameterSets? MergeParameterSets(bool isHevc, ParameterSets? units)
    {
        if (units is null)
            return _parameterSets;

        if (_parameterSets is not null && units.SequenceEqual(_parameterSets))
            return _parameterSets;

        if (!units.HasRequiredUnits && _parameterSets is not null)
        {
            // Some parameter sets were repeated: replace the ones of the same type
            var merged = new List<byte[]>(_parameterSets.Units);
            foreach (var unit in units.Units)
            {
                var type = isHevc ? NalUnits.GetHevcType(unit) : NalUnits.GetAvcType(unit);
                merged.RemoveAll(existing => (isHevc ? NalUnits.GetHevcType(existing) : NalUnits.GetAvcType(existing)) == type);
                merged.Add(unit);
            }

            merged.Sort((left, right) => (isHevc ? NalUnits.GetHevcType(left) : NalUnits.GetAvcType(left)).CompareTo(isHevc ? NalUnits.GetHevcType(right) : NalUnits.GetAvcType(right)));
            var result = new ParameterSets(isHevc, 4, merged);
            return result.SequenceEqual(_parameterSets) ? _parameterSets : result;
        }

        return units;
    }

    private void CreateFormatDescription(ParameterSets parameterSets)
    {
        unsafe
        {
            var count = parameterSets.Units.Count;
            var handles = new GCHandle[count];
            var pointers = new byte*[count];
            var sizes = new nuint[count];
            nint formatDescription = 0;
            try
            {
                for (var i = 0; i < count; i++)
                {
                    handles[i] = GCHandle.Alloc(parameterSets.Units[i], GCHandleType.Pinned);
                    pointers[i] = (byte*)handles[i].AddrOfPinnedObject();
                    sizes[i] = (nuint)parameterSets.Units[i].Length;
                }

                fixed (byte** pointersPointer = pointers)
                fixed (nuint* sizesPointer = sizes)
                {
                    var status = parameterSets.IsHevc
                        ? CMVideoFormatDescriptionCreateFromHEVCParameterSets(0, (nuint)count, pointersPointer, sizesPointer, 4, 0, &formatDescription)
                        : CMVideoFormatDescriptionCreateFromH264ParameterSets(0, (nuint)count, pointersPointer, sizesPointer, 4, &formatDescription);
                    if (status != 0)
                        throw new InvalidDataException($"The parameter sets are invalid ({FourCharCode(status)})");
                }
            }
            finally
            {
                foreach (var handle in handles)
                {
                    if (handle.IsAllocated)
                    {
                        handle.Free();
                    }
                }
            }

            _parameterSets = parameterSets;
            ReplaceFormatDescription(formatDescription);
        }
    }

    private void CreateVideoFormatDescription(uint codecType, string atomName, byte[] atom, (int Width, int Height)? size)
    {
        unsafe
        {
            var width = (int?)_config.CodedWidth ?? size?.Width ?? 0;
            var height = (int?)_config.CodedHeight ?? size?.Height ?? 0;
            var extensions = CreateMutableDictionary(_symbols);
            var atoms = CreateMutableDictionary(_symbols);
            var atomKey = CreateString(atomName);
            try
            {
                SetAndRelease(atoms, atomKey, CreateData(atom));
                CFDictionarySetValue(extensions, _symbols.SampleDescriptionExtensionAtoms, atoms);
                nint formatDescription;
                unsafe
                {
                    var status = CMVideoFormatDescriptionCreate(0, codecType, width, height, extensions, &formatDescription);
                    if (status != 0)
                        throw new InvalidDataException($"The configuration is invalid ({FourCharCode(status)})");
                }

                ReplaceFormatDescription(formatDescription);
            }
            finally
            {
                CFRelease(atomKey);
                CFRelease(atoms);
                CFRelease(extensions);
            }
        }
    }

    private void ReplaceFormatDescription(nint formatDescription)
    {
        unsafe
        {
            // The samples since the key frame are of the previous format description
            ClearSamplesSinceKeyFrame();
            if (_session != 0 && VTDecompressionSessionCanAcceptFormatDescription(_session, formatDescription) != 0)
            {
                CFRelease(_formatDescription);
                _formatDescription = formatDescription;
                return;
            }

            // A new session: the frames of the previous one are output first
            if (_session != 0)
            {
                _ = VTDecompressionSessionWaitForAsynchronousFrames(_session);
            }

            DestroySession();
            _formatDescription = formatDescription;
            CreateSession();
        }
    }

    /// <summary>
    /// Creates the session. The creation is tried again when the host of a virtual machine does not answer in time, with the
    /// software decoder for AVC and HEVC.
    /// </summary>
    private void CreateSession()
    {
        var status = TryCreateSession();
        while (status == KVTParavirtualizationTimeoutErr && ++_timeouts < MaxTimeoutsPerChunk)
        {
            if (_codec.Codec is MediaCodec.Avc or MediaCodec.Hevc && CanDecodeAgain)
            {
                _hardwareDecoderFailed = true;
            }

            status = TryCreateSession();
        }

        if (status != 0)
            throw new InvalidDataException($"VideoToolbox cannot decode the stream ({FourCharCode(status)})");
    }

    /// <summary>Creates the session.</summary>
    /// <returns>The status of <c>VTDecompressionSessionCreate</c>.</returns>
    private int TryCreateSession()
    {
        if (UsesHardwareDecoder && SimulatedSessionTimeouts > 0)
        {
            SimulatedSessionTimeouts--;
            return KVTParavirtualizationTimeoutErr;
        }

        unsafe
        {
            var destination = CreateMutableDictionary(_symbols);
            var specification = CreateMutableDictionary(_symbols);
            try
            {
                var pixelFormat = _options.VideoPixelFormat == VideoPixelFormat.BGRA ? KCVPixelFormatType32Bgra : KCVPixelFormatType420YpCbCr8BiPlanarVideoRange;
                SetAndRelease(destination, _symbols.PixelFormatTypeKey, CreateNumber((int)pixelFormat));
                if (!UsesHardwareDecoder)
                {
                    CFDictionarySetValue(specification, _symbols.EnableHardwareAcceleratedVideoDecoder, _symbols.BooleanFalse);
                }

                var callback = new VTDecompressionOutputCallbackRecord
                {
                    DecompressionOutputCallback = &OnFrameDecoded,
                    DecompressionOutputRefCon = GCHandle.ToIntPtr(_handle),
                };
                nint session;
                var status = VTDecompressionSessionCreate(0, _formatDescription, specification, destination, &callback, &session);
                if (status == 0)
                {
                    _session = session;
                }

                return status;
            }
            finally
            {
                CFRelease(specification);
                CFRelease(destination);
            }
        }
    }

    private void DestroySession()
    {
        unsafe
        {
            InvalidateSession();
            if (_formatDescription != 0)
            {
                CFRelease(_formatDescription);
                _formatDescription = 0;
            }
        }
    }

    /// <summary>Releases the session, and keeps the format description.</summary>
    private void InvalidateSession()
    {
        unsafe
        {
            if (_session != 0)
            {
                VTDecompressionSessionInvalidate(_session);
                CFRelease(_session);
                _session = 0;
            }
        }
    }

    [UnmanagedCallersOnly]
    private static void OnFrameDecoded(nint refCon, nint sourceFrameRefCon, int status, uint infoFlags, nint imageBuffer, CMTime presentationTimeStamp, CMTime presentationDuration)
    {
        unsafe
        {
            if (GCHandle.FromIntPtr(refCon).Target is not AppleVideoDecoder decoder)
                return;

            try
            {
                const uint FrameDropped = 2;
                if (status == 0 && decoder.SimulatedFrameErrors > 0 && decoder.UsesHardwareDecoder)
                {
                    decoder.SimulatedFrameErrors--;
                    status = decoder.SimulatedFrameStatus;
                }

                if (status != 0)
                {
                    decoder.SetCallbackException(new InvalidDataException($"VideoToolbox cannot decode a frame ({FourCharCode(status)})"), status);
                    return;
                }

                if (imageBuffer == 0 || (infoFlags & FrameDropped) != 0)
                    return;

                // The previous session already output the frame of this sample before its error
                if (decoder._redecoding && decoder._outputSamples.Contains(sourceFrameRefCon))
                    return;

                var frame = decoder.CopyFrame(imageBuffer, presentationTimeStamp.ToMicroseconds() ?? 0, presentationDuration.ToMicroseconds() is > 0 and var duration ? (ulong)duration : null);
                decoder._decodedFrames.Add(frame);
                if (sourceFrameRefCon >= 0)
                {
                    decoder._outputSamples.Add(sourceFrameRefCon);
                }
            }
            catch (Exception exception)
            {
                decoder.SetCallbackException(exception, status: 0);
            }
        }
    }

    /// <summary>Keeps the first error of the frames, and its status when VideoToolbox reports one.</summary>
    private void SetCallbackException(Exception exception, int status)
    {
        if (_callbackException is null)
        {
            _callbackException = exception;
            _callbackStatus = status;
        }
    }

    private VideoFrame CopyFrame(nint pixelBuffer, long timestamp, ulong? duration)
    {
        unsafe
        {
            if (CVPixelBufferLockBaseAddress(pixelBuffer, KCVPixelBufferLockReadOnly) != 0)
                throw new InvalidDataException("The pixels of the decoded frame cannot be read");

            try
            {
                var width = (int)CVPixelBufferGetWidth(pixelBuffer);
                var height = (int)CVPixelBufferGetHeight(pixelBuffer);
                var format = CVPixelBufferGetPixelFormatType(pixelBuffer);
                unsafe
                {
                    if (format == KCVPixelFormatType32Bgra)
                        return DecodedOutputs.CreateBgra((byte*)CVPixelBufferGetBaseAddress(pixelBuffer), (nint)CVPixelBufferGetBytesPerRow(pixelBuffer), width, height, timestamp, duration);

                    if (format is KCVPixelFormatType420YpCbCr8BiPlanarVideoRange or KCVPixelFormatType420YpCbCr8BiPlanarFullRange)
                    {
                        return DecodedOutputs.CreateNv12(
                            (byte*)CVPixelBufferGetBaseAddressOfPlane(pixelBuffer, 0), (nint)CVPixelBufferGetBytesPerRowOfPlane(pixelBuffer, 0),
                            (byte*)CVPixelBufferGetBaseAddressOfPlane(pixelBuffer, 1), (nint)CVPixelBufferGetBytesPerRowOfPlane(pixelBuffer, 1),
                            width, height, timestamp, duration,
                            GetColorSpace(pixelBuffer, fullRange: format == KCVPixelFormatType420YpCbCr8BiPlanarFullRange));
                    }
                }

                throw new InvalidDataException($"The format of the decoded frame is not supported ({FourCharCode((int)format)})");
            }
            finally
            {
                _ = CVPixelBufferUnlockBaseAddress(pixelBuffer, KCVPixelBufferLockReadOnly);
            }
        }
    }

    private VideoColorSpaceInit GetColorSpace(nint pixelBuffer, bool fullRange)
    {
        var configured = _config.ColorSpace;
        var matrix = configured?.Matrix ?? VideoMatrixCoefficients.Bt709;
        unsafe
        {
            uint mode;
            var value = CVBufferCopyAttachment(pixelBuffer, _symbols.YCbCrMatrixKey, &mode);
            if (value != 0)
            {
                if (CFEqual(value, _symbols.YCbCrMatrixItuR6014) != 0)
                {
                    matrix = VideoMatrixCoefficients.Smpte170m;
                }
                else if (CFEqual(value, _symbols.YCbCrMatrixItuR2020) != 0)
                {
                    matrix = VideoMatrixCoefficients.Bt2020Ncl;
                }
                else if (CFEqual(value, _symbols.YCbCrMatrixItuR7092) != 0)
                {
                    matrix = VideoMatrixCoefficients.Bt709;
                }

                CFRelease(value);
            }
        }

        return new VideoColorSpaceInit
        {
            Primaries = configured?.Primaries ?? VideoColorPrimaries.Bt709,
            Transfer = configured?.Transfer ?? VideoTransferCharacteristics.Bt709,
            Matrix = matrix,
            FullRange = fullRange,
        };
    }

    private static void Check(int status, string function)
    {
        if (status != 0)
            throw new InvalidOperationException($"{function} failed ({FourCharCode(status)})");
    }
}
