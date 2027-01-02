using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Meziantou.Framework.Imaging.TestHarness.Pixels;

namespace Meziantou.Framework.Imaging.TestHarness.Fixtures;

/// <summary>
/// Validates a manifest against the corpus directory before any pixel comparison: schema version, identifiers, kinds,
/// provenance and licenses, file existence (inside the corpus root only), SHA-256 hashes, orphan files, expected
/// frame/metadata consistency (frame counts, rational durations, loop-count conventions, posters), raw-buffer layouts and
/// exact lengths (with bounded decompression), comparison policies (including proof that each tolerance rejects channel
/// swaps and flips of its reference), reference provenance and expected errors; the AV1 conformance vectors (files,
/// hashes, provenance, two decoders, plane digests); and the HEVC conformance vectors (files, hashes, provenance, feature
/// vocabulary, the decoders that agree and the ones that are left out, plane digests and picture hashes).
/// </summary>
public static partial class FixtureManifestValidator
{
    /// <summary>The SPDX identifiers accepted for fixture content (see tests/Meziantou.Framework.Imaging.Fixtures/README.md).</summary>
    public static IReadOnlySet<string> AllowedLicenses { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "CC0-1.0",
        "MIT",
        "Unlicense",
        "CC-BY-4.0",
        "Libpng",
        "Zlib",
        "Apache-2.0",
        "Unicode-3.0",
        "BSD-3-Clause",
        FontLicense,
    };

    /// <summary>
    /// The SIL Open Font License, which is only accepted for the font files of <see cref="FixtureManifest.Fonts"/>: its
    /// conditions are those of a font (it must stay under the same license, and a font with a Reserved Font Name is only
    /// stored unmodified), and the tests never embed a font in the package.
    /// </summary>
    public const string FontLicense = "OFL-1.1";

    /// <summary>The accepted values of <see cref="FixtureProvenance.Origin"/>.</summary>
    public static IReadOnlySet<string> AllowedOrigins { get; } = new HashSet<string>(StringComparer.Ordinal) { "hand-authored", "generated", "external" };

    /// <summary>The accepted values of <see cref="FixtureEntry.Kind"/>.</summary>
    public static IReadOnlySet<string> AllowedKinds => FixtureKinds.All;

    /// <summary>The accepted values of <see cref="FixtureEntry.Format"/> (container formats; APNG is <c>png</c>).</summary>
    public static IReadOnlySet<string> AllowedFormats { get; } = new HashSet<string>(StringComparer.Ordinal) { "png", "gif", "jpeg", "webp", "qoi", "bmp", "tga", "pnm", "avif", "heic", "jxl", "jp2", "exr", "hdr", "psd", "dng", "jxr", "dds", "dpx", "cin" };

    /// <summary>The accepted values of <see cref="FixtureExpectation.PixelFormat"/> (library <c>PixelFormat</c> names).</summary>
    public static IReadOnlySet<string> AllowedPixelFormats { get; } = new HashSet<string>(StringComparer.Ordinal) { "Rgba32", "Bgra32", "Rgb24", "Rgba64", "Gray8", "Gray16", "RgbaFloat", "RgbaHalf", "La16", "La32", "Rgb48", "A8", "Argb32", "Abgr32", "Bgr565", "Rgba1010102", "Cmyk32", "Cmyk64", "GrayFloat", "GrayHalf", "LaFloat", "LaHalf" };

    /// <summary>The accepted values of <see cref="FixtureExpectation.ColorModel"/> (library <c>ImageColorModel</c> names).</summary>
    public static IReadOnlySet<string> AllowedColorModels { get; } = new HashSet<string>(StringComparer.Ordinal) { "Grayscale", "GrayscaleAlpha", "Rgb", "Rgba", "Indexed", "YCbCr", "Cmyk", "Ycck", "CieLab" };

    /// <summary>The accepted values of <see cref="FixtureExpectation.IccProfile"/>.</summary>
    public static IReadOnlySet<string> AllowedIccProfiles { get; } = new HashSet<string>(StringComparer.Ordinal) { "none", "rgb", "gray" };

    /// <summary>The accepted values of <see cref="FixtureExpectation.TransferFunction"/>.</summary>
    public static IReadOnlySet<string> AllowedTransferFunctions { get; } = new HashSet<string>(StringComparer.Ordinal) { "srgb", "linear" };

    /// <summary>The accepted values of <see cref="EncodedResolution.Unit"/>.</summary>
    public static IReadOnlySet<string> AllowedResolutionUnits { get; } = new HashSet<string>(StringComparer.Ordinal) { ResolutionExpectation.Meter, ResolutionExpectation.Inch, ResolutionExpectation.Centimeter };

    /// <summary>The accepted keys of <see cref="DecodeOptionsDefinition.Limits"/> (library <c>ImageResourceLimits</c> properties).</summary>
    public static IReadOnlySet<string> AllowedLimits { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "MaxWidth", "MaxHeight", "MaxFramePixels", "MaxFrames", "MaxTotalPixels", "MaxEncodedBytes", "MaxMetadataBytes", "MaxLiveAllocationBytes", "MaxFontBytes", "MaxFontCollectionFaces", "MaxGlyphComplexity", "MaxTextLength", "MaxTextGlyphs", "MaxTextLines",
    };

    /// <summary>The accepted values of <see cref="FixtureCrossCheck.Result"/>.</summary>
    public static IReadOnlySet<string> AllowedCrossCheckResults { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        FixtureCrossCheck.Exact, FixtureCrossCheck.Equivalent, FixtureCrossCheck.WithinTolerance, FixtureCrossCheck.Differs,
    };

    /// <summary>The accepted values of <see cref="Av1VectorEntry.BitDepth"/>.</summary>
    public static IReadOnlySet<int> AllowedAv1BitDepths { get; } = new HashSet<int> { 8, 10, 12 };

    /// <summary>The accepted values of <see cref="Av1VectorEntry.Subsampling"/>.</summary>
    public static IReadOnlySet<string> AllowedAv1Subsamplings { get; } = new HashSet<string>(StringComparer.Ordinal) { "4:0:0", "4:2:0", "4:2:2", "4:4:4" };

    /// <summary>The directory of the AV1 conformance vectors, and the prefix of their identifiers.</summary>
    public const string Av1VectorPrefix = "av1/";

    /// <summary>The accepted values of <see cref="HevcVectorEntry.BitDepth"/>: 13 to 16 bits are the still pictures of the range extensions.</summary>
    public static IReadOnlySet<int> AllowedHevcBitDepths { get; } = new HashSet<int> { 8, 10, 12, 13, 14, 15, 16 };

    /// <summary>The accepted values of <see cref="HevcVectorEntry.ChromaFormat"/>.</summary>
    public static IReadOnlySet<string> AllowedHevcChromaFormats { get; } = new HashSet<string>(StringComparer.Ordinal) { "4:0:0", "4:2:0", "4:2:2", "4:4:4" };

    /// <summary>The accepted values of <see cref="HevcVectorPictureHash.Type"/>.</summary>
    public static IReadOnlySet<string> AllowedHevcPictureHashes { get; } = new HashSet<string>(StringComparer.Ordinal) { HevcVectorPictureHash.Md5, HevcVectorPictureHash.Crc, HevcVectorPictureHash.Checksum };

    /// <summary>The accepted values of <see cref="HevcVectorEntry.OutputOrder"/>.</summary>
    public static IReadOnlySet<string> AllowedHevcOutputOrders { get; } = new HashSet<string>(StringComparer.Ordinal) { HevcVectorEntry.DecodingOrder, HevcVectorEntry.ReorderedOrder };

    /// <summary>The accepted values of <see cref="HevcVectorExclusion.Outcome"/>.</summary>
    public static IReadOnlySet<string> AllowedHevcOutcomes { get; } = new HashSet<string>(StringComparer.Ordinal) { HevcVectorExclusion.Rejects, HevcVectorExclusion.Differs };

    /// <summary>The directory of the HEVC conformance vectors, and the prefix of their identifiers.</summary>
    public const string HevcVectorPrefix = "hevc/";

    /// <summary>
    /// The feature keys of the HEVC conformance vectors (the part of a tag before <c>=</c>), each one documented by a row
    /// of the "HEVC vector features" table of the fixtures README. A key that is not here is a validation error: the
    /// vocabulary only grows with the generator and the documentation.
    /// </summary>
    public static IReadOnlySet<string> AllowedHevcFeatureKeys { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        // Profile, tier, level and sample format
        "hevc.profile", "hevc.level", "hevc.tier", "hevc.chroma", "hevc.bitDepth", "hevc.bitDepthChroma", "hevc.matrix", "hevc.separateColourPlanes",

        // Block structure
        "hevc.ctb", "hevc.minCb", "hevc.minTb", "hevc.maxTb", "hevc.tuDepthIntra", "hevc.tuDepthInter", "hevc.ctbs", "hevc.crop",

        // Coding tools of the sequence parameter set
        "hevc.amp", "hevc.strongIntraSmoothing", "hevc.pcm", "hevc.pcm.bitDepth", "hevc.pcm.size", "hevc.pcm.loopFilterDisabled", "hevc.scalingList", "hevc.scalingList.coding",
        "hevc.transformSkipRotation", "hevc.transformSkipContext", "hevc.implicitRdpcm", "hevc.explicitRdpcm", "hevc.extendedPrecision", "hevc.intraSmoothingDisabled", "hevc.highPrecisionOffsets",
        "hevc.persistentRice", "hevc.cabacBypassAlignment",

        // Video usability information
        "hevc.colourDescription", "hevc.fullRange", "hevc.chromaLoc", "hevc.defaultDisplayWindow", "hevc.hrd", "hevc.fieldSeq",

        // Coding tools of the picture parameter set
        "hevc.signDataHiding", "hevc.constrainedIntraPred", "hevc.transformSkip", "hevc.transformSkip.maxSize", "hevc.transquantBypass", "hevc.wpp", "hevc.outputFlagPresent", "hevc.parallelMergeLevel",
        "hevc.cuQpDelta", "hevc.qgSize", "hevc.chromaQpOffset", "hevc.sliceChromaQpOffset", "hevc.tiles", "hevc.tiles.spacing", "hevc.tiles.loopFilterAcross", "hevc.crossComponentPrediction",
        "hevc.chromaQpOffsetList", "hevc.saoOffsetScale",

        // Slices
        "hevc.sliceTypes", "hevc.frameTypes", "hevc.sliceQp", "hevc.slices", "hevc.dependentSlices", "hevc.cabacInit", "hevc.cuChromaQpOffset", "hevc.loopFilterAcrossSlices", "hevc.deblocking",
        "hevc.deblocking.offsets", "hevc.deblocking.sliceOverride", "hevc.sao",

        // Inter prediction and reference pictures
        "hevc.temporalMvp", "hevc.mergeCand", "hevc.refs", "hevc.mvdL1Zero", "hevc.collocatedFromL1", "hevc.collocatedRefIdx", "hevc.weightedPred", "hevc.weights", "hevc.listsModification",
        "hevc.longTermRefs", "hevc.rps", "hevc.rps.interPrediction", "hevc.referenceB",

        // NAL units, SEI messages and parameter sets
        "hevc.nal", "hevc.sei", "hevc.pictureHash", "hevc.temporalLayers", "hevc.repeatedParameterSets", "hevc.sps", "hevc.pps",

        // Output
        "hevc.frames", "hevc.outputOrder", "hevc.sequences", "hevc.frameSizes", "hevc.raslSkipped", "hevc.noOutputOfPriorPics", "hevc.pocWrap", "hevc.pocLsbBits", "hevc.reorder",

        // What does not come from the headers: the encoder, a derived stream, a measured property, what the library rejects
        "hevc.encoder", "hevc.derived", "hevc.lossless", "hevc.unsupported",
    };

    /// <summary>The accepted values of the HEVC feature keys whose values are an enumeration.</summary>
    public static IReadOnlyDictionary<string, IReadOnlySet<string>> AllowedHevcFeatureValues { get; } = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
    {
        ["hevc.chroma"] = AllowedHevcChromaFormats,
        ["hevc.bitDepth"] = new HashSet<string>(StringComparer.Ordinal) { "8", "10", "12", "13", "14", "15", "16" },
        ["hevc.tier"] = new HashSet<string>(StringComparer.Ordinal) { "high" },
        ["hevc.matrix"] = new HashSet<string>(StringComparer.Ordinal) { "identity" },
        ["hevc.ctb"] = new HashSet<string>(StringComparer.Ordinal) { "16", "32", "64" },
        ["hevc.minCb"] = new HashSet<string>(StringComparer.Ordinal) { "8", "16", "32", "64" },
        ["hevc.minTb"] = new HashSet<string>(StringComparer.Ordinal) { "4", "8", "16", "32" },
        ["hevc.maxTb"] = new HashSet<string>(StringComparer.Ordinal) { "4", "8", "16", "32" },
        ["hevc.crop"] = new HashSet<string>(StringComparer.Ordinal) { "left", "right", "top", "bottom" },
        ["hevc.strongIntraSmoothing"] = new HashSet<string>(StringComparer.Ordinal) { "0", "1" },
        ["hevc.signDataHiding"] = new HashSet<string>(StringComparer.Ordinal) { "0", "1" },
        ["hevc.scalingList"] = new HashSet<string>(StringComparer.Ordinal) { "default", "sps", "pps" },
        ["hevc.scalingList.coding"] = new HashSet<string>(StringComparer.Ordinal) { "explicit", "copy", "default" },
        ["hevc.tiles.spacing"] = new HashSet<string>(StringComparer.Ordinal) { "uniform", "explicit" },
        ["hevc.tiles.loopFilterAcross"] = new HashSet<string>(StringComparer.Ordinal) { "0", "1" },
        ["hevc.sliceTypes"] = new HashSet<string>(StringComparer.Ordinal) { "I", "P", "B" },
        ["hevc.frameTypes"] = new HashSet<string>(StringComparer.Ordinal) { "intra", "inter" },
        ["hevc.loopFilterAcrossSlices"] = new HashSet<string>(StringComparer.Ordinal) { "0" },
        ["hevc.deblocking"] = new HashSet<string>(StringComparer.Ordinal) { "0", "1" },
        ["hevc.sao"] = new HashSet<string>(StringComparer.Ordinal) { "off", "luma", "chroma", "sliceOff" },
        ["hevc.temporalMvp"] = new HashSet<string>(StringComparer.Ordinal) { "0", "1" },
        ["hevc.mergeCand"] = new HashSet<string>(StringComparer.Ordinal) { "1", "2", "3", "4", "5" },
        ["hevc.weightedPred"] = new HashSet<string>(StringComparer.Ordinal) { "p", "b" },
        ["hevc.weights"] = new HashSet<string>(StringComparer.Ordinal) { "luma", "chroma" },
        ["hevc.rps"] = new HashSet<string>(StringComparer.Ordinal) { "sps", "slice" },
        ["hevc.nal"] = new HashSet<string>(StringComparer.Ordinal)
        {
            "TRAIL_N", "TRAIL_R", "TSA_N", "TSA_R", "STSA_N", "STSA_R", "RADL_N", "RADL_R", "RASL_N", "RASL_R", "BLA_W_LP", "BLA_W_RADL", "BLA_N_LP", "IDR_W_RADL", "IDR_N_LP", "CRA", "AUD", "EOS", "EOB", "FD",
        },
        ["hevc.pictureHash"] = AllowedHevcPictureHashes,
        ["hevc.outputOrder"] = new HashSet<string>(StringComparer.Ordinal) { HevcVectorEntry.ReorderedOrder },
        ["hevc.encoder"] = new HashSet<string>(StringComparer.Ordinal) { "x265", "kvazaar", "hm" },
        ["hevc.derived"] = new HashSet<string>(StringComparer.Ordinal) { "metadata", "filterUnits", "startAtIrap", "nalType", "endOfSequence", "subLayers", "concatenation", "trailingUnits" },
        ["hevc.unsupported"] = new HashSet<string>(StringComparer.Ordinal) { "extendedPrecision", "cabacBypassAlignment", "bitDepth", "unequalBitDepth", "separateColourPlanes", "fieldSeq" },
    };

    /// <summary>Files of the corpus root that are not fixtures and need not be referenced by the manifest.</summary>
    public static IReadOnlySet<string> InfrastructureFiles { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        FixtureRoot.ManifestFileName,
        FixtureRoot.SchemaFileName,
        "README.md",
    };

    /// <summary>Validates a manifest.</summary>
    /// <param name="manifest">The manifest.</param>
    /// <param name="rootDirectory">The corpus root directory.</param>
    /// <returns>The list of errors, empty when the manifest is valid. Each error names the fixture and the problem.</returns>
    public static IReadOnlyList<string> Validate(FixtureManifest manifest, FullPath rootDirectory)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        var errors = new List<string>();
        if (manifest.SchemaVersion != FixtureManifest.CurrentSchemaVersion)
        {
            errors.Add($"Unsupported schemaVersion {manifest.SchemaVersion}; expected {FixtureManifest.CurrentSchemaVersion}.");
            return errors;
        }

        var root = rootDirectory;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var referencedFiles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in manifest.Fixtures)
        {
            var name = $"Fixture '{entry.Id}'";
            if (!IdRegex().IsMatch(entry.Id))
            {
                errors.Add($"{name}: invalid id (allowed: lowercase letters, digits, '-', '_', '.', '/').");
            }

            if (!ids.Add(entry.Id))
            {
                errors.Add($"{name}: duplicate id.");
            }

            if (entry.Id.StartsWith(Av1VectorPrefix, StringComparison.Ordinal) || entry.Input.Path.StartsWith(Av1VectorPrefix, StringComparison.Ordinal))
            {
                errors.Add($"{name}: AV1 conformance vectors belong to 'av1Vectors', not to 'fixtures' (they have no pixel reference).");
            }

            if (entry.Id.StartsWith(HevcVectorPrefix, StringComparison.Ordinal) || entry.Input.Path.StartsWith(HevcVectorPrefix, StringComparison.Ordinal))
            {
                errors.Add($"{name}: HEVC conformance vectors belong to 'hevcVectors', not to 'fixtures' (they have no pixel reference).");
            }

            if (!AllowedFormats.Contains(entry.Format))
            {
                errors.Add($"{name}: invalid format '{entry.Format}' (allowed: {string.Join(", ", AllowedFormats)}).");
            }

            if (entry.Features is { } features)
            {
                if (features.Any(string.IsNullOrWhiteSpace) || features.Distinct(StringComparer.Ordinal).Count() != features.Count)
                {
                    errors.Add($"{name}: features must be non-empty and unique.");
                }
            }

            ValidateProvenance(name, entry.Provenance, errors);
            ValidateFile(name, entry.Input, root, referencedFiles, errors);
            ValidateDecodeOptions(name, entry.DecodeOptions, errors);
            ValidateInkConversion(name, entry, manifest, root, referencedFiles, errors);
            ValidateExrDecodings(name, entry, root, referencedFiles, errors);
            ValidateDdsSurfaces(name, entry, root, referencedFiles, errors);

            if (!AllowedKinds.Contains(entry.Kind))
            {
                errors.Add($"{name}: invalid kind '{entry.Kind}' (allowed: {string.Join(", ", AllowedKinds)}).");
            }
            else if (entry.Kind == FixtureKinds.Valid)
            {
                ValidateValidEntry(name, entry, root, referencedFiles, errors);
            }
            else
            {
                ValidateErrorEntry(name, entry, errors);
            }
        }

        if (manifest.Av1Vectors is { } vectors)
        {
            ValidateAv1Vectors(vectors, root, ids, referencedFiles, errors);
        }

        if (manifest.HevcVectors is { } hevcVectors)
        {
            ValidateHevcVectors(hevcVectors, root, ids, referencedFiles, errors);
        }

        ValidateColorSections(manifest, root, ids, referencedFiles, errors);
        ValidateFonts(manifest, root, ids, referencedFiles, errors);

        if (Directory.Exists(root))
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                var relative = FullPath.FromPath(file).MakePathRelativeTo(root).Replace('\\', '/');
                if (InfrastructureFiles.Contains(relative) || relative.EndsWith("/README.md", StringComparison.Ordinal) || relative.StartsWith("LICENSES/", StringComparison.Ordinal))
                    continue;

                if (!referencedFiles.Contains(relative))
                {
                    errors.Add($"File '{relative}' is not referenced by the manifest. Every committed fixture must have provenance and license information.");
                }
            }
        }
        else
        {
            errors.Add($"The fixture root '{root}' does not exist.");
        }

        return errors;
    }

    /// <summary>Computes the lowercase hexadecimal SHA-256 of a file.</summary>
    /// <param name="path">The file path.</param>
    /// <returns>The hash.</returns>
    public static string ComputeSha256(FullPath path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>
    /// Verifies that a policy rejects channel swaps and flips of a reference, so that it cannot mask them. Defects that
    /// leave the reference unchanged (gray content, symmetric pattern) are not reported since they cannot produce wrong pixels.
    /// </summary>
    /// <param name="reference">The reference buffer.</param>
    /// <param name="policy">The policy.</param>
    /// <returns>The undetectable defects; empty when the policy discriminates them all.</returns>
    public static IReadOnlyList<string> FindUndetectableDefects(RawPixelBuffer reference, ComparisonPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(policy);
        var defects = new List<(string Name, Func<RawPixelBuffer> Transform)>();
        if (reference.Layout.IsColor)
        {
            defects.Add(("R/B channel swap", () => reference.SwapChannels(0, 2)));
            defects.Add(("R/G channel swap", () => reference.SwapChannels(0, 1)));
            defects.Add(("G/B channel swap", () => reference.SwapChannels(1, 2)));
        }

        if (reference.Height > 1)
        {
            defects.Add(("vertical flip", reference.FlipVertical));
        }

        if (reference.Width > 1)
        {
            defects.Add(("horizontal flip", reference.FlipHorizontal));
        }

        var result = new List<string>();
        foreach (var (defectName, transform) in defects)
        {
            // A defect that leaves the reference unchanged (gray content, symmetric pattern) cannot produce wrong pixels
            var defective = transform();
            if (!defective.Span.SequenceEqual(reference.Span) && PixelBufferComparer.Matches(reference, defective, policy))
            {
                result.Add(defectName);
            }
        }

        return result;
    }

    private static void ValidateValidEntry(string name, FixtureEntry entry, FullPath root, HashSet<string> referencedFiles, List<string> errors)
    {
        if (entry.ExpectedError is not null)
        {
            errors.Add($"{name}: valid fixtures must not declare 'expectedError'.");
        }

        if (entry.Reference is null)
        {
            errors.Add($"{name}: valid fixtures must declare 'reference' (how the expected pixels were established).");
        }
        else
        {
            ValidateReference(name, entry.Reference, errors);
        }

        ComparisonPolicy? policy = null;
        if (entry.Comparison is null)
        {
            errors.Add($"{name}: valid fixtures must declare 'comparison'.");
        }
        else
        {
            var policyErrors = ComparisonPolicy.Validate(entry.Comparison);
            errors.AddRange(policyErrors.Select(error => $"{name}: {error}"));
            if (policyErrors.Count == 0)
            {
                policy = ComparisonPolicy.FromDefinition(entry.Comparison);
            }
        }

        if (policy is { IsExact: false })
        {
            ValidateToleranceJustification(name, entry.Reference, policy, errors);
        }

        if (entry.Expected is null)
        {
            errors.Add($"{name}: valid fixtures must declare 'expected'.");
            return;
        }

        ValidateExpectation(name, entry, entry.Expected, policy, root, referencedFiles, errors);
    }

    private static void ValidateToleranceJustification(string name, FixtureReference? reference, ComparisonPolicy policy, List<string> errors)
    {
        var measured = (reference?.CrossChecks ?? [])
            .Where(check => check.ExcludedFromTolerance != true && check.MaxAbsoluteError is not null && check.MeanAbsoluteError is not null)
            .ToList();
        if (measured.Count == 0 || measured.All(check => check.MaxAbsoluteError == 0))
        {
            errors.Add($"{name}: a tolerance policy must be justified by at least one measured cross-check with another independent decoder showing nonzero differences; lossless decoding is compared exactly.");
            return;
        }

        var (maxError, meanError) = ComparisonPolicy.GetMaximumJustifiedTolerance(measured.Max(check => check.MaxAbsoluteError!.Value), measured.Max(check => check.MeanAbsoluteError!.Value));
        if (policy.MaxAbsoluteError > maxError || policy.MaxMeanAbsoluteError > meanError)
        {
            errors.Add(string.Create(CultureInfo.InvariantCulture, $"{name}: the tolerance (max {policy.MaxAbsoluteError}, mean {policy.MaxMeanAbsoluteError}) is looser than the measured disagreement justifies (max {maxError}, mean {meanError}); tolerances stay narrow."));
        }
    }

    private static void ValidateErrorEntry(string name, FixtureEntry entry, List<string> errors)
    {
        if (entry.Expected is not null || entry.Comparison is not null)
        {
            errors.Add($"{name}: {entry.Kind} fixtures must not declare expected pixels or a comparison policy; fabricated expected pixels are not allowed.");
        }

        if (entry.ExpectedError is null || string.IsNullOrWhiteSpace(entry.ExpectedError.Exception))
        {
            errors.Add($"{name}: {entry.Kind} fixtures must declare 'expectedError' with an exception type name; fabricated expected pixels are not allowed.");
            return;
        }

        var expected = entry.Kind switch
        {
            FixtureKinds.Unsupported => "UnsupportedImageFeatureException",
            FixtureKinds.Limit => "ImageResourceLimitException",
            _ => null,
        };
        if (expected is not null && entry.ExpectedError.Exception != expected)
        {
            errors.Add($"{name}: {entry.Kind} fixtures must expect {expected}, not {entry.ExpectedError.Exception}.");
        }

        if (entry.Kind == FixtureKinds.Limit)
        {
            if (entry.DecodeOptions?.Limits is not { Count: > 0 })
            {
                errors.Add($"{name}: limit fixtures must declare decodeOptions.limits.");
            }

            if (string.IsNullOrEmpty(entry.ExpectedError.LimitKind))
            {
                errors.Add($"{name}: limit fixtures must declare expectedError.limitKind.");
            }
        }
        else if (entry.ExpectedError.LimitKind is not null)
        {
            errors.Add($"{name}: only limit fixtures may declare expectedError.limitKind.");
        }
    }

    private static void ValidateInkConversion(string name, FixtureEntry entry, FixtureManifest manifest, FullPath root, HashSet<string> referencedFiles, List<string> errors)
    {
        if (entry.InkConversion is not { } conversion)
            return;

        name += " inkConversion";
        referencedFiles.Add(conversion.Buffer.Path);
        if (entry.Format != "jpeg" || entry.Kind != FixtureKinds.Unsupported)
        {
            errors.Add($"{name}: only unsupported JPEG fixtures (four components, rejected without a color conversion) declare a conversion.");
        }

        if (conversion.SourceProfile is not (InkConversionDefinition.Embedded or InkConversionDefinition.Assumed))
        {
            errors.Add($"{name}: invalid sourceProfile '{conversion.SourceProfile}' (allowed: {InkConversionDefinition.Embedded}, {InkConversionDefinition.Assumed}).");
        }

        var profiles = (manifest.ColorProfiles ?? []).Select(profile => profile.Id).ToHashSet(StringComparer.Ordinal);
        if (!profiles.Contains(conversion.DestinationProfile))
        {
            errors.Add($"{name}: unknown destination profile '{conversion.DestinationProfile}'.");
        }

        if (conversion.SourceProfile == InkConversionDefinition.Assumed && !profiles.Contains(InkConversionDefinition.AssumedProfileId))
        {
            errors.Add($"{name}: the assumed profile '{InkConversionDefinition.AssumedProfileId}' is not a color profile of the corpus.");
        }

        if (!ColorTransformEntry.Intents.Contains(conversion.Intent, StringComparer.Ordinal))
        {
            errors.Add($"{name}: invalid intent '{conversion.Intent}' (allowed: {string.Join(", ", ColorTransformEntry.Intents)}).");
        }

        if (conversion.ColorModel is not ("Cmyk" or "Ycck"))
        {
            errors.Add($"{name}: invalid colorModel '{conversion.ColorModel}' (allowed: Cmyk, Ycck).");
        }

        ValidateReference(name, conversion.Reference, errors);
        var policyErrors = ComparisonPolicy.Validate(conversion.Comparison);
        errors.AddRange(policyErrors.Select(error => $"{name}: {error}"));
        var policy = policyErrors.Count == 0 ? ComparisonPolicy.FromDefinition(conversion.Comparison) : null;
        if (policy is { IsExact: false })
        {
            ValidateToleranceJustification(name, conversion.Reference, policy, errors);
        }

        if (conversion.Buffer.Layout != RawPixelLayout.Rgb8.Name)
        {
            errors.Add($"{name}: the converted pixels are '{RawPixelLayout.Rgb8.Name}', not '{conversion.Buffer.Layout}'.");
        }

        var descriptorErrors = RawBufferReader.ValidateDescriptor(conversion.Buffer);
        errors.AddRange(descriptorErrors.Select(error => $"{name}: {error}"));
        if (descriptorErrors.Count > 0)
            return;

        if (!Sha256Regex().IsMatch(conversion.Buffer.Sha256))
        {
            errors.Add($"{name}: '{conversion.Buffer.Path}' has an invalid sha256 (64 lowercase hexadecimal characters expected).");
            return;
        }

        try
        {
            var buffer = RawBufferReader.Read(root, conversion.Buffer);
            if (policy is { IsExact: false } && FindUndetectableDefects(buffer, policy) is { Count: > 0 } undetectable)
            {
                errors.Add($"{name}: the tolerance policy cannot detect {string.Join(", ", undetectable)} of this reference; tighten the policy or use a more discriminating pattern.");
            }
        }
        catch (InvalidDataException ex)
        {
            errors.Add($"{name}: {ex.Message}");
        }
    }

    private static void ValidateExrDecodings(string name, FixtureEntry entry, FullPath root, HashSet<string> referencedFiles, List<string> errors)
    {
        if (entry.ExrDecodings is not { } decodings)
            return;

        if (entry.Format != "exr" || (entry.Kind != FixtureKinds.Unsupported && (entry.Kind != FixtureKinds.Valid || !decodings.All(decoding => decoding.HasLevel))))
        {
            errors.Add($"{name} exrDecodings: only unsupported OpenEXR fixtures (rejected with the default options) declare decodings, and valid ones their levels.");
        }

        if (decodings.Count == 0)
        {
            errors.Add($"{name} exrDecodings: the list is empty.");
        }

        for (var i = 0; i < decodings.Count; i++)
        {
            var decoding = decodings[i];
            var decodingName = string.Create(CultureInfo.InvariantCulture, $"{name} exrDecodings[{i}]");
            if (!ExrDecodingDefinition.WindowModes.Contains(decoding.WindowMode, StringComparer.Ordinal))
            {
                errors.Add($"{decodingName}: invalid windowMode '{decoding.WindowMode}' (allowed: {string.Join(", ", ExrDecodingDefinition.WindowModes)}).");
            }

            if (decoding.DeepData is { } deepData && !ExrDecodingDefinition.DeepDataModes.Contains(deepData, StringComparer.Ordinal))
            {
                errors.Add($"{decodingName}: invalid deepData '{deepData}' (allowed: {string.Join(", ", ExrDecodingDefinition.DeepDataModes)}).");
            }

            if (decoding.LevelX is < 0 || decoding.LevelY is < 0)
            {
                errors.Add($"{decodingName}: a level index is negative.");
            }

            if (decoding.Part is null && decoding.DeepData is null or "Reject" && decoding.Layer is null && decoding.WindowMode == "DisplayWindow" && !decoding.HasLevel)
            {
                errors.Add($"{decodingName}: the default options are the decoding of the fixture itself (its expectedError).");
            }

            if (decoding.ExpectedError is { } error)
            {
                if (decoding.Buffer is not null || decoding.Reference is not null || decoding.Comparison is not null || decoding.Width is not null || decoding.Height is not null || decoding.PixelFormat is not null || decoding.ColorModel is not null || decoding.BitsPerComponent is not null)
                {
                    errors.Add($"{decodingName}: a decoding that fails declares its error only.");
                }

                if (error.Exception != "UnsupportedImageFeatureException" || string.IsNullOrEmpty(error.Feature))
                {
                    errors.Add($"{decodingName}: a decoding fails with an UnsupportedImageFeatureException and its feature.");
                }

                continue;
            }

            if (decoding.Buffer is not { } buffer || decoding.Reference is not { } reference || decoding.Comparison is not { } comparison
                || decoding.Width is not > 0 || decoding.Height is not > 0 || decoding.PixelFormat is not ("RgbaHalf" or "RgbaFloat" or "GrayHalf" or "GrayFloat" or "LaFloat")
                || decoding.ColorModel is not ("Grayscale" or "GrayscaleAlpha" or "Rgb" or "Rgba") || decoding.BitsPerComponent is not (16 or 32))
            {
                errors.Add($"{decodingName}: a decoding declares its pixels (rgbaf32le), their reference, an exact comparison, the size, the pixel format, the color model and the bits per component, or an expectedError.");
                continue;
            }

            referencedFiles.Add(buffer.Path);
            ValidateReference(decodingName, reference, errors);
            var policyErrors = ComparisonPolicy.Validate(comparison);
            errors.AddRange(policyErrors.Select(item => $"{decodingName}: {item}"));
            if (policyErrors.Count == 0 && !ComparisonPolicy.FromDefinition(comparison).IsExact)
            {
                errors.Add($"{decodingName}: the decoded samples are those OpenEXR decodes, bit for bit: the comparison is exact.");
            }

            if (buffer.Layout != RawPixelLayout.RgbaF32Le.Name || buffer.Width != decoding.Width || buffer.Height != decoding.Height)
            {
                errors.Add($"{decodingName}: the pixels are '{RawPixelLayout.RgbaF32Le.Name}' of the size of the image.");
            }

            var descriptorErrors = RawBufferReader.ValidateDescriptor(buffer);
            errors.AddRange(descriptorErrors.Select(item => $"{decodingName}: {item}"));
            if (descriptorErrors.Count > 0)
                continue;

            if (!Sha256Regex().IsMatch(buffer.Sha256))
            {
                errors.Add($"{decodingName}: '{buffer.Path}' has an invalid sha256 (64 lowercase hexadecimal characters expected).");
                continue;
            }

            try
            {
                RawBufferReader.Read(root, buffer);
            }
            catch (InvalidDataException ex)
            {
                errors.Add($"{decodingName}: {ex.Message}");
            }
        }
    }

    private static void ValidateDdsSurfaces(string name, FixtureEntry entry, FullPath root, HashSet<string> referencedFiles, List<string> errors)
    {
        if (entry.DdsSurfaces is not { } surfaces)
            return;

        if (entry.Format != "dds" || entry.Kind != FixtureKinds.Valid || entry.Expected is not { } expected)
        {
            errors.Add($"{name} ddsSurfaces: only valid DDS fixtures declare surfaces.");
            return;
        }

        if (surfaces.Count < 2)
        {
            errors.Add($"{name} ddsSurfaces: a texture of one surface has no surface list (the frame is the surface).");
        }

        var layout = expected.Frames.Count > 0 && expected.Frames[0].Buffers.Count > 0 ? expected.Frames[0].Buffers[0].Layout : null;
        for (var i = 0; i < surfaces.Count; i++)
        {
            var surface = surfaces[i];
            var surfaceName = string.Create(CultureInfo.InvariantCulture, $"{name} ddsSurfaces[{i}]");
            if (surface.Face is { } face && !DdsSurfaceDefinition.FaceNames.Contains(face, StringComparer.Ordinal))
            {
                errors.Add($"{surfaceName}: invalid face '{face}' (allowed: {string.Join(", ", DdsSurfaceDefinition.FaceNames)}).");
            }

            if (surface.ArrayIndex < 0 || surface.MipLevel < 0 || surface.DepthSlice < 0 || surface.Width <= 0 || surface.Height <= 0)
            {
                errors.Add($"{surfaceName}: the indexes are non-negative and the size positive.");
            }

            if (i == 0 && (surface.ArrayIndex != 0 || surface.MipLevel != 0 || surface.DepthSlice != 0 || surface.Width != expected.Width || surface.Height != expected.Height))
            {
                errors.Add($"{surfaceName}: the first surface is the top level of the first element, the image of the fixture.");
            }

            var buffer = surface.Buffer;
            if (buffer.Layout != layout || buffer.Width != surface.Width || buffer.Height != surface.Height)
            {
                errors.Add($"{surfaceName}: the pixels are in the layout of the frame of the fixture ('{layout}') and of the size of the surface.");
            }

            referencedFiles.Add(buffer.Path);
            var descriptorErrors = RawBufferReader.ValidateDescriptor(buffer);
            errors.AddRange(descriptorErrors.Select(item => $"{surfaceName}: {item}"));
            if (descriptorErrors.Count > 0)
                continue;

            if (!Sha256Regex().IsMatch(buffer.Sha256))
            {
                errors.Add($"{surfaceName}: '{buffer.Path}' has an invalid sha256 (64 lowercase hexadecimal characters expected).");
                continue;
            }

            try
            {
                RawBufferReader.Read(root, buffer);
            }
            catch (InvalidDataException ex)
            {
                errors.Add($"{surfaceName}: {ex.Message}");
            }
        }
    }

    private static void ValidateDecodeOptions(string name, DecodeOptionsDefinition? options, List<string> errors)
    {
        if (options is null)
            return;

        foreach (var (key, value) in options.Limits ?? new Dictionary<string, long>(StringComparer.Ordinal))
        {
            if (!AllowedLimits.Contains(key))
            {
                errors.Add($"{name}: unknown resource limit '{key}' (allowed: {string.Join(", ", AllowedLimits)}).");
            }

            if (value <= 0)
            {
                errors.Add($"{name}: resource limit '{key}' must be positive.");
            }
        }

        if (options.FrameLimit is <= 0)
        {
            errors.Add($"{name}: decodeOptions.frameLimit must be positive.");
        }
    }

    private static void ValidateReference(string name, FixtureReference reference, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(reference.Description))
        {
            errors.Add($"{name}: reference.description is required.");
        }

        switch (reference.Method)
        {
            case FixtureReference.HandComputed:
                break;
            case FixtureReference.Decoded:
                if (string.IsNullOrWhiteSpace(reference.Decoder) || string.IsNullOrWhiteSpace(reference.Backend) || string.IsNullOrWhiteSpace(reference.Command))
                {
                    errors.Add($"{name}: decoded references must declare the decoder (tool and version), the actual backend and the exact command.");
                }

                break;
            default:
                errors.Add($"{name}: invalid reference method '{reference.Method}' (allowed: {FixtureReference.HandComputed}, {FixtureReference.Decoded}).");
                break;
        }

        foreach (var check in reference.CrossChecks ?? [])
        {
            if (string.IsNullOrWhiteSpace(check.Decoder))
            {
                errors.Add($"{name}: cross-checks must name the decoder.");
            }

            if (!AllowedCrossCheckResults.Contains(check.Result))
            {
                errors.Add($"{name}: invalid cross-check result '{check.Result}' (allowed: {string.Join(", ", AllowedCrossCheckResults)}).");
            }

            if ((check.Result is FixtureCrossCheck.Differs or FixtureCrossCheck.Equivalent || check.ExcludedFromTolerance == true) && string.IsNullOrWhiteSpace(check.Notes))
            {
                errors.Add($"{name}: cross-check with {check.Decoder} must explain its '{check.Result}' result in notes; disagreements are documented, never hidden.");
            }
        }
    }

    private static void ValidateExpectation(string name, FixtureEntry entry, FixtureExpectation expected, ComparisonPolicy? policy, FullPath root, HashSet<string> referencedFiles, List<string> errors)
    {
        if (expected.Width <= 0 || expected.Height <= 0)
        {
            errors.Add($"{name}: expected dimensions must be positive.");
            return;
        }

        if (!AllowedPixelFormats.Contains(expected.PixelFormat))
        {
            errors.Add($"{name}: invalid pixelFormat '{expected.PixelFormat}' (allowed: {string.Join(", ", AllowedPixelFormats)}).");
        }

        if (expected.ColorModel is not null && !AllowedColorModels.Contains(expected.ColorModel))
        {
            errors.Add($"{name}: invalid colorModel '{expected.ColorModel}' (allowed: {string.Join(", ", AllowedColorModels)}).");
        }

        // AV1 and HEVC samples are 8, 10 or 12 bits wide; JPEG XL and JPEG 2000 samples have any width, the fixtures use
        // the same ones; JPEG samples are 8 or 12 bits wide, and those of a lossless JPEG file 2 to 16 bits wide
        if (expected.BitsPerComponent is not null and not (1 or 2 or 4 or 8 or 16) && !(entry.Format is "avif" or "heic" or "jxl" or "jp2" && expected.BitsPerComponent is 10 or 12) && !(entry.Format is "jpeg" && expected.BitsPerComponent is >= 2 and <= 16) && !(entry.Format is "exr" or "hdr" or "psd" or "dng" or "jxr" or "dds" && expected.BitsPerComponent is 32) && !(entry.Format is "dpx" && expected.BitsPerComponent is 10 or 12 or 32) && !(entry.Format is "cin" && expected.BitsPerComponent is >= 1 and <= 16))
        {
            errors.Add($"{name}: invalid bitsPerComponent {expected.BitsPerComponent}.");
        }

        if (expected.Cicp is { } cicp)
        {
            if (entry.Format is not ("avif" or "heic" or "jxl" or "exr" or "hdr" or "dds" or "dpx"))
            {
                errors.Add($"{name}: only AVIF, JPEG XL, OpenEXR, Radiance HDR and DDS (the _SRGB formats) inputs declare a CICP color description (and HEIC ones, which share the container of AVIF).");
            }

            if (cicp.ColorPrimaries is < 0 or > 255 || cicp.TransferCharacteristics is < 0 or > 255 || cicp.MatrixCoefficients is < 0 or > 255)
            {
                errors.Add($"{name}: the CICP code points are 8-bit values.");
            }
        }

        if (expected.ContentLightLevel is { } lightLevel)
        {
            if (entry.Format is not "avif")
            {
                errors.Add($"{name}: only AVIF inputs declare a content light level.");
            }

            if (lightLevel.MaxContentLightLevel is < 0 or > ushort.MaxValue || lightLevel.MaxPictureAverageLightLevel is < 0 or > ushort.MaxValue)
            {
                errors.Add($"{name}: the light levels are 16-bit values.");
            }
        }

        if (expected.MasteringDisplay is { } display)
        {
            if (entry.Format is not "avif")
            {
                errors.Add($"{name}: only AVIF inputs declare a mastering display color volume.");
            }

            foreach (var chromaticity in new[] { display.Red, display.Green, display.Blue, display.WhitePoint })
            {
                if (chromaticity.Count != 2 || chromaticity.Any(value => value is < 0 or > ushort.MaxValue))
                {
                    errors.Add($"{name}: a chromaticity of the mastering display is two 16-bit values.");
                }
            }

            if (display.MaxLuminance is < 0 or > uint.MaxValue || display.MinLuminance is < 0 or > uint.MaxValue)
            {
                errors.Add($"{name}: the luminances of the mastering display are 32-bit values.");
            }
        }

        if (expected.PixelAspectRatio is { } pixelAspectRatio)
        {
            if (entry.Format is not ("avif" or "dpx" or "png" or "gif"))
            {
                errors.Add($"{name}: only AVIF, DPX, PNG and GIF inputs declare a pixel aspect ratio.");
            }

            if (pixelAspectRatio.HorizontalSpacing is < 1 or > uint.MaxValue || pixelAspectRatio.VerticalSpacing is < 1 or > uint.MaxValue)
            {
                errors.Add($"{name}: the terms of the pixel aspect ratio are positive 32-bit values.");
            }
        }

        if (expected.Orientation is < 1 or > 8)
        {
            errors.Add($"{name}: orientation must be an EXIF orientation value (1-8).");
        }

        if (!AllowedIccProfiles.Contains(expected.IccProfile))
        {
            errors.Add($"{name}: invalid iccProfile '{expected.IccProfile}' (allowed: {string.Join(", ", AllowedIccProfiles)}).");
        }

        if (expected.TransferFunction is { } transfer && !AllowedTransferFunctions.Contains(transfer))
        {
            errors.Add($"{name}: invalid transferFunction '{transfer}' (allowed: {string.Join(", ", AllowedTransferFunctions)}).");
        }
        else if (expected.EffectiveTransferFunction == "linear" && entry.Format is not ("qoi" or "jxl" or "exr" or "hdr" or "psd" or "dng" or "jxr" or "dds" or "dpx"))
        {
            errors.Add($"{name}: only QOI inputs (colorspace 1), JPEG XL inputs (a linear transfer function with the sRGB primaries), OpenEXR inputs (BT.709 chromaticities), Radiance HDR inputs, 32-bit PSD inputs without ICC profile, DNG inputs (their rendering), JPEG XR inputs of fixed-point or floating-point samples and DDS inputs of floating-point formats declare linear samples.");
        }

        if (expected.Frames.Count == 0)
        {
            errors.Add($"{name}: an image has at least one displayed frame.");
        }

        if (expected.FrameCount != expected.Frames.Count)
        {
            errors.Add($"{name}: frameCount {expected.FrameCount} does not match the {expected.Frames.Count} expected frames.");
        }

        ValidateAnimation(name, entry, expected, errors);
        ValidateMetadata(name, entry, expected, errors);

        HashSet<string>? layouts = null;
        var buffers = new List<(string Frame, RawPixelBuffer Buffer)>();
        for (var i = 0; i < expected.Frames.Count; i++)
        {
            var frame = expected.Frames[i];
            var frameName = $"{name} frame {i.ToString(CultureInfo.InvariantCulture)}";
            if (!RationalDuration.TryParse(frame.Duration, out var duration))
            {
                errors.Add($"{frameName}: duration '{frame.Duration}' must be an exact non-negative rational 'numerator/denominator' with a positive denominator.");
            }
            else
            {
                ValidateEncodedDelay(frameName, entry, expected, frame, duration, errors);
            }

            ValidateBuffers(frameName, frame, expected, root, referencedFiles, ref layouts, buffers, errors);
        }

        if (expected.Poster is { } poster)
        {
            if (poster.Duration is not null)
            {
                errors.Add($"{name} poster: a poster is not part of the animation and has no duration.");
            }

            ValidateBuffers($"{name} poster", poster, expected, root, referencedFiles, ref layouts, buffers, errors);
        }

        if (layouts is not null && expected.PixelFormat is "Rgba64" or "Gray16" or "La32" or "Rgb48" && !layouts.Any(layout => RawPixelLayout.TryParse(layout, out var parsed) && parsed.BytesPerSample == 2))
        {
            errors.Add($"{name}: 16-bit fixtures ({expected.PixelFormat}) must provide a 16-bit reference layout so low bits are compared exactly.");
        }

        if (policy is { IsExact: false })
        {
            foreach (var (frame, buffer) in buffers)
            {
                var undetectable = FindUndetectableDefects(buffer, policy);
                if (undetectable.Count > 0)
                {
                    errors.Add($"{frame} ({buffer.Layout}): the tolerance policy cannot detect {string.Join(", ", undetectable)} of this reference; tighten the policy or use a more discriminating pattern.");
                }
            }
        }
    }

    // Independent timing conventions: GIF hundredths d -> d/100; APNG num/den with den 0 -> num/100;
    // WebP ANMF milliseconds m -> m/1000
    private static void ValidateEncodedDelay(string frameName, FixtureEntry entry, FixtureExpectation expected, FrameExpectation frame, RationalDuration duration, List<string> errors)
    {
        if (frame.EncodedDelay is not { } delay)
        {
            // An image that the edit list of an AVIF track shows for a part of its duration has no delay field of its
            // own: its duration is derived from the edits, and the fixture says so
            if (entry.Format is "avif" && entry.HasFeature("avif.seq.partialDurations"))
                return;

            if (expected.Animation is not null && (entry.Format is "png" or "webp" or "avif" or "heic" or "jxl" || duration != RationalDuration.Zero))
            {
                errors.Add($"{frameName}: frames of animated inputs must record the encoded delay field (encodedDelay).");
            }

            return;
        }

        RationalDuration expectedDuration;
        if (delay.IsApng && entry.Format == "png")
        {
            if (delay.Numerator is < 0 or > ushort.MaxValue || delay.Denominator is < 0 or > ushort.MaxValue)
            {
                errors.Add($"{frameName}: encoded APNG delay fields are 16-bit values.");
                return;
            }

            expectedDuration = RationalDuration.Create(delay.Numerator!.Value, delay.Denominator == 0 ? 100 : delay.Denominator!.Value);
        }
        else if (delay.IsGif && entry.Format == "gif")
        {
            if (delay.Hundredths is < 0 or > ushort.MaxValue)
            {
                errors.Add($"{frameName}: the encoded GIF delay is a 16-bit value.");
                return;
            }

            expectedDuration = RationalDuration.Create(delay.Hundredths!.Value, 100);
        }
        else if (delay.IsWebP && entry.Format == "webp")
        {
            if (delay.Milliseconds is < 0 or > 0xFFFFFF)
            {
                errors.Add($"{frameName}: the encoded WebP frame duration is a 24-bit value.");
                return;
            }

            expectedDuration = RationalDuration.Create(delay.Milliseconds!.Value, 1000);
        }
        else if (delay.IsAvif && entry.Format is "avif" or "heic")
        {
            // The duration of a sample (of an image, when composition offsets reorder the samples of an HEIC sequence) over
            // the time scale of its media, both 32-bit fields
            if (delay.SampleDelta is < 0 or > uint.MaxValue || delay.Timescale is <= 0 or > uint.MaxValue)
            {
                errors.Add($"{frameName}: the sample delta and the time scale of an AVIF image sequence are 32-bit values, and the time scale is not zero.");
                return;
            }

            expectedDuration = RationalDuration.Create(delay.SampleDelta!.Value, delay.Timescale!.Value);
        }
        else if (delay.IsJpegXl && entry.Format == "jxl")
        {
            // The duration of a frame in ticks (a 32-bit field) and the ticks per second of the animation: a numerator of
            // 1 to 2^30 over a denominator of 1 to 1024
            if (delay.Ticks is < 0 or > uint.MaxValue || delay.TicksPerSecondNumerator is < 1 or > (1L << 30) || delay.TicksPerSecondDenominator is < 1 or > 1024)
            {
                errors.Add($"{frameName}: the duration of a JPEG XL frame is a 32-bit number of ticks, and the ticks per second are 1 to 2^30 over 1 to 1024.");
                return;
            }

            expectedDuration = RationalDuration.Create(delay.Ticks!.Value * delay.TicksPerSecondDenominator!.Value, delay.TicksPerSecondNumerator!.Value);
        }
        else
        {
            errors.Add($"{frameName}: encodedDelay must be {{numerator, denominator}} for APNG, {{hundredths}} for GIF, {{milliseconds}} for WebP, {{sampleDelta, timescale}} for AVIF or {{ticks, ticksPerSecondNumerator, ticksPerSecondDenominator}} for JPEG XL, matching the fixture format '{entry.Format}'.");
            return;
        }

        if (expectedDuration != duration)
        {
            errors.Add($"{frameName}: encoded delay {delay} means {expectedDuration} s, not {duration} s.");
        }
    }

    private static void ValidateMetadata(string name, FixtureEntry entry, FixtureExpectation expected, List<string> errors)
    {
        if (expected.Resolution is { } resolution)
        {
            var encoded = resolution.Encoded;
            if (!AllowedResolutionUnits.Contains(encoded.Unit) || encoded.X <= 0 || encoded.Y <= 0)
            {
                errors.Add($"{name}: resolution.encoded must have a unit in ({string.Join(", ", AllowedResolutionUnits)}) and positive densities.");
            }
            else
            {
                var allowedUnits = entry.Format switch
                {
                    // The capture resolution box of a JP2 file holds two fractions with a decimal exponent: the fixtures use
                    // a whole number of grid points per meter
                    "png" or "bmp" or "jp2" => [ResolutionExpectation.Meter],
                    "jpeg" => new[] { ResolutionExpectation.Inch, ResolutionExpectation.Centimeter },

                    // The resolution resource of a PSD file holds pixels per inch, whatever unit Photoshop displays
                    "psd" => [ResolutionExpectation.Inch],

                    // The tags of a JPEG XR file hold pixels per inch: the fixtures use whole numbers
                    "jxr" => [ResolutionExpectation.Inch],
                    _ => [],
                };
                if (!allowedUnits.Contains(encoded.Unit, StringComparer.Ordinal))
                {
                    errors.Add($"{name}: a {entry.Format} input cannot encode a resolution in '{encoded.Unit}'.");
                }

                // Exact IEEE conversion of the encoded integers: no tolerance
                if (resolution.HorizontalDpi != ResolutionExpectation.ToDpi(encoded.Unit, encoded.X) || resolution.VerticalDpi != ResolutionExpectation.ToDpi(encoded.Unit, encoded.Y))
                {
                    errors.Add(string.Create(CultureInfo.InvariantCulture, $"{name}: resolution {resolution.HorizontalDpi}x{resolution.VerticalDpi} dpi does not match the encoded {encoded.X}x{encoded.Y} per {encoded.Unit}."));
                }
            }

            if (!double.IsFinite(resolution.HorizontalDpi) || !double.IsFinite(resolution.VerticalDpi) || resolution.HorizontalDpi <= 0 || resolution.VerticalDpi <= 0)
            {
                errors.Add($"{name}: resolutions are positive finite dots per inch.");
            }
        }

        var profiles = expected.Profiles;
        foreach (var (profileName, profile) in new[] { ("icc", profiles.Icc), ("exif", profiles.Exif), ("xmp", profiles.Xmp) })
        {
            if (profile is null)
                continue;

            if (!Sha256Regex().IsMatch(profile.Sha256) || profile.Length <= 0)
            {
                errors.Add($"{name}: profiles.{profileName} must have a lowercase SHA-256 and a positive length.");
            }

            if (entry.Format is "gif" or "qoi")
            {
                errors.Add($"{name}: {entry.Format} inputs cannot carry a {profileName} payload the library preserves.");
            }
        }

        if ((expected.IccProfile == "none") != (profiles.Icc is null))
        {
            errors.Add($"{name}: iccProfile '{expected.IccProfile}' is inconsistent with profiles.icc ({(profiles.Icc is null ? "absent" : "present")}).");
        }

        // The orientation of an AVIF or HEIC input comes from its irot and imir properties, the one of a JPEG XL input from
        // its image header, the one of a DNG input from the Orientation tag of IFD 0, the one of a JPEG XR input from its spatial transformation, and the one of a DPX or Cineon input
        // from its orientation code, never from their EXIF payload
        if (expected.Orientation != 1 && profiles.Exif is null && entry.Format is not ("avif" or "heic" or "jxl" or "dng" or "jxr" or "dpx" or "cin"))
        {
            errors.Add($"{name}: orientation {expected.Orientation} can only come from an EXIF payload (profiles.exif).");
        }

        foreach (var text in expected.Text)
        {
            if (string.IsNullOrEmpty(text.Keyword))
            {
                errors.Add($"{name}: text entries must have a keyword.");
            }
            else if (entry.Format is "gif" or "jpeg" && (text.Keyword != "Comment" || text.LanguageTag is not null || text.TranslatedKeyword is not null))
            {
                errors.Add($"{name}: {entry.Format} text entries are comments (keyword 'Comment', no language tag or translated keyword).");
            }
            else if (entry.Format == "webp")
            {
                errors.Add($"{name}: WebP has no text chunk.");
            }
            else if (entry.Format is "avif" or "heic")
            {
                errors.Add($"{name}: no text of an {(entry.Format == "avif" ? "AVIF" : "HEIC")} file is read.");
            }
            else if (entry.Format == "jxl")
            {
                errors.Add($"{name}: no text of a JPEG XL file is read.");
            }
            else if (entry.Format == "jp2")
            {
                errors.Add($"{name}: no text of a JPEG 2000 file is read.");
            }
            else if (entry.Format == "qoi")
            {
                errors.Add($"{name}: QOI stores no metadata.");
            }
        }
    }

    private static void ValidateAnimation(string name, FixtureEntry entry, FixtureExpectation expected, List<string> errors)
    {
        var animation = expected.Animation;
        if (animation is null)
        {
            if (expected.Frames.Count > 1 || expected.Poster is not null)
            {
                errors.Add($"{name}: images with several frames or a poster are animated and must declare 'animation'.");
            }

            return;
        }

        if (animation.TotalPlays is <= 0)
        {
            errors.Add($"{name}: totalPlays counts all plays (>= 1) or is null for infinite.");
        }

        if (animation.EditList is not null && entry.Format is not ("avif" or "heic"))
        {
            errors.Add($"{name}: only AVIF image sequences have an edit list (and HEIC ones).");
        }

        if (expected.Poster is not null && !entry.HasFeature("apng"))
        {
            errors.Add($"{name}: only APNG inputs can have a separate poster.");
        }

        // Independent metadata conventions: the normalized value must match the encoded field
        if (entry.Format == "png")
        {
            if (animation.EncodedLoopValue is not { } plays)
            {
                errors.Add($"{name}: APNG fixtures must record the encoded acTL num_plays (encodedLoopValue).");
            }
            else if (animation.TotalPlays != (plays == 0 ? null : plays))
            {
                errors.Add($"{name}: APNG num_plays {plays} means totalPlays {(plays == 0 ? "null (infinite)" : plays.ToString(CultureInfo.InvariantCulture))}, not {Format(animation.TotalPlays)}.");
            }
        }
        else if (entry.Format == "gif")
        {
            int? expectedPlays = animation.EncodedLoopValue switch
            {
                null => 1,
                0 => null,
                var loops => loops + 1,
            };
            if (animation.TotalPlays != expectedPlays)
            {
                errors.Add($"{name}: GIF loop field {Format(animation.EncodedLoopValue)} means totalPlays {Format(expectedPlays)} (NETSCAPE2.0 stores repetitions; absent means played once), not {Format(animation.TotalPlays)}.");
            }
        }

        else if (entry.Format == "webp")
        {
            // ANIM loop count: the total number of plays, 0 is infinite (WebP container specification)
            if (animation.EncodedLoopValue is not { } loops)
            {
                errors.Add($"{name}: animated WebP fixtures must record the encoded ANIM loop count (encodedLoopValue).");
            }
            else if (animation.TotalPlays != (loops == 0 ? null : loops))
            {
                errors.Add($"{name}: WebP loop count {loops} means totalPlays {(loops == 0 ? "null (infinite)" : loops.ToString(CultureInfo.InvariantCulture))}, not {Format(animation.TotalPlays)}.");
            }
        }

        else if (entry.Format is "avif" or "heic")
        {
            // The plays of an image sequence come from the edit list of its track and the duration of its track header
            if (animation.EncodedLoopValue is not null)
            {
                errors.Add($"{name}: an {(entry.Format == "avif" ? "AVIF" : "HEIC")} image sequence has no loop field; record its edit list (editList).");
            }

            var expectedPlays = EditListExpectation.GetTotalPlays(animation.EditList);
            if (animation.TotalPlays != expectedPlays)
            {
                errors.Add($"{name}: the edit list of the sequence means totalPlays {Format(expectedPlays)} (none: forever; not repeating: once; repeating: the track duration over the edit duration, rounded up, forever when indefinite), not {Format(animation.TotalPlays)}.");
            }
        }

        else if (entry.Format == "jxl")
        {
            // num_loops: the total number of plays, 0 is infinite
            if (animation.EncodedLoopValue is not { } loops)
            {
                errors.Add($"{name}: animated JPEG XL fixtures must record the encoded num_loops field (encodedLoopValue).");
            }
            else if (animation.TotalPlays != (loops == 0 ? null : loops))
            {
                errors.Add($"{name}: JPEG XL num_loops {loops} means totalPlays {(loops == 0 ? "null (infinite)" : loops.ToString(CultureInfo.InvariantCulture))}, not {Format(animation.TotalPlays)}.");
            }
        }

        static string Format(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "null";
    }

    private static void ValidateBuffers(string frameName, FrameExpectation frame, FixtureExpectation expected, FullPath root, HashSet<string> referencedFiles, ref HashSet<string>? layouts, List<(string Frame, RawPixelBuffer Buffer)> buffers, List<string> errors)
    {
        if (frame.Buffers.Count == 0)
        {
            errors.Add($"{frameName}: at least one reference buffer is required.");
            return;
        }

        var frameLayouts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var descriptor in frame.Buffers)
        {
            if (!frameLayouts.Add(descriptor.Layout))
            {
                errors.Add($"{frameName}: duplicate layout '{descriptor.Layout}'.");
            }

            referencedFiles.Add(descriptor.Path);
            var descriptorErrors = RawBufferReader.ValidateDescriptor(descriptor, expected.Width, expected.Height);
            errors.AddRange(descriptorErrors.Select(error => $"{frameName}: {error}"));
            if (descriptorErrors.Count > 0)
                continue;

            if (!Sha256Regex().IsMatch(descriptor.Sha256))
            {
                errors.Add($"{frameName}: '{descriptor.Path}' has an invalid sha256 (64 lowercase hexadecimal characters expected).");
                continue;
            }

            try
            {
                buffers.Add((frameName, RawBufferReader.Read(root, descriptor)));
            }
            catch (InvalidDataException ex)
            {
                errors.Add($"{frameName}: {ex.Message}");
            }
        }

        if (layouts is null)
        {
            layouts = frameLayouts;
        }
        else if (!layouts.SetEquals(frameLayouts))
        {
            errors.Add($"{frameName}: layouts [{string.Join(", ", frameLayouts.Order(StringComparer.Ordinal))}] differ from the other frames [{string.Join(", ", layouts.Order(StringComparer.Ordinal))}]; every frame and the poster provide the same layouts.");
        }
    }

    private static void ValidateAv1Vectors(Av1VectorSet vectors, FullPath root, HashSet<string> ids, HashSet<string> referencedFiles, List<string> errors)
    {
        const string Section = "av1Vectors";
        if (string.IsNullOrWhiteSpace(vectors.Generator.Script) || string.IsNullOrWhiteSpace(vectors.Generator.Command) || vectors.Generator.Tools.Count == 0)
        {
            errors.Add($"{Section}: the generator must record its script, its command and its pinned tools.");
        }

        if (string.IsNullOrWhiteSpace(vectors.PlaneDigest))
        {
            errors.Add($"{Section}: planeDigest must define the byte layout of a plane digest.");
        }

        if (string.IsNullOrWhiteSpace(vectors.HeaderParser.Name) || string.IsNullOrWhiteSpace(vectors.HeaderParser.Command))
        {
            errors.Add($"{Section}: the header parser must be named with its command.");
        }

        if (vectors.Decoders.Any(decoder => string.IsNullOrWhiteSpace(decoder.Name) || string.IsNullOrWhiteSpace(decoder.Command)))
        {
            errors.Add($"{Section}: every decoder must be named with its command.");
        }

        if (vectors.Decoders.Select(decoder => decoder.Name).Distinct(StringComparer.Ordinal).Count() < 2)
        {
            errors.Add($"{Section}: plane digests need at least two distinct independent decoders; a digest from a single decoder is not a reference.");
        }

        foreach (var entry in vectors.Entries)
        {
            var name = $"AV1 vector '{entry.Id}'";
            if (!IdRegex().IsMatch(entry.Id) || !entry.Id.StartsWith(Av1VectorPrefix, StringComparison.Ordinal))
            {
                errors.Add($"{name}: invalid id (allowed: '{Av1VectorPrefix}' followed by lowercase letters, digits, '-', '_', '.', '/').");
            }

            if (!ids.Add(entry.Id))
            {
                errors.Add($"{name}: duplicate id.");
            }

            if (entry.Features.Count == 0 || entry.Features.Any(string.IsNullOrWhiteSpace) || entry.Features.Distinct(StringComparer.Ordinal).Count() != entry.Features.Count)
            {
                errors.Add($"{name}: features must be present, non-empty and unique.");
            }

            ValidateProvenance(name, entry.Provenance, errors);
            if (entry.Provenance.Commands is not { Count: > 0 })
            {
                errors.Add($"{name}: the encoder command must be recorded ('commands').");
            }

            if (!entry.Input.Path.StartsWith(Av1VectorPrefix, StringComparison.Ordinal) || !entry.Input.Path.EndsWith(".obu", StringComparison.Ordinal))
            {
                errors.Add($"{name}: the input '{entry.Input.Path}' must be a raw OBU stream '{Av1VectorPrefix}*.obu'.");
            }

            if (referencedFiles.Contains(entry.Input.Path))
            {
                errors.Add($"{name}: the input '{entry.Input.Path}' is already used by another entry.");
            }

            ValidateFile(name, entry.Input, root, referencedFiles, errors);

            if (!AllowedAv1BitDepths.Contains(entry.BitDepth))
            {
                errors.Add($"{name}: invalid bitDepth {entry.BitDepth.ToString(CultureInfo.InvariantCulture)} (allowed: {string.Join(", ", AllowedAv1BitDepths.Order())}).");
            }

            if (!AllowedAv1Subsamplings.Contains(entry.Subsampling))
            {
                errors.Add($"{name}: invalid subsampling '{entry.Subsampling}' (allowed: {string.Join(", ", AllowedAv1Subsamplings.Order(StringComparer.Ordinal))}).");
            }

            if (string.IsNullOrWhiteSpace(entry.PixelFormat))
            {
                errors.Add($"{name}: pixelFormat is required.");
            }

            if (entry.Frames.Count == 0)
            {
                errors.Add($"{name}: a vector has at least one output frame.");
            }

            if (entry.FrameCount != entry.Frames.Count)
            {
                errors.Add($"{name}: frameCount {entry.FrameCount.ToString(CultureInfo.InvariantCulture)} does not match the {entry.Frames.Count.ToString(CultureInfo.InvariantCulture)} frames.");
            }

            for (var i = 0; i < entry.Frames.Count; i++)
            {
                var frame = entry.Frames[i];
                var frameName = $"{name} frame {i.ToString(CultureInfo.InvariantCulture)}";
                if (frame.Width <= 0 || frame.Height <= 0)
                {
                    errors.Add($"{frameName}: dimensions must be positive.");
                }

                if (frame.Planes.Count != entry.PlaneCount)
                {
                    errors.Add($"{frameName}: {frame.Planes.Count.ToString(CultureInfo.InvariantCulture)} plane digests, {entry.PlaneCount.ToString(CultureInfo.InvariantCulture)} expected for {entry.Subsampling}.");
                }

                if (frame.Planes.Any(digest => !Sha256Regex().IsMatch(digest)))
                {
                    errors.Add($"{frameName}: plane digests are SHA-256 hashes (64 lowercase hexadecimal characters).");
                }
            }
        }
    }

    private static void ValidateHevcVectors(HevcVectorSet vectors, FullPath root, HashSet<string> ids, HashSet<string> referencedFiles, List<string> errors)
    {
        const string Section = "hevcVectors";
        if (string.IsNullOrWhiteSpace(vectors.Generator.Script) || string.IsNullOrWhiteSpace(vectors.Generator.Command) || vectors.Generator.Tools.Count == 0)
        {
            errors.Add($"{Section}: the generator must record its script, its command and its pinned tools.");
        }

        if (string.IsNullOrWhiteSpace(vectors.PlaneDigest))
        {
            errors.Add($"{Section}: planeDigest must define the byte layout of a plane digest.");
        }

        if (string.IsNullOrWhiteSpace(vectors.PictureHash))
        {
            errors.Add($"{Section}: pictureHash must define the picture hashes of the frames.");
        }

        if (string.IsNullOrWhiteSpace(vectors.HeaderParser.Name) || string.IsNullOrWhiteSpace(vectors.HeaderParser.Command))
        {
            errors.Add($"{Section}: the header parser must be named with its command.");
        }

        if (vectors.Decoders.Any(decoder => string.IsNullOrWhiteSpace(decoder.Id) || string.IsNullOrWhiteSpace(decoder.Name) || string.IsNullOrWhiteSpace(decoder.Command)))
        {
            errors.Add($"{Section}: every decoder must have an id, a name and its command.");
        }

        var decoders = vectors.Decoders.Select(decoder => decoder.Id ?? "").ToHashSet(StringComparer.Ordinal);
        if (decoders.Count != vectors.Decoders.Count || vectors.Decoders.Select(decoder => decoder.Name).Distinct(StringComparer.Ordinal).Count() != vectors.Decoders.Count)
        {
            errors.Add($"{Section}: the decoders must be distinct.");
        }

        if (decoders.Count < 2)
        {
            errors.Add($"{Section}: plane digests need at least two distinct independent decoders; a digest from a single decoder is not a reference.");
        }

        foreach (var entry in vectors.Entries)
        {
            var name = $"HEVC vector '{entry.Id}'";
            if (!IdRegex().IsMatch(entry.Id) || !entry.Id.StartsWith(HevcVectorPrefix, StringComparison.Ordinal))
            {
                errors.Add($"{name}: invalid id (allowed: '{HevcVectorPrefix}' followed by lowercase letters, digits, '-', '_', '.', '/').");
            }

            if (!ids.Add(entry.Id))
            {
                errors.Add($"{name}: duplicate id.");
            }

            if (entry.Features.Count == 0 || entry.Features.Any(string.IsNullOrWhiteSpace) || entry.Features.Distinct(StringComparer.Ordinal).Count() != entry.Features.Count)
            {
                errors.Add($"{name}: features must be present, non-empty and unique.");
            }

            ValidateHevcFeatures(name, entry, errors);
            ValidateProvenance(name, entry.Provenance, errors);
            if (entry.Provenance.Commands is not { Count: > 0 })
            {
                errors.Add($"{name}: the encoder command must be recorded ('commands').");
            }

            if (!entry.Input.Path.StartsWith(HevcVectorPrefix, StringComparison.Ordinal) || !entry.Input.Path.EndsWith(".hevc", StringComparison.Ordinal))
            {
                errors.Add($"{name}: the input '{entry.Input.Path}' must be a raw byte stream '{HevcVectorPrefix}*.hevc'.");
            }

            if (referencedFiles.Contains(entry.Input.Path))
            {
                errors.Add($"{name}: the input '{entry.Input.Path}' is already used by another entry.");
            }

            ValidateFile(name, entry.Input, root, referencedFiles, errors);

            if (!AllowedHevcBitDepths.Contains(entry.BitDepth) || (entry.BitDepthChroma is { } chromaDepth && (!AllowedHevcBitDepths.Contains(chromaDepth) || chromaDepth == entry.BitDepth)))
            {
                errors.Add($"{name}: invalid bitDepth {entry.BitDepth.ToString(CultureInfo.InvariantCulture)} or bitDepthChroma (allowed: {string.Join(", ", AllowedHevcBitDepths.Order())}; bitDepthChroma only when it differs).");
            }

            if (!AllowedHevcChromaFormats.Contains(entry.ChromaFormat))
            {
                errors.Add($"{name}: invalid chromaFormat '{entry.ChromaFormat}' (allowed: {string.Join(", ", AllowedHevcChromaFormats.Order(StringComparer.Ordinal))}).");
            }

            if (string.IsNullOrWhiteSpace(entry.PixelFormat))
            {
                errors.Add($"{name}: pixelFormat is required.");
            }

            if (!AllowedHevcOutputOrders.Contains(entry.OutputOrder))
            {
                errors.Add($"{name}: invalid outputOrder '{entry.OutputOrder}' (allowed: {string.Join(", ", AllowedHevcOutputOrders.Order(StringComparer.Ordinal))}).");
            }

            if (entry.Frames.Count == 0)
            {
                errors.Add($"{name}: a vector has at least one output picture.");
            }

            if (entry.FrameCount != entry.Frames.Count)
            {
                errors.Add($"{name}: frameCount {entry.FrameCount.ToString(CultureInfo.InvariantCulture)} does not match the {entry.Frames.Count.ToString(CultureInfo.InvariantCulture)} frames.");
            }

            if (entry.PictureCount < entry.Frames.Count)
            {
                errors.Add($"{name}: pictureCount {entry.PictureCount.ToString(CultureInfo.InvariantCulture)} is less than the {entry.Frames.Count.ToString(CultureInfo.InvariantCulture)} output pictures.");
            }

            // The decoders: each one either agrees or is left out with a reason, and two of them make a digest
            var agreement = entry.Decoders;
            var excluded = agreement.Excluded.Select(exclusion => exclusion.Decoder).ToList();
            if (agreement.Agree.Concat(excluded).Any(decoder => !decoders.Contains(decoder)) || agreement.Agree.Concat(excluded).Distinct(StringComparer.Ordinal).Count() != decoders.Count
                || agreement.Agree.Count + excluded.Count != decoders.Count)
            {
                errors.Add($"{name}: every decoder of the section ({string.Join(", ", decoders.Order(StringComparer.Ordinal))}) must either agree or be excluded, once.");
            }

            if (agreement.Agree.Count == 0)
            {
                errors.Add($"{name}: no decoder decodes the stream as recorded.");
            }

            foreach (var exclusion in agreement.Excluded)
            {
                if (!AllowedHevcOutcomes.Contains(exclusion.Outcome) || string.IsNullOrWhiteSpace(exclusion.Reason) || string.IsNullOrWhiteSpace(exclusion.Observed))
                {
                    errors.Add($"{name}: the excluded decoder '{exclusion.Decoder}' needs an outcome ({string.Join(", ", AllowedHevcOutcomes.Order(StringComparer.Ordinal))}), a reason and what was observed.");
                }
            }

            // A stream without digests is one the library rejects: nothing has to be compared with its pictures
            var unsupported = entry.Features.Any(feature => feature.StartsWith("hevc.unsupported=", StringComparison.Ordinal));
            if (!entry.HasDigests && !unsupported)
            {
                errors.Add($"{name}: plane digests need two decoders that agree; a digest from a single decoder is not a reference (only a vector tagged 'hevc.unsupported' may have none).");
            }

            var hash = entry.PictureHash;
            if (!AllowedHevcPictureHashes.Contains(hash.Type))
            {
                errors.Add($"{name}: invalid picture hash type '{hash.Type}' (allowed: {string.Join(", ", AllowedHevcPictureHashes.Order(StringComparer.Ordinal))}).");
            }

            if (hash.VerifiedBy.Count == 0 || hash.VerifiedBy.Any(decoder => !agreement.Agree.Contains(decoder, StringComparer.Ordinal)) || hash.VerifiedBy.Distinct(StringComparer.Ordinal).Count() != hash.VerifiedBy.Count)
            {
                errors.Add($"{name}: the picture hashes must be verified by at least one of the decoders that agree.");
            }

            var decodeOrders = new HashSet<int>();
            for (var i = 0; i < entry.Frames.Count; i++)
            {
                var frame = entry.Frames[i];
                var frameName = $"{name} frame {i.ToString(CultureInfo.InvariantCulture)}";
                if (frame.Width <= 0 || frame.Height <= 0)
                {
                    errors.Add($"{frameName}: dimensions must be positive.");
                }

                if (frame.DecodeOrder < 0 || frame.DecodeOrder >= entry.PictureCount || !decodeOrders.Add(frame.DecodeOrder))
                {
                    errors.Add($"{frameName}: decodeOrder must be the index of one coded picture of the stream, used once.");
                }

                if (frame.Planes.Count != (entry.HasDigests ? entry.PlaneCount : 0))
                {
                    errors.Add(entry.HasDigests
                        ? $"{frameName}: {frame.Planes.Count.ToString(CultureInfo.InvariantCulture)} plane digests, {entry.PlaneCount.ToString(CultureInfo.InvariantCulture)} expected for {entry.ChromaFormat}."
                        : $"{frameName}: plane digests without two decoders that agree.");
                }

                if (frame.Planes.Any(digest => !Sha256Regex().IsMatch(digest)))
                {
                    errors.Add($"{frameName}: plane digests are SHA-256 hashes (64 lowercase hexadecimal characters).");
                }

                if (frame.Hash.Count != entry.PlaneCount || frame.Hash.Any(value => value.Length != hash.HexLength || !LowerHexRegex().IsMatch(value)))
                {
                    errors.Add($"{frameName}: the picture hash has one lowercase hexadecimal value of {hash.HexLength.ToString(CultureInfo.InvariantCulture)} characters per colour component ({entry.PlaneCount.ToString(CultureInfo.InvariantCulture)} for {entry.ChromaFormat}).");
                }
            }

            var reordered = !entry.Frames.Select(frame => frame.DecodeOrder).SequenceEqual(entry.Frames.Select(frame => frame.DecodeOrder).Order());
            if (AllowedHevcOutputOrders.Contains(entry.OutputOrder) && reordered != (entry.OutputOrder == HevcVectorEntry.ReorderedOrder))
            {
                errors.Add($"{name}: outputOrder '{entry.OutputOrder}' does not match the decoding order of the frames.");
            }
        }
    }

    /// <summary>The features of an HEVC vector use the documented vocabulary, and say what the other fields of the entry say.</summary>
    private static void ValidateHevcFeatures(string name, HevcVectorEntry entry, List<string> errors)
    {
        foreach (var feature in entry.Features)
        {
            var separator = feature.IndexOf('=', StringComparison.Ordinal);
            var key = separator < 0 ? feature : feature[..separator];
            if (!AllowedHevcFeatureKeys.Contains(key))
            {
                errors.Add($"{name}: unknown feature key '{key}'. A new key is added to the validator and to the 'HEVC vector features' table of the fixtures README.");
                continue;
            }

            if (separator >= 0 && AllowedHevcFeatureValues.TryGetValue(key, out var allowed))
            {
                foreach (var value in feature[(separator + 1)..].Split(','))
                {
                    if (!allowed.Contains(value))
                    {
                        errors.Add($"{name}: invalid value '{value}' of the feature '{key}' (allowed: {string.Join(", ", allowed.Order(StringComparer.Ordinal))}).");
                    }
                }
            }
        }

        // The feature of a key is exactly the value the entry has for it, or absent
        void Require(string key, string? value, string what)
        {
            var expected = value is null ? null : key + "=" + value;
            var actual = entry.Features.FirstOrDefault(feature => feature.StartsWith(key + "=", StringComparison.Ordinal) || feature == key);
            if (!string.Equals(actual, expected, StringComparison.Ordinal))
            {
                errors.Add($"{name}: the feature '{key}' must be {(expected is null ? "absent" : $"'{expected}'")}: {what}.");
            }
        }

        var frames = entry.Frames.Count.ToString(CultureInfo.InvariantCulture);
        Require("hevc.bitDepth", entry.BitDepth.ToString(CultureInfo.InvariantCulture), "bitDepth of the entry");
        Require("hevc.bitDepthChroma", entry.BitDepthChroma?.ToString(CultureInfo.InvariantCulture), "bitDepthChroma of the entry");
        Require("hevc.chroma", entry.ChromaFormat, "chromaFormat of the entry");
        Require("hevc.pictureHash", entry.PictureHash.Type, "type of the picture hashes");
        Require("hevc.frames", entry.Frames.Count > 1 ? frames : null, $"{frames} output pictures");
        Require("hevc.outputOrder", entry.OutputOrder == HevcVectorEntry.ReorderedOrder ? HevcVectorEntry.ReorderedOrder : null, $"outputOrder is '{entry.OutputOrder}'");
        Require("hevc.matrix", entry.PixelFormat.StartsWith("gbrp", StringComparison.Ordinal) ? "identity" : null, $"pixelFormat is '{entry.PixelFormat}'");

        if (!entry.Features.Any(feature => feature.StartsWith("hevc.encoder=", StringComparison.Ordinal)))
        {
            errors.Add($"{name}: the feature 'hevc.encoder' is required.");
        }
    }

    /// <summary>
    /// Validates the color management sections: profiles (identity, provenance, license, hash) and reference conversions
    /// (profiles that exist, a defined intent, channel counts, vectors of the declared size, a justified tolerance).
    /// </summary>
    private static void ValidateColorSections(FixtureManifest manifest, FullPath root, HashSet<string> ids, HashSet<string> referencedFiles, List<string> errors)
    {
        var profiles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var profile in manifest.ColorProfiles ?? [])
        {
            var name = $"Color profile '{profile.Id}'";
            if (!IdRegex().IsMatch(profile.Id))
            {
                errors.Add($"{name}: invalid id (allowed: lowercase letters, digits, '-', '_', '.', '/').");
            }

            if (!ids.Add(profile.Id))
            {
                errors.Add($"{name}: duplicate id.");
            }

            profiles.Add(profile.Id);
            if (profile.Features is { } features && (features.Any(string.IsNullOrWhiteSpace) || features.Distinct(StringComparer.Ordinal).Count() != features.Count))
            {
                errors.Add($"{name}: features must be non-empty and unique.");
            }

            ValidateProvenance(name, profile.Provenance, errors);
            ValidateFile(name, profile.File, root, referencedFiles, errors);
        }

        foreach (var transform in manifest.ColorTransforms ?? [])
        {
            var name = $"Color transform '{transform.Id}'";
            if (!IdRegex().IsMatch(transform.Id))
            {
                errors.Add($"{name}: invalid id (allowed: lowercase letters, digits, '-', '_', '.', '/').");
            }

            if (!ids.Add(transform.Id))
            {
                errors.Add($"{name}: duplicate id.");
            }

            foreach (var (role, profile) in new[] { ("source", transform.Source), ("destination", transform.Destination) })
            {
                if (!profiles.Contains(profile))
                {
                    errors.Add($"{name}: the {role} profile '{profile}' is not in 'colorProfiles'.");
                }
            }

            if (!ColorTransformEntry.Intents.Contains(transform.Intent, StringComparer.Ordinal))
            {
                errors.Add($"{name}: invalid intent '{transform.Intent}' (allowed: {string.Join(", ", ColorTransformEntry.Intents)}).");
            }

            if (transform.Intent == ColorTransformEntry.Intents[3] && transform.BlackPointCompensation)
            {
                errors.Add($"{name}: black point compensation does not apply to the absolute colorimetric intent.");
            }

            if (transform.SourceSamples is not (null or ColorTransformEntry.NamedColorIndexSamples) || (transform.SourceSamples is not null && transform.SourceChannels != 1))
            {
                errors.Add($"{name}: invalid sourceSamples '{transform.SourceSamples}' (allowed: {ColorTransformEntry.NamedColorIndexSamples}, with one source channel).");
            }

            if (transform.SourceChannels is not (1 or 3 or 4) || transform.DestinationChannels is not (1 or 3 or 4))
            {
                errors.Add($"{name}: channel counts must be 1, 3 or 4 (source {transform.SourceChannels}, destination {transform.DestinationChannels}).");
            }

            if (transform.SampleCount <= 0)
            {
                errors.Add($"{name}: sampleCount must be positive.");
            }

            if (string.IsNullOrWhiteSpace(transform.Reference.Tool) || string.IsNullOrWhiteSpace(transform.Reference.Command) || string.IsNullOrWhiteSpace(transform.Reference.Generator))
            {
                errors.Add($"{name}: the reference must record the tool with its version, the command and the generator.");
            }

            var comparison = transform.Comparison;
            if (comparison.MaxAbsoluteError is < 0 or > ColorTransformComparison.MaximumTolerance || !(comparison.MaxMeanAbsoluteError >= 0 && comparison.MaxMeanAbsoluteError <= comparison.MaxAbsoluteError))
            {
                errors.Add($"{name}: the tolerance must be between 0 and {ColorTransformComparison.MaximumTolerance} 16-bit units, with a mean tolerance that does not exceed it.");
            }

            if (comparison.Justification.Length < 40)
            {
                errors.Add($"{name}: the tolerance needs a justification of at least 40 characters.");
            }

            ValidateFile(name, transform.Vectors, root, referencedFiles, errors);
            if (FixturePaths.TryResolve(root, transform.Vectors.Path, out _) is { } path && File.Exists(path) && transform.SampleCount > 0)
            {
                var expected = (long)transform.SampleCount * (transform.SourceChannels + transform.DestinationChannels) * 2;
                var actual = new FileInfo(path).Length;
                if (actual != expected)
                {
                    errors.Add($"{name}: '{transform.Vectors.Path}' has {actual} bytes but {expected} are declared ({transform.SampleCount} colors).");
                }
            }
        }
    }

    /// <summary>Validates the fonts: identity, provenance, files, and the conditions of the font licenses.</summary>
    private static void ValidateFonts(FixtureManifest manifest, FullPath root, HashSet<string> ids, HashSet<string> referencedFiles, List<string> errors)
    {
        var fonts = new Dictionary<string, FontEntry>(StringComparer.Ordinal);
        foreach (var font in manifest.Fonts ?? [])
        {
            fonts.TryAdd(font.Id, font);
        }

        foreach (var font in manifest.Fonts ?? [])
        {
            var name = $"Font '{font.Id}'";
            if (!IdRegex().IsMatch(font.Id))
            {
                errors.Add($"{name}: invalid id (allowed: lowercase letters, digits, '-', '_', '.', '/').");
            }

            if (!ids.Add(font.Id))
            {
                errors.Add($"{name}: duplicate id.");
            }

            if (font.Features is { } features && (features.Any(string.IsNullOrWhiteSpace) || features.Distinct(StringComparer.Ordinal).Count() != features.Count))
            {
                errors.Add($"{name}: features must be non-empty and unique.");
            }

            if (!FontEntry.AllowedFlavors.Contains(font.Flavor))
            {
                errors.Add($"{name}: invalid flavor '{font.Flavor}' (allowed: {string.Join(", ", FontEntry.AllowedFlavors)}).");
            }

            if (!FontEntry.AllowedModifications.Contains(font.Modification))
            {
                errors.Add($"{name}: invalid modification '{font.Modification}' (allowed: {string.Join(", ", FontEntry.AllowedModifications)}).");
            }

            if (font.FaceCount < 1 || (font.FaceCount > 1 && font.Flavor is not ("ttc" or "woff2")))
            {
                errors.Add($"{name}: faceCount must be 1, or more for a collection.");
            }

            // A font under a license with a Reserved Font Name cannot be modified without being renamed: it is stored
            // as published. Changing its container changes the file, so that is not allowed either.
            if (font.ReservedFontName is not null && font.Modification != "none")
            {
                errors.Add($"{name}: a font with the Reserved Font Name '{font.ReservedFontName}' must be stored unmodified.");
            }

            if (font.Modification == "container")
            {
                if (font.Original is null || font.Original == font.Id || !fonts.TryGetValue(font.Original, out var original))
                {
                    errors.Add($"{name}: a font in another container must name the font it comes from ('original').");
                }
                else if (original.ReservedFontName is not null)
                {
                    errors.Add($"{name}: the font '{original.Id}' has the Reserved Font Name '{original.ReservedFontName}' and must only be stored unmodified.");
                }
            }
            else if (font.Original is not null)
            {
                errors.Add($"{name}: 'original' is only for a font in another container.");
            }

            ValidateProvenance(name, font.Provenance, errors, isFont: true);
            ValidateFile(name, font.File, root, referencedFiles, errors);
            if (font.Vectors is { } vectors)
            {
                ValidateFile(name, vectors, root, referencedFiles, errors);
            }

            if (font.Shaping is { } shaping)
            {
                ValidateFile(name, shaping, root, referencedFiles, errors);
            }

            foreach (var render in font.Renders ?? [])
            {
                ValidateFile(name, render.File, root, referencedFiles, errors);
                if (render.Size <= 0 || render.Margin < 0 || render.Ascent < 0 || render.Descent < 0 || string.IsNullOrWhiteSpace(render.Text))
                {
                    errors.Add($"{name}: the render '{render.File.Path}' needs a text, a size, a margin, an ascent and a descent.");
                }
            }
        }

        // A suite is one entry for a whole directory: its files are identified together.
        foreach (var suite in manifest.FontSuites ?? [])
        {
            var name = $"Font suite '{suite.Id}'";
            if (!IdRegex().IsMatch(suite.Id) || !ids.Add(suite.Id))
            {
                errors.Add($"{name}: invalid or duplicate id.");
            }

            ValidateProvenance(name, suite.Provenance, errors, isFont: true);
            if (suite.Provenance.Origin != "external")
            {
                errors.Add($"{name}: a font suite is a third-party directory ('origin' must be 'external').");
            }

            if (string.IsNullOrWhiteSpace(suite.Description))
            {
                errors.Add($"{name}: 'description' is required.");
            }

            var directory = root / suite.Directory;
            if (suite.Directory.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(suite.Directory) || !Directory.Exists(directory))
            {
                errors.Add($"{name}: the directory '{suite.Directory}' does not exist in the corpus.");
                continue;
            }

            var hash = FontSuiteEntry.ComputeHash(directory, out var fileCount);
            if (fileCount != suite.FileCount || !string.Equals(hash, suite.Sha256, StringComparison.Ordinal))
            {
                errors.Add($"{name}: the directory has {fileCount} files with the hash {hash}; the manifest declares {suite.FileCount} files with the hash {suite.Sha256}.");
            }

            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
            {
                referencedFiles.Add(FullPath.FromPath(file).MakePathRelativeTo(root).Replace('\\', '/'));
            }
        }
    }

    private static void ValidateProvenance(string name, FixtureProvenance provenance, List<string> errors, bool isFont = false)
    {
        if (!isFont && provenance.License == FontLicense)
        {
            errors.Add($"{name}: the license '{FontLicense}' is only accepted for font files. See tests/Meziantou.Framework.Imaging.Fixtures/README.md.");
        }

        if (!AllowedOrigins.Contains(provenance.Origin))
        {
            errors.Add($"{name}: invalid provenance origin '{provenance.Origin}' (allowed: {string.Join(", ", AllowedOrigins)}).");
        }

        if (!AllowedLicenses.Contains(provenance.License))
        {
            errors.Add($"{name}: license '{provenance.License}' is not in the allowed list ({string.Join(", ", AllowedLicenses)}). See tests/Meziantou.Framework.Imaging.Fixtures/README.md.");
        }

        if (provenance.Origin == "external" && string.IsNullOrEmpty(provenance.Source))
        {
            errors.Add($"{name}: external fixtures must declare 'source'.");
        }

        if (provenance.Origin == "generated" && string.IsNullOrEmpty(provenance.Generator))
        {
            errors.Add($"{name}: generated fixtures must declare 'generator'.");
        }

        if (provenance.Origin == "generated" && provenance.Tools is not { Count: > 0 })
        {
            errors.Add($"{name}: generated fixtures must record the pinned tools and versions ('tools').");
        }
    }

    private static void ValidateFile(string name, FixtureFile file, FullPath root, HashSet<string> referencedFiles, List<string> errors)
    {
        if (FixturePaths.TryResolve(root, file.Path, out var pathError) is not { } fullPath)
        {
            errors.Add($"{name}: {pathError}");
            return;
        }

        referencedFiles.Add(file.Path);
        if (!Sha256Regex().IsMatch(file.Sha256))
        {
            errors.Add($"{name}: '{file.Path}' has an invalid sha256 (64 lowercase hexadecimal characters expected).");
        }

        if (!File.Exists(fullPath))
        {
            errors.Add($"{name}: file '{file.Path}' does not exist.");
            return;
        }

        var actual = ComputeSha256(fullPath);
        if (!string.Equals(actual, file.Sha256, StringComparison.Ordinal))
        {
            errors.Add($"{name}: file '{file.Path}' has sha256 {actual} but the manifest declares {file.Sha256}. Regenerating fixtures is an explicit, reviewed operation.");
        }
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9._/-]*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex IdRegex();

    [GeneratedRegex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Sha256Regex();

    [GeneratedRegex("^[0-9a-f]+$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex LowerHexRegex();
}
