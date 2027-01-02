using Meziantou.Framework.Imaging.TestHarness.Golden;

namespace Meziantou.Framework.Imaging.Tests.Conformance;

/// <summary>
/// Where the defect of each error fixture lies: before the first pixel payload (detected by a header identification and
/// by every load), in the container structure after it (detected by a full scan and by loads), or inside the compressed
/// pixel data of a valid container (detected only by pixel decoding: a full scan succeeds). Every error fixture must be
/// classified here, so that adding one forces an explicit decision.
/// </summary>
internal static class ErrorFixtureStages
{
    private static readonly HashSet<string> HeaderDefects = new(StringComparer.Ordinal)
    {
        // PSD: the file header, the color mode data, the image resources and the layer and mask information
        "invalid/psd/57-channels",
        "invalid/psd/bitmap-depth-8",
        "invalid/psd/cmyk32",
        "invalid/psd/depth-4",
        "invalid/psd/fewer-channels-than-colors",
        "invalid/psd/indexed-color-table-length",
        "invalid/psd/lab16",
        "invalid/psd/layer-info-past-section",
        "invalid/psd/mode-5",
        "invalid/psd/multichannel",
        "invalid/psd/psd-width-30001",
        "invalid/psd/reserved-bytes",
        "invalid/psd/resource-past-section",
        "invalid/psd/resource-signature",
        "invalid/psd/tagged-block-signature",
        "invalid/psd/truncated-header",
        "invalid/psd/truncated-resources",
        "invalid/psd/version-3",
        "invalid/psd/zero-channels",
        "invalid/psd/zero-width",
        "limit/psd/frame-pixels-over-limit",
        "limit/psd/height-over-limit",
        "limit/psd/metadata-bytes-over-limit",
        "limit/psd/width-over-limit",

        // DNG: the tags of IFD 0 and of the raw IFD, the opcode lists and the camera profile, resolved by an identification
        "invalid/dng/active-area-outside",
        "invalid/dng/backward-version",
        "invalid/dng/cfa-layout-staggered",
        "invalid/dng/cfa-pattern-color-unlisted",
        "invalid/dng/color-matrix-singular",
        "invalid/dng/default-crop-outside",
        "invalid/dng/default-scale",
        "invalid/dng/dng-version-zero",
        "invalid/dng/missing-cfa-pattern",
        "invalid/dng/opcode-list-truncated",
        "invalid/dng/required-opcode",
        "invalid/dng/signed-samples",
        "invalid/dng/third-illuminant",
        "invalid/dng/truncated-samples",
        "invalid/dng/white-below-black",
        "limit/dng/frame-pixels-over-limit",
        "limit/dng/metadata-bytes-over-limit",

        // JPEG XR: the directory and the headers of the codestream
        "invalid/jxr/bands-4",
        "invalid/jxr/bit-depth-5",
        "invalid/jxr/cmyk-alpha",
        "invalid/jxr/codestream-signature",
        "invalid/jxr/codestream-subversion-2",
        "invalid/jxr/codestream-version-2",
        "invalid/jxr/color-format-9",
        "invalid/jxr/no-image-byte-count",
        "invalid/jxr/no-image-offset",
        "invalid/jxr/no-index-table",
        "invalid/jxr/no-pixel-format",
        "invalid/jxr/overlap-3",
        "invalid/jxr/pixel-format-mismatch",
        "invalid/jxr/three-channels",
        "invalid/jxr/tile-stretching",
        "invalid/jxr/tiles-wider-than-image",
        "invalid/jxr/truncated-samples",
        "limit/jxr/frame-pixels-over-limit",
        "limit/jxr/height-over-limit",
        "limit/jxr/metadata-bytes-over-limit",
        "limit/jxr/width-over-limit",

        // DDS: the headers (DDS_HEADER, DDS_PIXELFORMAT, DDS_HEADER_DXT10), and the pixel formats the library rejects
        "invalid/dds/alpha-mode-invalid",
        "invalid/dds/array-size-zero",
        "invalid/dds/bc6h-typeless",
        "invalid/dds/bit-count",
        "invalid/dds/cube-and-volume",
        "invalid/dds/cube-no-face",
        "invalid/dds/cube-not-square",
        "invalid/dds/depth-d24-s8",
        "invalid/dds/dimension-invalid",
        "invalid/dds/dxgi-unknown",
        "invalid/dds/dxt2",
        "invalid/dds/dxt4",
        "invalid/dds/fourcc-q16w16v16u16",
        "invalid/dds/fourcc-unknown",
        "invalid/dds/header-size",
        "invalid/dds/height-zero",
        "invalid/dds/legacy-yuv",
        "invalid/dds/linear-size-wrong",
        "invalid/dds/mask-not-contiguous",
        "invalid/dds/mask-outside-pixel",
        "invalid/dds/mask-overlap",
        "invalid/dds/masks-zero",
        "invalid/dds/no-pixel-format",
        "invalid/dds/pitch-wrong",
        "invalid/dds/pixel-format-size",
        "invalid/dds/premultiplied-alpha",
        "invalid/dds/texture-1d-height",
        "invalid/dds/too-many-mips",
        "invalid/dds/truncated-dx10-header",
        "invalid/dds/truncated-header",
        "invalid/dds/typeless-r32g32b32a32",
        "invalid/dds/uint-r8g8b8a8",
        "invalid/dds/video-nv12",
        "invalid/dds/volume-array",
        "invalid/dds/volume-depth-zero",
        "invalid/dds/width-zero",
        "invalid/dds/yuy2",
        "limit/dds/frame-pixels-over-limit",
        "limit/dds/width-over-limit",

        // DPX: the generic headers and the first image element structure
        "invalid/dpx/bit-depth-7",
        "invalid/dpx/cbycr-float",
        "invalid/dpx/cbycry-odd-width",
        "invalid/dpx/data-in-generic-header",
        "invalid/dpx/data-sign-2",
        "invalid/dpx/descriptor-depth",
        "invalid/dpx/descriptor-user-defined",
        "invalid/dpx/encrypted",
        "invalid/dpx/nine-elements",
        "invalid/dpx/no-element",
        "invalid/dpx/orientation-8",
        "invalid/dpx/packing-3",
        "invalid/dpx/run-length",
        "invalid/dpx/signed",
        "invalid/dpx/truncated-header",
        "invalid/dpx/zero-width",
        "limit/dpx/frame-pixels-over-limit",
        "limit/dpx/width-over-limit",

        // Cineon: the generic section
        "invalid/cin/bit-fields",
        "invalid/cin/bits-32",
        "invalid/cin/cell-smaller-than-sample",
        "invalid/cin/channel-sizes",
        "invalid/cin/line-interleave",
        "invalid/cin/no-channel",
        "invalid/cin/orientation-9",
        "invalid/cin/signed",
        "invalid/cin/truncated-header",
        "invalid/cin/two-channels",

        // Radiance HDR: the information header and the resolution string
        "invalid/hdr/format-other",
        "invalid/hdr/resolution-lowercase",
        "invalid/hdr/resolution-one-axis",
        "invalid/hdr/resolution-same-axis",
        "invalid/hdr/resolution-zero",
        "invalid/hdr/truncated-header",
        "invalid/hdr/truncated-resolution",
        "invalid/hdr/two-formats",
        "limit/hdr/frame-pixels-over-limit",
        "limit/hdr/metadata-bytes-over-limit",

        "invalid/jxl/codestream-signature",
        "invalid/jxl/container-box-size",
        "invalid/jxl/container-parts-out-of-order",
        "invalid/jxl/container-without-codestream",
        "invalid/jxl/integer-25-bit",
        "invalid/jxl/pq-white-point-e",
        "invalid/jxl/xyb-icc",
        "limit/jxl/width-over-limit",
        "limit/jxl/height-over-limit",
        "limit/jxl/frame-pixels-over-limit",
        "limit/jxl/metadata-bytes-over-limit",

        // JPEG 2000: the boxes that precede the codestream of a file, and the main header of the codestream
        "invalid/jp2/file-box-length",
        "invalid/jp2/file-header-size",
        "invalid/jp2/file-no-codestream",
        "invalid/jp2/file-no-color",
        "invalid/jp2/file-no-header",
        "invalid/jp2/five-components",
        "invalid/jp2/header-no-cod",
        "invalid/jp2/header-no-qcd",
        "invalid/jp2/ht-mixed",
        "invalid/jp2/motion-jpeg-2000",
        "invalid/jp2/part-2-extensions",
        "invalid/jp2/premultiplied-opacity",
        "invalid/jp2/siz-image-offset",
        "invalid/jp2/siz-no-component",
        "invalid/jp2/siz-zero-tile-width",
        "invalid/jp2/subsampled-first-component",
        "invalid/jp2/two-opacities",
        "limit/jp2/width-over-limit",
        "limit/jp2/height-over-limit",
        "limit/jp2/frame-pixels-over-limit",
        "limit/jp2/metadata-bytes-over-limit",
        "invalid/png/apng-default-fctl-partial",
        "invalid/png/apng-fdat-before-idat",
        "invalid/png/apng-invalid-dispose-op",
        "invalid/png/apng-num-plays-overflow",
        "invalid/png/apng-zero-frames",
        "invalid/png/bad-ihdr-crc",
        "invalid/png/chunk-length-overflow",
        "invalid/png/ihdr-not-first",
        "invalid/png/illegal-bit-depth",
        "invalid/png/unknown-critical-chunk",
        "invalid/gif/plain-text-extension",
        "invalid/gif/empty-logical-screen",
        "invalid/gif/graphic-control-wrong-size",
        "invalid/gif/no-image",
        "invalid/jpeg/non-integral-sampling",
        "invalid/jpeg/precision-16",
        "limit/jpeg/frame-pixels-excessive",
        "limit/png/frame-pixels-over-limit",
        "limit/png/width-over-limit",
        "limit/png/ztxt-over-metadata-limit",

        // WebP: the RIFF chunks up to the first image chunk (VP8X, ICCP, ANIM, the first ANMF header) and the bitstream
        // header (VP8L signature/version/size, VP8 frame tag, start code and first partition size)
        "invalid/webp/anim-missing-anim-chunk",
        "invalid/webp/chunk-size-exceeds-riff",
        "invalid/webp/extended-canvas-mismatch",
        "invalid/webp/extended-missing-image",
        "invalid/webp/lossless-bad-signature",
        "invalid/webp/lossless-bad-version",
        "invalid/webp/lossy-bad-start-code",
        "invalid/webp/lossy-first-partition-overflow",
        "invalid/webp/lossy-interframe",
        "limit/webp/lossless-metadata-over-limit",
        "limit/webp/lossless-width-over-limit",
        "limit/webp/lossy-frame-pixels-over-limit",
        // QOI: the 14-byte header (magic, dimensions, channels, colorspace)
        "invalid/qoi/channels-5",
        "invalid/qoi/colorspace-2",
        "invalid/qoi/truncated-header",
        "invalid/qoi/zero-height",
        "invalid/qoi/zero-width",
        "limit/qoi/frame-pixels-over-limit",
        "limit/qoi/width-beyond-int32",
        "limit/qoi/width-over-limit",

        // BMP: the file header, the Windows or OS/2 DIB header (its compression must agree with its bit count and row
        // order) and the masks that follow a 40-byte BI_BITFIELDS header, all read before the palette and the pixel data
        "invalid/bmp/bit-count-7",
        "invalid/bmp/embedded-png",
        "invalid/bmp/non-contiguous-mask",
        "invalid/bmp/os2-core-bit-count-16",
        "invalid/bmp/os2-core-offset-inside-palette",
        "invalid/bmp/os2-huffman-1d",
        "invalid/bmp/overlapping-masks",
        "invalid/bmp/pixel-offset-too-small",
        "invalid/bmp/planes-2",
        "invalid/bmp/rle8-bit-count-4",
        "invalid/bmp/rle8-top-down",
        "invalid/bmp/truncated-header",
        "invalid/bmp/undefined-compression",
        "invalid/bmp/zero-green-mask",
        "invalid/bmp/zero-height",
        "invalid/bmp/zero-width",
        "limit/bmp/frame-pixels-over-limit",
        "limit/bmp/width-over-limit",

        // TGA: the 18-byte header (the only part a header identification reads)
        "limit/tga/width-over-limit",

        // PNM: the magic number and the header tokens or PAM header lines up to ENDHDR
        "invalid/pnm/header-too-long",
        "invalid/pnm/maxval-65536",
        "invalid/pnm/maxval-zero",
        "invalid/pnm/pam-depth-mismatch",
        "invalid/pnm/pam-duplicate-width",
        "invalid/pnm/pam-missing-endhdr",
        "invalid/pnm/pam-tuple-cmyk",
        "invalid/pnm/pam-unknown-keyword",
        "invalid/pnm/zero-width",
        "limit/pnm/width-over-limit",

        // AVIF: the file type box and the box that describes the image (the meta box: primary item, item properties,
        // references; or the moov box of an image sequence: tracks, edit lists, sample tables), which is parsed before any
        // item data or sample is read. The colr box is one of the item properties: matrix coefficients that are not
        // supported are known there
        "invalid/avif/a1op-on-grid",
        "invalid/avif/alpha-different-size",
        "invalid/avif/box-size-too-small",
        "invalid/avif/child-box-exceeds-parent",
        "invalid/avif/clap-fractional",
        "invalid/avif/derived-loop",
        "invalid/avif/grid-derived-tiles-differ",
        "invalid/avif/iovl-alpha-plane",
        "invalid/avif/iovl-depth",
        "invalid/avif/iovl-layers-color-spaces",
        "invalid/avif/iovl-layers-icc-profiles",
        "invalid/avif/essential-unknown-property",
        "invalid/avif/ftyp-without-avif-brand",
        "invalid/avif/grid-tile-transform-differs",
        "invalid/avif/iden-alpha-untransformed",
        "invalid/avif/iden-depth",
        "invalid/avif/iden-loop",
        "invalid/avif/iden-missing-input",
        "invalid/avif/iden-size-mismatch",
        "invalid/avif/iden-two-inputs",
        "invalid/avif/grid-tiles-differ",
        "invalid/avif/lsel-on-grid",
        "invalid/avif/lsel-out-of-range",
        "invalid/avif/matrix-chromaticity-unspecified-primaries",
        "invalid/avif/matrix-ictcp-sdr-transfer",
        "invalid/avif/matrix-reserved",
        "invalid/avif/missing-av1c",
        "invalid/avif/missing-ftyp",
        "invalid/avif/missing-ispe",
        "invalid/avif/missing-pitm",
        "invalid/avif/missing-primary-item",
        "invalid/avif/sequence-alpha-edit-differs",
        "invalid/avif/sequence-edit-dwell",
        "invalid/avif/sequence-edit-empty",
        "invalid/avif/sequence-edit-negative-media-time",
        "invalid/avif/sequence-edit-rate",
        "invalid/avif/sequence-edit-shows-nothing",
        "invalid/avif/sequence-edits-out-of-order",
        "invalid/avif/sequence-edits-overlap",
        "invalid/avif/sequence-fragment-before-moov",
        "invalid/avif/sequence-fragmented-edit-list",
        "invalid/avif/sequence-matrix-constant-luminance-unspecified-transfer",
        "invalid/avif/sequence-missing-chunk-offsets",
        "invalid/avif/sequence-no-av1-track",
        "invalid/avif/truncated-meta",
        "limit/avif/frame-pixels-over-limit",
        "limit/avif/height-over-limit",
        "limit/avif/icc-over-metadata-limit",
        "limit/avif/width-over-limit",
        // HEIC: as for AVIF, the file type box and the box that describes the image. The configuration record of an HEVC
        // image is one of its item properties (or a box of the sample entry of a track): its version, the size of the
        // lengths of its NAL units, its sample format and its own length are known there, and so is the type of the coded
        // item, the brands that go with it, and a clean aperture on the tile of a grid
        "invalid/heic/alpha-different-size",
        "invalid/heic/bitstream-unequal-bit-depths",
        "invalid/heic/child-box-exceeds-parent",
        "invalid/heic/clap-fractional",
        "invalid/heic/derived-iden",
        "invalid/heic/derived-iovl",
        "invalid/heic/essential-unknown-property",
        "invalid/heic/ftyp-without-heic-brand",
        "invalid/heic/grid-missing-tile",
        "invalid/heic/grid-tile-clap",
        "invalid/heic/grid-tiles-differ",
        "invalid/heic/hvcc-length-size-reserved",
        "invalid/heic/hvcc-truncated",
        "invalid/heic/hvcc-version",
        "invalid/heic/item-av01",
        "invalid/heic/item-lhv1",
        "invalid/heic/layer-selector",
        "invalid/heic/matrix-ictcp-sdr-transfer",
        "invalid/heic/missing-ftyp",
        "invalid/heic/missing-hvcc",
        "invalid/heic/missing-ispe",
        "invalid/heic/missing-pitm",
        "invalid/heic/sequence-edit-list-offset",
        "invalid/heic/sequence-fragmented",
        "invalid/heic/sequence-missing-chunk-offsets",
        "invalid/heic/sequence-no-hevc-track",
        "invalid/heic/truncated-meta",
        "limit/heic/clap-picture-over-limit",
        "limit/heic/frame-pixels-over-limit",
        "limit/heic/height-over-limit",
        "limit/heic/icc-over-metadata-limit",
        "limit/heic/width-over-limit",

        // OpenEXR: the header, validated whole before the offset table
        "invalid/exr/compression-lj2k",
        "invalid/exr/data-window-outside",
        "invalid/exr/deep-layers-zips",
        "invalid/exr/deep-scanline-none",
        "invalid/exr/deep-scanline-rle",
        "invalid/exr/deep-scanline-zips",
        "invalid/exr/deep-scanline-zstd",
        "invalid/exr/deep-tiles-rle",
        "invalid/exr/deep-tiles-zstd",
        "invalid/exr/deep-without-alpha",
        "invalid/exr/extra-channel",
        "invalid/exr/htj2k256-float",
        "invalid/exr/htj2k256-layer",
        "invalid/exr/htj2k256-subsampled-layer",
        "invalid/exr/htj2k32-layer",
        "invalid/exr/htj2k32-uint",
        "invalid/exr/layer-channels",
        "invalid/exr/luminance-chroma",
        "invalid/exr/missing-channels",
        "invalid/exr/multipart-render-passes",
        "invalid/exr/multipart-stereo",
        "invalid/exr/openexr-images-t02",
        "invalid/exr/openexr-images-t09",
        "invalid/exr/openexr-images-t13",
        "invalid/exr/overscan-layers-b44",
        "invalid/exr/overscan-layers-b44a",
        "invalid/exr/overscan-layers-dwaa",
        "invalid/exr/overscan-layers-dwab",
        "invalid/exr/overscan-layers-none",
        "invalid/exr/overscan-layers-piz",
        "invalid/exr/overscan-layers-pxr24",
        "invalid/exr/overscan-layers-rle",
        "invalid/exr/overscan-layers-zip",
        "invalid/exr/overscan-layers-zips",
        "invalid/exr/overscan-layers-zstd",
        "invalid/exr/subsampled-extra-channel",
        "invalid/exr/tiles-layers-overscan",
        "invalid/exr/tiles-mipmap-layers",
        "limit/exr/frame-pixels-over-limit",
        "limit/exr/metadata-bytes-over-limit",
    };

    private static readonly HashSet<string> StructureDefects = new(StringComparer.Ordinal)
    {
        // PSD: the image data (a full scan decompresses the PackBits rows)
        "invalid/psd/compression-4",
        "invalid/psd/rle-literal-past-length",
        "invalid/psd/rle-row-too-long",
        "invalid/psd/rle-row-too-short",
        "invalid/psd/rle-run-without-byte",
        "invalid/psd/truncated-counts",
        "invalid/psd/truncated-image-data",
        // DDS: the data of the surfaces
        "invalid/dds/truncated-block-data",
        "invalid/dds/truncated-data",

        // DPX and Cineon: the lines, read by a full scan
        "invalid/dpx/truncated-data",
        "invalid/cin/truncated-data",

        // Radiance HDR: the scanlines, read by a full scan
        "invalid/hdr/old-rle-repetition-first",
        "invalid/hdr/old-rle-repetition-past-end",
        "invalid/hdr/rle-code-zero",
        "invalid/hdr/rle-length",
        "invalid/hdr/rle-literal-past-end",
        "invalid/hdr/rle-run-past-end",
        "invalid/hdr/truncated-scanline",
        "invalid/hdr/truncated-scanlines",

        // JPEG 2000: the chain of the tile-parts, the end of the codestream and the boxes that follow it
        "invalid/jp2/codestream-cut",
        "invalid/jp2/codestream-no-end",
        "invalid/jp2/file-codestream-cut",
        "invalid/jp2/tile-index",
        "invalid/jp2/tile-part-index",
        "invalid/jp2/tile-part-length",
        "invalid/jp2/two-codestreams",
        "limit/jp2/metadata-bytes-after-codestream",
        "invalid/jxl/container-two-codestreams",
        "invalid/jxl/frame-header-corrupt",
        "limit/jxl/frames-over-limit",
        "invalid/png/apng-fctl-without-fdat",
        "invalid/png/apng-fdat-without-sequence",
        "invalid/png/apng-frame-count-excess",
        "invalid/png/apng-frame-count-short",
        "invalid/png/apng-invalid-blend-op",
        "invalid/png/apng-region-out-of-bounds",
        "invalid/png/apng-sequence-gap",
        "limit/png/apng-frames-over-limit",
        "invalid/png/bad-idat-crc",
        "invalid/png/missing-iend",
        "invalid/png/non-consecutive-idat",
        "invalid/png/plte-after-idat",
        "invalid/png/truncated-idat",
        "invalid/gif/truncated-image-data",
        "invalid/gif/unknown-block",
        "invalid/gif/lzw-minimum-code-size-12",
        "invalid/gif/missing-trailer",
        "invalid/jpeg/interleaved-scan-too-many-blocks",
        "invalid/jpeg/lossless-point-transform-8",
        "invalid/jpeg/lossless-predictor-0",

        // Progressive scan parameters and coefficient progression are validated from the scan headers by the walker
        "invalid/jpeg/progressive-invalid-spectral-range",
        "invalid/jpeg/progressive-refinement-before-first-scan",
        "limit/gif/frames-over-limit",
        "limit/png/encoded-bytes-over-limit",

        // WebP: chunks after the first image chunk (later ANMF rectangles) and the RIFF/chunk sizes against the input length
        "invalid/webp/anim-frame-outside-canvas",
        "invalid/webp/anim-truncated",
        "invalid/webp/lossless-truncated",
        "invalid/webp/riff-size-exceeds-file",
        "limit/webp/anim-frames-over-limit",
        // QOI: the chunk stream is the structure (a full scan walks every chunk to find the end marker)
        "invalid/qoi/bad-end-marker",
        "invalid/qoi/chunk-after-last-pixel",
        "invalid/qoi/end-marker-truncated",
        "invalid/qoi/missing-end-marker",
        "invalid/qoi/run-past-end",
        "invalid/qoi/truncated-chunks",
        "invalid/qoi/truncated-in-chunk",
        "limit/qoi/encoded-bytes-over-limit",

        // BMP: the palette, the gap and the padded rows or the commands of the run-length stream, all walked by a full scan
        "invalid/bmp/rle4-delta-outside-canvas",
        "invalid/bmp/rle8-data-after-last-row",
        "invalid/bmp/rle8-missing-end-of-bitmap",
        "invalid/bmp/rle8-run-past-row-end",
        "invalid/bmp/truncated-pixels",

        // TGA: the packets and the TGA 2.0 trailer, which a full scan walks to the end of the input
        "invalid/tga/packet-past-end",
        "invalid/tga/truncated-packet",
        "invalid/tga/truncated-pixels",
        "invalid/tga/extension-premultiplied-alpha",
        "invalid/tga/extension-offset-past-footer",
        "invalid/tga/extension-size-too-small",
        "limit/tga/encoded-bytes-over-limit",

        // PNM: the raster; the plain reader parses every sample (and validates it against MAXVAL) to find the end of the image
        "invalid/pnm/plain-pbm-digit-2",
        "invalid/pnm/sample-above-maxval",
        "invalid/pnm/truncated-raster",

        // AVIF: the boxes that follow the one that describes the image, the location of the item data and of the samples,
        // the grid descriptor (item data), the Exif and XMP items, and the sequence header of each coded item, which a
        // full scan compares with the av1C record
        "invalid/avif/a1op-beyond-operating-points",
        "invalid/avif/a1op-missing-operating-point",
        "invalid/avif/av1c-mismatch",
        "invalid/avif/grid-size-mismatch",
        "invalid/avif/grid-tile-count-mismatch",
        "invalid/avif/iovl-bitstream-other-color-space",
        "invalid/avif/iovl-descriptor-truncated",
        "invalid/avif/iovl-fill-other-color-space",
        "invalid/avif/iovl-size-mismatch",
        "invalid/avif/item-outside-file",
        "invalid/avif/item-outside-idat",
        // The Exif and XMP items of an image sequence are data of the file: a header identification does not read them,
        // nor the meta box of the track that locates them
        "invalid/avif/sequence-file-metadata-outside-file",
        "invalid/avif/sequence-fragment-without-mvex",
        "invalid/avif/sequence-fragmented-alpha-missing",
        "invalid/avif/sequence-fragmented-composition-offsets",
        "invalid/avif/sequence-fragmented-data-first",
        "invalid/avif/sequence-fragmented-gap",
        "invalid/avif/sequence-track-meta-malformed",
        "invalid/avif/sequence-track-metadata-outside-file",
        "invalid/avif/sequence-truncated",
        "invalid/avif/truncated-item-data",
        "invalid/avif/two-meta-boxes",
        "limit/avif/encoded-bytes-over-limit",
        "limit/avif/exif-over-metadata-limit",
        "limit/avif/sequence-frames-over-limit",
        "limit/avif/sequence-xmp-over-metadata-limit",
        // HEIC: as for AVIF, what follows the box that describes the image: the location of the item data and of the
        // samples, the grid descriptor, the Exif and XMP items, the composition times of the samples. A full scan parses
        // the sequence parameter set of each coded item and of each track (it is in the configuration record, or else in
        // the coded data) and compares it with the record: a sample format that the record does not announce, a feature
        // of the bitstream that is not decoded and a chroma sample location that is not converted are found there
        "invalid/heic/bitstream-extended-precision",
        "invalid/heic/chroma-sample-location-3",
        "invalid/heic/grid-size-mismatch",
        "invalid/heic/grid-tile-count-mismatch",
        "invalid/heic/hvcc-bit-depth-mismatch",
        "invalid/heic/hvcc-chroma-format-mismatch",
        "invalid/heic/item-outside-file",
        "invalid/heic/sequence-ctts-collision",
        "invalid/heic/sequence-record-mismatch",
        "invalid/heic/sequence-track-meta-malformed",
        "invalid/heic/sequence-truncated",
        "invalid/heic/truncated-item-data",
        "limit/heic/encoded-bytes-over-limit",
        "limit/heic/exif-over-metadata-limit",
        "limit/heic/sequence-frames-over-limit",
        "limit/heic/sequence-xmp-over-metadata-limit",

        // OpenEXR: the offset table and the chunks a full scan walks
        "invalid/exr/chunk-coordinates",
        "invalid/exr/offset-past-end",
        "invalid/exr/truncated",
    };

    private static readonly HashSet<string> PixelDefects = new(StringComparer.Ordinal)
    {
        // JPEG XR: the index table and the tiles of the codestream
        "invalid/jxr/index-table-offset",
        "invalid/jxr/index-table-start-code",
        "invalid/jxr/tile-start-code",

        // PSD: rejected by a load only
        "invalid/psd/cmyk16",
        "invalid/psd/cmyk8",
        "invalid/psd/lab8",
        "invalid/psd/no-composite",

        // DPX: a 64-bit component that single precision does not hold is found when the components are read
        "invalid/dpx/float64-inexact",

        // Radiance HDR: XYZE samples are identified, and rejected by a load
        "invalid/hdr/xyze",
        "invalid/hdr/xyze-columns",

        // JPEG 2000: the packets of a tile and the coding passes of a code-block
        "invalid/jp2/ht-placeholders-alone",
        "invalid/jp2/ht-suffix-length",
        "invalid/jp2/ht-two-sets",
        "invalid/jxl/frame-data-corrupt",
        "limit/jxl/total-pixels-hidden-layer",
        "invalid/png/apng-fdat-extra-scanline",

        // GIF LZW datastreams and color tables are only interpreted by the decoder; full scans charge frames, not pixels
        "invalid/gif/lzw-code-out-of-range",
        "invalid/gif/lzw-end-code-too-early",
        "invalid/gif/lzw-first-code-not-literal",
        "invalid/gif/lzw-truncated-without-end-code",
        "invalid/gif/missing-color-table",
        "invalid/gif/palette-index-out-of-range",
        "limit/gif/total-pixels-over-limit",
        "invalid/png/apng-fdat-truncated-zlib",

        // Not a pixel-data defect, but likewise only found by decoding: full scans charge frames, never displayed pixels
        "limit/png/apng-total-pixels-over-limit",
        "invalid/png/bad-adler32",
        "invalid/png/bad-filter-type",
        "invalid/png/extra-bytes-after-zlib",
        "invalid/png/extra-image-data",
        "invalid/png/missing-adler32",
        "invalid/png/palette-index-out-of-range",
        "invalid/png/too-little-image-data",
        "invalid/png/truncated-zlib",
        // Four components are inks: the file is identified, and only a load without color conversion rejects it
        "invalid/jpeg/cmyk-adobe-progressive",
        "invalid/jpeg/cmyk-without-adobe-restart",
        "invalid/jpeg/cmyk-ycck-embedded-profile",
        "invalid/jpeg/invalid-huffman-code",
        "invalid/jpeg/lossless-restart-interval-partial-line",
        "invalid/jpeg/lossless-truncated-scan",
        "invalid/jpeg/restart-marker-missing",
        "invalid/jpeg/restart-out-of-sequence",
        "invalid/jpeg/truncated-entropy-data",
        "invalid/jpeg/progressive-refinement-invalid-code",
        "invalid/jpeg/progressive-truncated-scan",

        // JPEG table contents and scan coverage are only parsed by the decoder (identification walks the segments without
        // interpreting DQT/DHT payloads or checking that every component is coded)
        "invalid/jpeg/missing-component-scan",
        "invalid/jpeg/progressive-missing-component",
        "invalid/jpeg/oversubscribed-huffman-table",
        "invalid/jpeg/truncated-quantization-table",
        "invalid/jpeg/undefined-huffman-table",
        "invalid/jpeg/zero-quantization-value",

        // WebP: VP8L entropy-coded data, VP8 token partitions and ALPH payloads are only interpreted by the decoders; displayed
        // animation pixels are charged when composed
        "invalid/webp/lossless-corrupt-entropy-code",
        "invalid/webp/lossy-alpha-bad-compression",
        "invalid/webp/lossy-truncated-partition",
        "limit/webp/anim-total-pixels-over-limit",

        // BMP and TGA palettes are only looked up by the decoder; a full scan charges frames, never displayed pixels
        "invalid/bmp/palette-index-out-of-range",
        "invalid/bmp/rle8-palette-index-out-of-range",
        "invalid/tga/colormap-index-out-of-range",
        "invalid/tga/colormap16-index-out-of-range",
        "limit/pnm/total-pixels-over-limit",

        // AVIF: the frame headers and the tile data of the AV1 bitstream are only interpreted by the decoder (the size of a
        // frame is in its frame header, and its spatial layer in the header of its unit); displayed and hidden frames, and
        // the lower layers of a layered image, are charged when they are decoded
        "invalid/avif/ispe-mismatch",
        "invalid/avif/lsel-beyond-layers",
        "invalid/avif/lsel-layer-size-mismatch",
        "invalid/avif/lsel-missing-layer",
        "invalid/avif/lsel-outside-operating-point",
        "invalid/avif/sequence-size-changes",
        "limit/avif/layered-lower-layers-total-pixels",
        "limit/avif/live-allocation-over-limit",
        "limit/avif/sequence-hidden-frames-total-pixels",
        "limit/avif/sequence-total-pixels-over-limit",
        // HEIC: the NAL units of an item or of a sample are only split and interpreted by the decoder (their lengths, the
        // pictures they hold, the type of the first one, the slice data, the reference pictures), and the size of a
        // picture after its conformance window is only compared with the size the file declares once it is decoded;
        // displayed frames are charged when they are decoded
        "invalid/heic/cabac-garbage",
        "invalid/heic/first-picture-not-irap",
        "invalid/heic/ispe-mismatch",
        "invalid/heic/nal-length-exceeds-item",
        "invalid/heic/nal-length-truncated",
        "invalid/heic/no-picture",
        "invalid/heic/sequence-missing-reference",
        "invalid/heic/sequence-padded-pictures",
        "invalid/heic/sequence-size-mismatch",
        "invalid/heic/slice-data-truncated",
        "invalid/heic/two-pictures",
        "limit/heic/live-allocation-over-limit",
        "limit/heic/sequence-total-pixels-over-limit",

        // OpenEXR: the compressed data of a chunk
        "invalid/exr/piz-huffman-bit-count",
        "invalid/exr/rle-overrun",
        "invalid/exr/zip-corrupt",
    };

    /// <summary>Gets a value indicating whether a header identification detects the defect.</summary>
    public static bool IsHeaderDefect(GoldenFixture fixture) => GetStage(fixture) == Stage.Header;

    /// <summary>Gets a value indicating whether only pixel decoding detects the defect (identification, even a full scan, succeeds).</summary>
    public static bool IsPixelDefect(GoldenFixture fixture) => GetStage(fixture) == Stage.Pixels;

    private static Stage GetStage(GoldenFixture fixture)
    {
        if (HeaderDefects.Contains(fixture.Id))
            return Stage.Header;

        if (StructureDefects.Contains(fixture.Id))
            return Stage.Structure;

        if (PixelDefects.Contains(fixture.Id))
            return Stage.Pixels;

        throw new InvalidOperationException($"The error fixture '{fixture.Id}' is not classified in {nameof(ErrorFixtureStages)}: add it to the header, structure or pixel defects.");
    }

    private enum Stage
    {
        Header,
        Structure,
        Pixels,
    }
}
