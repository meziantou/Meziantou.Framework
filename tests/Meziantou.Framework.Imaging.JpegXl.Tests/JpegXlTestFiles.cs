using System.Buffers.Binary;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// Small JPEG XL files written by the reference tools (libjxl 0.12.0, the version pinned by Meziantou.Prebuilt 3.3.0), with
/// the command that produced each of them. Their content is described by <c>jxlinfo</c> and by the input given to the
/// tool: the tests never derive an expectation from the library.
/// </summary>
internal static class JpegXlTestFiles
{
    /// <summary>The XMP packet of the files that have one (38 bytes).</summary>
    public static ReadOnlySpan<byte> XmpPacket => "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/>\n"u8;

    /// <summary>
    /// A bare codestream: 5x3, 8-bit RGB, lossless Modular. <c>cjxl rgb.ppm rgb.jxl -d 0 --num_threads=0</c>, where sample
    /// <c>i</c> of the PPM file (row by row, R then G then B) is <c>(i * 37 + 11) mod 256</c>.
    /// </summary>
    public static byte[] Rgb => Convert.FromBase64String("/woQUBBQXAgIAAEAHAFLGJOOg4OkuC58v7k/iInS8vaO449OCZkXiAeAwGdWfv3KAgKO8+CkgN2m7TZNQMBxwkkBkYqUgIBz3D+PC4zWW7n63WqpAw==");

    /// <summary>
    /// A container with one <c>jxlc</c> box: 5x3, 8-bit RGB with alpha, lossless. <c>cjxl rgba.pam rgba.jxl -d 0
    /// --container=1 --num_threads=0</c>, where sample <c>i</c> of the PAM file (R, G, B, A) is <c>(i * 37 + 11) mod 256</c>.
    /// </summary>
    public static byte[] RgbaContainer => Convert.FromBase64String(
        "AAAADEpYTCANCocKAAAAFGZ0eXBqeGwgAAAAAGp4bCAAAABpanhsY/8KEFCwoLgQCAAQAEwBSxiTjoODGUiUloAbywOt8wAABGV4rQvIA1C/5wd6Dt41+F3PD/Q0hCGiRFn9cPUwohjCEFGiEGX14d" +
        "WHDWGI1YdXHyYKUaKGMMQQIG7UIBQ3KQA=");

    /// <summary>
    /// A container with a level box (<c>jxll</c>) and one <c>jxlc</c> box: 5x3, 16-bit grayscale, lossless.
    /// <c>cjxl gray16.pgm gray16.jxl -d 0 --num_threads=0</c>, where sample <c>i</c> is <c>(i * 3701 + 11) mod 65536</c>.
    /// </summary>
    public static byte[] Gray16Container => Convert.FromBase64String("AAAADEpYTCANCocKAAAAFGZ0eXBqeGwgAAAAAGp4bCAAAAAJanhsbAoAAAA9anhsY/8KEFD8AMWFCAABAJwASxiLFQESHhh0Y/xg0l1TiE4Z6vw6ukH4S7AZ0ojOLurcrOFrNhYH");

    /// <summary>
    /// A bare codestream written by <c>jxl_from_tree</c>: a 4x4 animation at 10 ticks per second that repeats forever, of
    /// three coded frames. The first one (3 ticks) fills the image with 100; the second one has no duration: it is a layer
    /// that adds 20 to the 2x2 samples at (0, 0); the third one (5 ticks) replaces the 2x2 samples at (2, 2) with 200.
    /// </summary>
    /// <remarks>
    /// <code>
    /// Width 4  Height 4  Bitdepth 8  Animation  AnimationFPS 10 1  Duration 3  NotLast  - Set 100
    /// Width 2  Height 2  FramePos 0 0  BlendMode kAdd  Duration 0  NotLast  - Set 20
    /// FramePos 2 2  BlendMode kReplace  Duration 5  - Set 200
    /// </code>
    /// </remarks>
    public static byte[] LayeredAnimation => Convert.FromBase64String("/woYEEETAIAJCAYOCAAAHABLOChAIhEMCCYAACCAQCEAABwASygWTIRgAAgmBBAggABZEAAcAEs4KUhCIhg=");

    /// <summary>
    /// A container whose codestream is split in two <c>jxlp</c> boxes around an <c>xml </c> box (<see cref="XmpPacket"/>):
    /// the first part holds the image header only. The image is the one of <see cref="Rgb"/>.
    /// <c>cjxl rgb.ppm meta.jxl -d 0 -x xmp=x.xml --compress_boxes=0 --num_threads=0</c>.
    /// </summary>
    public static byte[] SplitCodestreamWithXmp => Convert.FromBase64String(
        "AAAADEpYTCANCocKAAAAFGZ0eXBqeGwgAAAAAGp4bCAAAAAUanhscAAAAAD/ChBQEFBcCAAAAC54bWwgPHg6eG1wbWV0YSB4bWxuczp4PSJhZG9iZTpuczptZXRhLyIvPgoAAABZanhscIAAAAEIAA" +
        "EAHAFLGJOOg4OkuC58v7k/iInS8vaO449OCZkXiAeAwGdWfv3KAgKO8+CkgN2m7TZNQMBxwkkBkYqUgIBz3D+PC4zWW7n63WqpAw==");

    /// <summary>
    /// Like <see cref="SplitCodestreamWithXmp"/> for the image of <see cref="RgbaContainer"/>, the XMP packet being
    /// compressed in a <c>brob</c> box. <c>cjxl rgba.pam rgba-meta.jxl -d 0 -x xmp=x.xml --compress_boxes=1 --num_threads=0</c>.
    /// </summary>
    public static byte[] SplitCodestreamWithCompressedXmp => Convert.FromBase64String(
        "AAAADEpYTCANCocKAAAAFGZ0eXBqeGwgAAAAAGp4bCAAAAAUanhscAAAAAD/ChBQsKC4EAAAADZicm9ieG1sIIsSgDx4OnhtcG1ldGEgeG1sbnM6eD0iYWRvYmU6bnM6bWV0YS8iLz4KAwAAAGVqeG" +
        "xwgAAAAQgAEABMAUsYk46DgxlIlJaAG8sDrfMAAARleK0LyANQv+cHeg7eNfhdzw/0NIQhokRZ/XD1MKIYwhBRohBl9eHVhw1hiNWHVx8mClGihjDEECBu1CAUNykA");

    /// <summary>
    /// A bare codestream written by <c>jxl_from_tree</c>: 3x2, 12-bit RGB with alpha, every sample equal to 7, and the
    /// orientation 6 (rotated 90 degrees clockwise for display).
    /// <c>Width 3  Height 2  Bitdepth 12  Orientation 6  Alpha  - Set 7</c>.
    /// </summary>
    public static byte[] Oriented12Bit => Convert.FromBase64String("/woIQAsKBCYIGBAAGABLKBRIIxg=");

    /// <summary>
    /// The image of <see cref="Rgb"/>, tagged with the color space of Adobe RGB (1998): custom primaries, the D65 white
    /// point and a power function. <c>cjxl rgb.ppm adobe.jxl -d 0 -x "color_space=RGB_D65_0.64;0.33;0.21;0.71;0.15;0.06_Rel_g0.4547" --num_threads=0</c>.
    /// </summary>
    public static byte[] CustomPrimariesAndGamma => Convert.FromBase64String(
        "/woQUBCQIADiBCIhQNEsuGoBPkmAqRM3rCgCCAABABwBSxiTjoODpLgufL+5P4iJ0vL2juOPTgmZF4gHgMBnVn79ygICjvPgpIDdpu02TUDAccJJAZGKlICAc9w/jwuM1lu5+t1qqQM=");

    /// <summary>
    /// 5x3, 8-bit grayscale, lossless, with a custom white point (x = 0.34, y = 0.35), a power function of exponent 0.5 and
    /// the perceptual rendering intent. <c>cjxl gray.pgm gamma-gray.jxl -d 0 -x "color_space=Gra_0.34;0.35_Per_g0.5" --num_threads=0</c>,
    /// where sample <c>i</c> of the PGM file is <c>(i * 37 + 11) mod 256</c>.
    /// </summary>
    public static byte[] GrayCustomWhitePointAndGamma => Convert.FromBase64String("/woQUBAkBASmwFwVaIkJAggAAQCAAEsYixVSXBd0YyG9GJLMJoJwECcihJBl+oTqW10uU28A");

    /// <summary>
    /// The image of <see cref="Rgb"/>, tagged with the P3 primaries, the white point E, the transfer function of BT.709 and
    /// the saturation rendering intent (as <c>jxlinfo</c> reports them).
    /// <c>cjxl rgb.ppm e.jxl -d 0 -x "color_space=RGB_0.3333;0.3333_DCI_Sat_709" --num_threads=0</c>.
    /// </summary>
    public static byte[] WhitePointE => Convert.FromBase64String("/woQUBAgmhIICAABABwBSxiTjoODpLgufL+5P4iJ0vL2juOPTgmZF4gHgMBnVn79ygICjvPgpIDdpu02TUDAccJJAZGKlICAc9w/jwuM1lu5+t1qqQM=");

    /// <summary>
    /// The image of <see cref="Rgb"/>, tagged with the Rec. 2100 primaries, the white point E and the PQ transfer function
    /// (as <c>jxlinfo</c> reports them). <c>cjxl rgb.ppm pq.jxl -d 0 -x "color_space=RGB_0.3333;0.3333_202_Rel_PeQ" --num_threads=0</c>.
    /// </summary>
    public static byte[] PqWithWhitePointE => Convert.FromBase64String("/woQUAEEiB494nAAAAAACAgAAQAcAUsYk46Dg6S4Lny/uT+IidLy9o7jj04JmReIB4DAZ1Z+/coCAo7z4KSA3abtNk1AwHHCSQGRipSAgHPcP48LjNZbufrdaqkD");

    /// <summary>
    /// A bare codestream of cjxl 0.13.0: 16x8, 8-bit grayscale, lossy, tagged with the HLG transfer function for a display of
    /// 1,000 nits. <c>cjxl gray.pgm hlg.jxl -d 0.5 -x color_space=Gra_D65_Rel_HLG --intensity_target=1000</c>, where the sample
    /// (x, y) of the PGM file is <c>min(255, x * 16 + y * 3)</c>.
    /// </summary>
    public static byte[] GrayHlg => Convert.FromBase64String("/wrBBZCUgUCPAQAAACAAEwgACAF3P8hdwthsLwwSEg4Z48LDbgb9FIQDFYFKEmsQdbG5/espkSQKhPY735rTyDy6ASlO3/3fBy8snfubQUlnTVUBEgU=");

    /// <summary>The samples of <see cref="GrayHlg"/> that djxl 0.13.0 decodes.</summary>
    public static byte[] GrayHlgSamples => Convert.FromBase64String("ABEgMEFPYG+AkKCwwNDh8AAUIjNDUmNyg5Sjs8PT4/IJFyY2RlVndoWXprXG1ub1CxkpOUlZanmHmqm4ydnp+QwcLDxMW218i52svMzc7PwPHi9AT15wf4+fr8DP3+/+EiIzQ1Jic4KSorPD0uLy/xUkNkZVZHWElaW2xdXm9P8=");

    /// <summary>
    /// The image of <see cref="GrayHlg"/>, tagged with the white point of DCI-P3 and the sRGB transfer function.
    /// <c>cjxl gray.pgm dci.jxl -d 0.5 -x color_space=Gra_DCI_Rel_SRG</c>.
    /// </summary>
    public static byte[] GrayDciWhitePoint => Convert.FromBase64String("/wrBQZLJjQATCADQAHc/yF3C2GwvDBISDhnjwoNvhsUBAAdqApUkFiDydtsjAoYCqHXznyJ6AiDss9cS6Z4UQAA=");

    /// <summary>The samples of <see cref="GrayDciWhitePoint"/> that djxl 0.13.0 (<c>--color_space=Gra_DCI_Rel_SRG</c>) and jxl-oxide 0.12.6 decode.</summary>
    public static byte[] GrayDciWhitePointSamples => Convert.FromBase64String("ABAhMEBQYXCBkKGwwM/h8QISIzJDUmNyg5Kjs8LS5PQFFiY2RlZndoaVprbG1ef3CRkpOUlZanmJmKm5ydnq+gwbLDxMXG17jJusvMzc7PwPHi8/T19wfo+er7/Q3+/+EyIyQlNic4KTorPD0+Ly/xUkNUVVZXWElqW1xdbk9P8=");

    /// <summary>
    /// A bare codestream of cjxl 0.13.0: 1500x900, 8-bit RGB, lossy, every pixel being (120, 130, 90), with the noise of a
    /// photograph that the decoder synthesizes. <c>cjxl flat.ppm flat.jxl -d 1 --photon_noise_iso=6400</c>.
    /// </summary>
    public static byte[] FlatImageWithNoise => Convert.FromBase64String(
        "/woaHGi7gITiQhAwgSgA4ABObAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAHJHDAAQcgkEACtZ8gAIiGQmWmMOZK+am+/3q6q3pDVdWQtDinpiRpakqSJA1Ji3NqSpKmpiRJUo" +
        "mSlUmQIOGeJYBzZeEDAgWQ9TnFvsFHePzo9PlD8AQEGGLyiWbzogeNI4WPh13DMcDfAs4ToDkSMW2lmXnu9HAqPzAGALKQfeYsJoE1iBuDNgbH7sagjcHTAkoOAIDAgHbwNHxVBWRkgoB/ORmmmmPd" +
        "t8Tt/eprAKRTHB1ExF3fGhBJIgVRN5qt734FlJUv/tkcOOh0ensBAKDPTp8dgUAgAAAABYAAQ5MgQSKfE6j/cxIDhMENAZAkSZIkSZIkSZMkSZIkSZIkSZMkSZIkSZIkSZMkSZIkSZIkSZMkSZIkSZ" +
        "IkSZMkSZIkSZIkSZMkSZIkSZIkSZMkSZIkSZIkSZMkSZIkSZIkSZMkSZIkSZIkSZMkSZIkSZIkSZMkSZIkSZIkSZMkSZIkSZIkSZMkSZIkSZIkSSMYDYFA0YL/ud3tB0IAtz44CLmtkyDx/gbgAABQ" +
        "Aw==");

    /// <summary>
    /// A bare codestream of cjxl 0.13.0: 1x512, 8-bit RGB, lossless with the squeeze transform, whose first step leaves empty
    /// chroma channels of 0x512 samples. <c>cjxl column.ppm column.jxl -d 0 -R 1 --num_threads=0</c>, where the pixel <c>y</c>
    /// is <c>((y * 37 + 11) mod 256, (y * 5) mod 256, (y * y) / 1024)</c>.
    /// </summary>
    public static byte[] SqueezedColumn => Convert.FromBase64String(
        "/wr4DwCAgOJCCAIBAJALAAAAJDwCKQAQCQJMC1HEiyvxTrWB0HZj8JV2ldgWg8mIjUIBIDJ6bVcfwGra9dBaZejUGaF8mYzTQWZfKDZUUWMs2qaKAFsSESLxlKAForUXnIGoDqhhdhnnOj0FYH39Yl" +
        "JsKA/GOnmsOXfSiAeMSOtcF/R1VH5CQkDLgMLN8vK1QXG55wHEkLzOJxRBBzDIPM3F0CMlCDBWOGFjIARweAZhWWCDA76dBTgAxVo6+Wx4+EwJXUK2eEda6+B9lZYd3rUwf2Tg6K8r9ho+O2seM6Fx" +
        "VdL/TqIUPLG91DotXziJHBxwhynQYwTpZUGPBaPlQBl7UDUCsgt8QVBzdG3lgfjRDXKAzFoPC9YIIRhFfZBI0gXzzyLsv0Yv3iDNUu5wR0OqY3NbBUvQQrQLTeuSpeKyhhNs0CB0d2kHWoPf37x0pu" +
        "cq1AmH7uCeZjFrV5U5ujgAq3P6oOBWjyaexkkfuso0w4sLz34dXbNunRA7Jom4JsMddtk0CX85rPJEeZFJIrPY7Kq3pk6zhHlZFC4Ye4YZFIUXL5atX8qgl8ph+AdlrYC2yipRWUvDiSmiY7h6bSW4" +
        "ZCXU5iJOGeG7zcXySxqSjBjFrJ5EwrnyQSt55cjblMo+lwDh8GH/BKBW8tZWx7eEiKuWQKNV5q7tBKAj6FPKNPnc2r6WWe4jab4m0WxVVTc+WU//QM9+QfPrLRL4fkEcf3mniZeesw8V8v+eg3xJMZ" +
        "7mfv/pJdlvczw6CuQ5t0/JbnvJc8B97aNPLKQmNm+k5CaJA4AQJVsfwsAsJLFq5VS7VNwJMobAQiyyHC4Eg4y35Np/RuSGYClnRErg1qG3x5s6BtfkuP9kutqVaUbog7sOEkg68IHpTRyCC1saNUwl" +
        "RVvFUrI7jB21xmRbaemY6DCVbMumqo1Bn6VllzTrGIKWWLtiHlZhck69WWLuazOOmrglTzqFGcytOSBWx9+gYT77yDkSuWHoixYN92sO2pgyHqyqDQYiQYBpIRL4MewYhBgbw2jH4CvhOhK5MZgTRj" +
        "QALMwBgM+YQWoch4RQLldkpDYDTCK6B8TW9c3Sa7IRPMiT40DdziQNkvHuljdzH6Y7lKNUuGaTLSRbmuTMVQ8uq/mHtCEKzvQIlbmmivbMrtmCLLZ/vxOmIcGYwG0jayFZWc5zoAfjMbLG5vS2ZiD6" +
        "03ULErAiQYBpIcCHAcYgxNgYRjsGXwlD1wenDMCiCCC9KqRGeiaT0R82bAnRgE1M8hJhIwh+rMQetRApe9jIVxLb5myQ1bD1yLOYrycWm0f0iJQguwyfNCdHMcOaGURaLaDErvh8JtEecDgxmFQGFj" +
        "tjU2chcdUDv1028X4n41mwl5Opk0Tuh9IaqzbXJLaxRqg5AQ==");

    /// <summary>
    /// A bare codestream written by <c>jxl_from_tree</c>: a 4x4 still image of two coded frames. The first one fills the
    /// image with 100 and is not shown; the second one, of 6x6 samples at (-1, -1), adds 20 to it: <c>djxl</c> gives 120
    /// for every sample.
    /// </summary>
    /// <remarks>
    /// <code>
    /// Width 4  Height 4  Bitdepth 8  NotLast  - Set 100
    /// Width 6  Height 6  FramePos -1 -1  BlendMode kAdd  - Set 20
    /// </code>
    /// </remarks>
    public static byte[] FrameLargerThanTheImage => Convert.FromBase64String("/woYEAAJCAYCABwASzgoQCIRDAgmAQRggEEFABwASygWTIRgAA==");

    /// <summary>
    /// A container: 2x2, RGB of 32-bit floating-point samples, lossless, in sRGB. <c>cjxl float.pfm float.jxl -d 0 --num_threads=0</c>,
    /// where the PFM file holds, row by row from the top, (0, 0.5, 1), (-0.25, 2.5, 0.001), (100, -3, 0.75) and (1, 1, 1):
    /// <c>djxl</c> returns these numbers.
    /// </summary>
    public static byte[] Float32 => Convert.FromBase64String(
        "AAAADEpYTCANCocKAAAAFGZ0eXBqeGwgAAAAAGp4bCAAAAAJanhsbAoAAABPanhsY/8KCBByAMWFCAABAOQASxiLFcICsHEDAAD4qYn///8CAQC0TdItwi0AAADwCwCAyv8X4T7A8UU9AAAA/0O2izMUAhKOyeIM");

    /// <summary>
    /// A bare codestream written by <c>jxl_from_tree</c>: 3x2, RGB of half-precision samples (16 bits, 5 of exponent). The
    /// samples are the bits of the numbers: <c>djxl</c> returns 1, 5, 5 on the first row and -1, -1, 2^-24 on the second one.
    /// </summary>
    /// <remarks>
    /// <code>
    /// Width 3  Height 2  Bitdepth 16  FloatExpBits 5
    /// if y > 0 (if x > 1 - Set 1 - Set 48128) (if x > 0 - Set 17664 - Set 15360)
    /// </code>
    /// </remarks>
    public static byte[] HalfFloat => Convert.FromBase64String("/woIQEaQCAYBAFgAS0iBzJsCQH8qURDwAHhwAAoYAI4EAw==");

    /// <summary>
    /// A bare codestream written by <c>jxl_from_tree</c>: 3x2, 24-bit RGB; every row holds 1, 8388609 and 16777215 (the
    /// largest sample). <c>Width 3  Height 2  Bitdepth 24  if x > 1 (- Set 16777215) (if x > 0 - Set 8388609 - Set 1)</c>.
    /// </summary>
    public static byte[] Integer24Bit => Convert.FromBase64String("/woIQHxBAggGAQBIAEtI2UCMfIT7//8zcAEAAAgSDA==");

    /// <summary>A bare codestream written by <c>jxl_from_tree</c>: 3x2, 25-bit RGB. <c>Width 3  Height 2  Bitdepth 25  - Set 7</c>.</summary>
    public static byte[] Integer25Bit => Convert.FromBase64String("/woIQIxBAggGAQAYAEsoFEgjGA==");

    /// <summary>
    /// A container: 3x2, 8-bit CMYK with alpha, lossless, without ICC profile. <c>cjxl cmyka.pam cmyka.jxl -d 0 --num_threads=0</c>,
    /// where the PAM file has the tuple types <c>RGB</c>, <c>Black</c> and <c>Alpha</c>; its samples, in the convention of
    /// JPEG XL where 255 is no ink, are (C, M, Y, K, A) = (255, 255, 255, 255, 255), (0, 255, 255, 255, 128),
    /// (255, 0, 255, 255, 255), (255, 255, 0, 255, 0), (255, 255, 255, 0, 255) and (245, 195, 135, 55, 200).
    /// </summary>
    public static byte[] CmykWithAlpha => Convert.FromBase64String(
        "AAAADEpYTCANCocKAAAAFGZ0eXBqeGwgAAAAAGp4bCAAAAAJanhsbAoAAABLanhsY/8KCEBQoACC4kIIAAABAMgASxiLFcIRuDOwugtMADAA8L85pP/BSL6zgU+ytTYo+mGj/zbgEBHRy3Gr9PlEb9WrpgY=");

    /// <summary>
    /// A bare codestream: 8x8 sRGB with 300 extra channels, all 8-bit alpha channels, more than the 256 of level 10. No
    /// reference tool writes it: <c>JpegXlDecoderTests.FramesAreBlendedWithManyExtraChannels</c> assembles it bit by
    /// bit. A red frame (200, 0, 0) is kept as a reference, then a blue frame (0, 0, 200) is blended over it with the second
    /// alpha channel, 64. <c>djxl 0.13.0</c> decodes it to (150, 0, 50) with the first alpha channel, 255.
    /// </summary>
    public static byte[] ManyExtraChannels => Convert.FromBase64String(
        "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");

    /// <summary>Wraps a bare codestream in a container, in <c>jxlp</c> boxes that end at the given offsets of the codestream.</summary>
    /// <param name="codestream">The codestream.</param>
    /// <param name="splits">The offsets where a part ends, in increasing order; a last part holds the rest.</param>
    /// <returns>The container.</returns>
    public static byte[] WrapInParts(ReadOnlySpan<byte> codestream, params int[] splits)
    {
        using var stream = new MemoryStream();
        stream.Write(ContainerStart);
        var start = 0;
        for (var i = 0; i <= splits.Length; i++)
        {
            var end = i < splits.Length ? splits[i] : codestream.Length;
            var index = (uint)i | (i == splits.Length ? 0x80000000 : 0);
            Span<byte> payload = new byte[4 + end - start];
            BinaryPrimitives.WriteUInt32BigEndian(payload, index);
            codestream[start..end].CopyTo(payload[4..]);
            stream.Write(Box("jxlp", payload));
            start = end;
        }

        return stream.ToArray();
    }

    /// <summary>Gets the signature box and the file type box that start every container.</summary>
    public static byte[] ContainerStart => [0x00, 0x00, 0x00, 0x0C, 0x4A, 0x58, 0x4C, 0x20, 0x0D, 0x0A, 0x87, 0x0A, .. Box("ftyp", "jxl \0\0\0\0jxl "u8)];

    /// <summary>Builds a box: its size, its type and its payload.</summary>
    public static byte[] Box(string type, ReadOnlySpan<byte> payload)
    {
        var box = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
        System.Text.Encoding.ASCII.GetBytes(type, box.AsSpan(4));
        payload.CopyTo(box.AsSpan(8));
        return box;
    }
}
