using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The limits of the search of the encoder for a frame: which candidates are evaluated, and how a rate compares with a
/// distortion. A level is the size of a square block, from 4x4 (0) to 128x128 (5).
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal struct Av1EncoderDecisions
{
    /// <summary>The largest square block that is coded without being split.</summary>
    public int MaxBlockLevel;

    /// <summary>The smallest square block that the search reaches by splitting.</summary>
    public int MinBlockLevel;

    /// <summary>Whether the partitions into two rectangles are evaluated.</summary>
    public bool RectangularPartitions;

    /// <summary>Whether the partitions into a half and two quarters, and into four strips, are evaluated.</summary>
    public bool ExtendedPartitions;

    /// <summary>
    /// Whether the search gives up the partitions that cannot be the best one: the partitions into three and four parts are
    /// tried when the two halves of their direction cost within 10% of the best partition, and the blocks of a partition are
    /// not searched any more once the ones before them cost more than another partition. Measured on crops of comics: a
    /// limit of 1% takes 15% less time, for files 1.3% larger at equal quality.
    /// </summary>
    public bool PartitionPruning;

    /// <summary>The number of luma modes that are encoded, after all of them are ranked by their prediction error.</summary>
    public int LumaModeCandidates;

    /// <summary>The number of chroma modes that are encoded.</summary>
    public int ChromaModeCandidates;

    /// <summary>Whether the angle deltas of the best directional mode are evaluated.</summary>
    public bool AngleDeltas;

    /// <summary>
    /// The number of luma directional modes whose angle deltas are all encoded, from the one that costs the least without
    /// angle delta; 0 to evaluate the angle deltas as <see cref="AngleDeltas"/> says, for the best mode when it is directional.
    /// </summary>
    public int LumaAngleModes;

    /// <summary>The number of chroma directional modes whose angle deltas are evaluated: 0 for no chroma angle delta.</summary>
    public int ChromaAngleModes;

    /// <summary>Whether the recursive filter intra modes are evaluated.</summary>
    public bool FilterIntra;

    /// <summary>
    /// Whether the search evaluates the candidates that are unlikely to be kept: every angle delta and every recursive
    /// filter intra mode rather than the one whose prediction is the closest to the block, the partitions of a block that
    /// codes no coefficient, and the partitions into two rectangles of a block that costs much less, or much more, split in
    /// four than as a whole.
    /// </summary>
    public bool ExhaustiveSearch;

    /// <summary>
    /// Whether a block is searched with palettes of every number of colors, rather than with the one that has the most: a
    /// lossy frame codes the difference with the source, which may cost less than another color. Each palette is searched
    /// with the closest color for every sample, then with a map of colors that costs less to code. A block that is mostly
    /// outside the frame is searched with the palette that has the most colors only.
    /// </summary>
    public bool PaletteSizes;

    /// <summary>
    /// Whether a block of a lossless frame of screen content may be a copy of a part of the frame that is already coded
    /// (intra block copy). The fastest effort does not look for copies: its blocks of 16x16 samples seldom are one.
    /// </summary>
    public bool IntraBlockCopy;

    /// <summary>Whether a lossy frame of screen content may have intra block copy too, which turns its in-loop filters off.</summary>
    public bool LossyBlockCopy;

    /// <summary>Whether the prediction of the chroma samples from the luma samples of the block is evaluated.</summary>
    public bool ChromaFromLuma;

    /// <summary>
    /// The number of transform types that are evaluated for a luma transform block, among the ones of its transform set: 1
    /// for a DCT in both directions.
    /// </summary>
    public int TransformTypeCandidates;

    /// <summary>
    /// The number of times the largest transform of a block that is not inter may be split: 0 when every block has the
    /// largest transform of its size, which is then not coded.
    /// </summary>
    public int TransformSizeDepth;

    /// <summary>
    /// The number of luma modes of a block that are encoded with every transform type, for each size of transform
    /// blocks, from the mode that costs the least with a DCT; 0 to split the transform blocks of the best mode with a DCT,
    /// then to search the types of its best size. The search gives up a size of transform blocks whose cost exceeds the best
    /// one by half.
    /// </summary>
    public int TransformSearchModes;

    /// <summary>
    /// Whether an intra block that has coefficients is also searched without any, as a skipped
    /// block, with the modes whose prediction alone is the best.
    /// </summary>
    public bool SkippedIntraBlocks;

    /// <summary>
    /// Whether the superblocks have 128x128 samples rather than 64x64, which a smooth picture codes with fewer partitions. The
    /// frames of intra block copy keep the small ones: a block cannot copy the superblocks next to it, so the small ones leave
    /// more blocks to copy.
    /// </summary>
    public bool LargeSuperblocks;

    /// <summary>
    /// Whether the units of a lossy frame may be restored by a Wiener filter (loop restoration). The filter recovers what
    /// a narrow search leaves: measured on the avif-quality report, 0.1 to 0.2 dB for 1% of the bytes at the efforts 0 to
    /// 2, and nothing above, where it would only cost its flags, unless <see cref="SelfGuidedRestoration"/> is set too.
    /// </summary>
    public bool LoopRestoration;

    /// <summary>
    /// Whether a unit of the loop restoration may have a self-guided filter rather than a Wiener filter, and whether a plane
    /// that gains nothing from either has no restoration, which costs no flag.
    /// </summary>
    public bool SelfGuidedRestoration;

    /// <summary>Whether CDEF has up to 8 pairs of strengths, which each 64x64 block chooses from, rather than one.</summary>
    public bool BlockCdefStrengths;

    /// <summary>
    /// How the parameters of the in-loop filters are searched: 0 for a few values, 1 for every value from the middle one by
    /// halving a step, 2 for every value.
    /// </summary>
    public int FilterSearch;

    /// <summary>
    /// The largest step of the motion search of a block of an inter frame, in samples: the search moves the motion vector
    /// by this step while the prediction improves, then by half of it, down to one sample.
    /// </summary>
    public int MotionStep;

    /// <summary>
    /// Whether the motion search refines a motion vector to a half then to a quarter of a sample, by the sum of the absolute
    /// differences of the prediction. A comparison by the Hadamard transform of the differences (SATD) and a refinement to
    /// an eighth of a sample (<c>allow_high_precision_mv</c>) were measured on the sequences of the avif-quality report and
    /// left out: neither made them smaller at equal quality, and both took about 15% more encoding time (the AVIF encoding
    /// limitations of the readme give the figures).
    /// </summary>
    public bool SubpelMotion;

    /// <summary>The number of motion vectors of the stack that the NEARMV mode is evaluated with: 1 to 3.</summary>
    public int NearMvCandidates;

    /// <summary>
    /// The Lagrange multiplier of the rate: the squared error that a bit is worth, with 10 fractional bits; 0 for a lossless
    /// frame, which has no distortion.
    /// </summary>
    public long Lambda;

    /// <summary>
    /// The Lagrange multiplier of the motion search: the sum of absolute differences that a bit of a motion vector is worth,
    /// with 8 fractional bits.
    /// </summary>
    public long MotionLambda;

    /// <summary>
    /// Whether an error counts less in a block that varies more, which hides it (<see cref="Av1DistortionWeights"/>).
    /// </summary>
    public bool WeighsErrors;

    /// <summary>The rounding offset of the quantizer, in units of 1/256 of a quantizer step (128 rounds to nearest).</summary>
    public int QuantizerRounding;

    /// <summary>
    /// Whether the levels of a transform block of a lossy frame are lowered where the bits they cost are worth more than the
    /// error they save (rate-distortion optimized quantization). Measured on 8 photographs, graphics and text, at 8 qualities:
    /// 2 to 3% smaller at equal RGB PSNR and SSIMULACRA 2 (1 to 2% at equal luma PSNR) at every effort, for 10% of the time
    /// at effort 0 and up to twice the time at effort 9. It is enabled from effort 6, where it is cheaper than a wider search
    /// for the same gain: effort 7 with it matches effort 9 without it in less than half the time.
    /// </summary>
    public bool OptimizeLevels;

    /// <summary>
    /// Whether the optimization of the levels starts from the nearest level rather than from a level that is rounded down,
    /// repeats while it lowers a level, then drops the last levels of a block, or all of them, when they cost more together
    /// than the error they save.
    /// </summary>
    public bool ThoroughLevelOptimization;

    /// <summary>
    /// Returns the cost of a candidate: its rate (in units of 1/256 bit) for a lossless frame; otherwise its squared error
    /// plus <see cref="Lambda"/> times its rate, in units of 1/256 of a squared sample difference.
    /// </summary>
    public readonly long GetCost(long distortion, long rate) => Lambda is 0 ? rate : (distortion << 8) + ((rate * Lambda) >> 10);

    /// <summary>Returns the limits of an effort, 0 (fastest) to 9 (smallest output).</summary>
    /// <param name="effort">The effort.</param>
    /// <param name="isLossyStillPicture">
    /// Whether the encoder codes a single lossy frame. The highest effort searches more for it, for 3 to 5 times the encoding
    /// time of the effort 8. The first version of this search was measured against libaom (<c>cpu-used</c> 0) on 12 photographs
    /// and smooth images at 7 qualities: its files went from 8.5% larger to 3.2% larger at equal SSIMULACRA 2, from 6.3%
    /// larger to 0.4% smaller at equal RGB PSNR, and from 32% larger to 2% smaller at the lowest quality. The same search made
    /// lossless images no smaller, and image sequences 2% smaller to 4% larger at the same quality setting.
    /// </param>
    public static Av1EncoderDecisions Create(int effort, bool isLossyStillPicture)
    {
        var decisions = Create(effort);
        if (effort >= 9 && isLossyStillPicture)
        {
            decisions.LoopRestoration = true;
            decisions.SelfGuidedRestoration = true;
            decisions.BlockCdefStrengths = true;
            decisions.LargeSuperblocks = true;
            decisions.SkippedIntraBlocks = true;
            decisions.LumaAngleModes = 2;
            decisions.ChromaAngleModes = 1;
            decisions.TransformSearchModes = 13;
            decisions.ThoroughLevelOptimization = true;
            decisions.PartitionPruning = true;
            decisions.PaletteSizes = true;
            decisions.LossyBlockCopy = true;
            decisions.WeighsErrors = true;
        }

        return decisions;
    }

    private static Av1EncoderDecisions Create(int effort)
    {
        return effort switch
        {
            <= 0 => new() { LoopRestoration = true, MaxBlockLevel = 2, MinBlockLevel = 2, LumaModeCandidates = 1, ChromaModeCandidates = 1, MotionStep = 4, NearMvCandidates = 1, TransformTypeCandidates = 1 },
            1 => new() { LoopRestoration = true, IntraBlockCopy = true, MaxBlockLevel = 3, MinBlockLevel = 1, LumaModeCandidates = 1, ChromaModeCandidates = 1, MotionStep = 8, NearMvCandidates = 1, TransformTypeCandidates = 1 },
            2 => new() { LoopRestoration = true, IntraBlockCopy = true, MaxBlockLevel = 3, MinBlockLevel = 1, LumaModeCandidates = 2, ChromaModeCandidates = 1, MotionStep = 8, SubpelMotion = true, NearMvCandidates = 1, TransformTypeCandidates = 2 },
            3 => new() { IntraBlockCopy = true, MaxBlockLevel = 4, MinBlockLevel = 1, LumaModeCandidates = 2, ChromaModeCandidates = 2, AngleDeltas = true, MotionStep = 8, SubpelMotion = true, NearMvCandidates = 1, TransformTypeCandidates = 2, ChromaFromLuma = true, TransformSizeDepth = 1, FilterSearch = 1 },
            4 => new() { IntraBlockCopy = true, MaxBlockLevel = 4, MinBlockLevel = 1, LumaModeCandidates = 2, ChromaModeCandidates = 2, AngleDeltas = true, RectangularPartitions = true, MotionStep = 8, SubpelMotion = true, NearMvCandidates = 1, TransformTypeCandidates = 2, ChromaFromLuma = true, TransformSizeDepth = 1, FilterSearch = 1 },
            5 => new() { IntraBlockCopy = true, MaxBlockLevel = 4, MinBlockLevel = 0, LumaModeCandidates = 3, ChromaModeCandidates = 2, AngleDeltas = true, RectangularPartitions = true, FilterIntra = true, MotionStep = 16, SubpelMotion = true, NearMvCandidates = 2, TransformTypeCandidates = 4, ChromaFromLuma = true, TransformSizeDepth = 1, FilterSearch = 1 },
            6 => new() { OptimizeLevels = true, IntraBlockCopy = true, MaxBlockLevel = 4, MinBlockLevel = 0, LumaModeCandidates = 4, ChromaModeCandidates = 3, AngleDeltas = true, RectangularPartitions = true, FilterIntra = true, MotionStep = 16, SubpelMotion = true, NearMvCandidates = 2, TransformTypeCandidates = 4, ChromaFromLuma = true, TransformSizeDepth = 2, FilterSearch = 1 },
            7 => new() { OptimizeLevels = true, IntraBlockCopy = true, MaxBlockLevel = 5, MinBlockLevel = 0, LumaModeCandidates = 6, ChromaModeCandidates = 4, AngleDeltas = true, RectangularPartitions = true, FilterIntra = true, MotionStep = 16, SubpelMotion = true, NearMvCandidates = 3, TransformTypeCandidates = 7, ChromaFromLuma = true, TransformSizeDepth = 2, FilterSearch = 1 },
            8 => new() { OptimizeLevels = true, IntraBlockCopy = true, MaxBlockLevel = 5, MinBlockLevel = 0, LumaModeCandidates = 13, ChromaModeCandidates = 6, AngleDeltas = true, RectangularPartitions = true, FilterIntra = true, MotionStep = 32, SubpelMotion = true, NearMvCandidates = 3, TransformTypeCandidates = 16, ChromaFromLuma = true, TransformSizeDepth = 2, ExhaustiveSearch = true, FilterSearch = 2 },
            _ => new() { OptimizeLevels = true, IntraBlockCopy = true, MaxBlockLevel = 5, MinBlockLevel = 0, LumaModeCandidates = 13, ChromaModeCandidates = 13, AngleDeltas = true, RectangularPartitions = true, FilterIntra = true, MotionStep = 32, SubpelMotion = true, NearMvCandidates = 3, TransformTypeCandidates = 16, ChromaFromLuma = true, TransformSizeDepth = 2, ExhaustiveSearch = true, FilterSearch = 2, ExtendedPartitions = true },
        };
    }
}
