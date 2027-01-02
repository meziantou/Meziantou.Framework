using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The limits of the search of the encoder for a frame: which candidates are evaluated, and how a rate compares with a
/// distortion. A level is the size of a square block, from 4x4 (0) to 128x128 (5).
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal struct Av1EncoderDecisions
{
    /// <summary>The <see cref="QuantizerRounding"/> of the levels that are not optimized afterwards.</summary>
    public const int DefaultQuantizerRounding = 96;

    /// <summary>
    /// Whether the blocks that the search of a superblock keeps are searched again, with wider limits
    /// (<see cref="Create(int, bool, out Av1EncoderDecisions, out Av1EncoderDecisions)"/>). A search compares a dozen blocks for each one that it
    /// keeps: this one only has to choose the partitions, with few candidates, and the time it saves goes to the blocks that
    /// are written (the Effort row of the AVIF encoder in the readme gives the figures).
    /// </summary>
    public bool RefinesBlocks;

    /// <summary>
    /// How much more than the best one a partition may cost in a first narrow search of the superblock (the survey) to be
    /// searched, in percent; 0 to search every partition, without a survey. The survey compares a block as a whole, split in
    /// four and in two rectangles; the partitions into three and four parts follow from the costs of the search itself
    /// (<see cref="PartitionPruningMargin"/>).
    /// </summary>
    public int SurveyMargin;

    /// <summary>The largest square block that is coded without being split.</summary>
    public int MaxBlockLevel;

    /// <summary>The smallest square block that the search reaches by splitting.</summary>
    public int MinBlockLevel;

    /// <summary>Whether the partitions into two rectangles are evaluated.</summary>
    public bool RectangularPartitions;

    /// <summary>
    /// How close the costs of a block as a whole and split in four are when the partitions into two rectangles, which are
    /// between them, are evaluated: the least ratio of the lowest one to the highest one, in units of 1/16.
    /// </summary>
    public int RectangularPartitionThreshold;

    /// <summary>Whether the partitions into a half and two quarters, and into four strips, are evaluated.</summary>
    public bool ExtendedPartitions;

    /// <summary>
    /// How much more than the best partition a partition may cost before the search gives it up, in percent; 0 to search
    /// every partition to its end. The partitions into three and four parts are tried when the two halves of their direction
    /// cost at most this much more, and the blocks of a partition are not searched any more once the ones before them cost
    /// more than another partition.
    /// </summary>
    public int PartitionPruningMargin;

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
    /// Whether the palettes with fewer colors than the largest one are evaluated with the map of colors that costs less to
    /// code only, which is nearly always the best of their two maps.
    /// </summary>
    public bool SmoothsSmallPalettes;

    /// <summary>Whether the search of the palettes of a block ends at the first number of colors that does not cost less.</summary>
    public bool StopsPaletteSizes;

    /// <summary>
    /// Whether a block of a lossless frame of screen content may be a copy of a part of the frame that is already coded
    /// (intra block copy). The fastest effort does not look for copies: its blocks of 16x16 samples seldom are one.
    /// </summary>
    public bool IntraBlockCopy;

    /// <summary>Whether a lossy frame of screen content may have intra block copy too, which turns its in-loop filters off.</summary>
    public bool LossyBlockCopy;

    /// <summary>
    /// Whether a lossy frame that looks like the content of a screen in a small part only may have intra block copy. Without
    /// the in-loop filters, the edges of the blocks show in the photographs of such a page, at the lowest qualities most of all.
    /// </summary>
    public bool MixedBlockCopy;

    /// <summary>
    /// The number of positions that are examined for each cell of a block of a lossy frame that may be a copy of a similar
    /// one, and a quarter of the number for a block that may be a copy of an identical one.
    /// </summary>
    public int BlockCopyProbes;

    /// <summary>
    /// The size of the square cells of luma samples that the blocks that may be copied are found by, 4 or 8: a block smaller
    /// than a cell is not looked for in the table of these cells.
    /// </summary>
    public int BlockCopyCell;

    /// <summary>
    /// Whether the search has the tools of a lossless still picture (<see cref="SetLosslessStillPicture"/>). A block may be a copy
    /// of a similar block, whose difference is coded. A block that palettes predict exactly may still be split: its parts
    /// have fewer colors. A candidate is given up when it costs more than another one: nothing lowers the cost of a lossless
    /// block once it is counted, except for the flags of the transform blocks of a skipped block.
    /// </summary>
    public bool WidensLosslessSearch;

    /// <summary>
    /// The level of the largest square block that is searched in four strips when it is not searched in all the
    /// partitions of <see cref="ExtendedPartitions"/>, in a frame of screen content; 0 for none.
    /// </summary>
    public int MaxStripLevel;

    /// <summary>
    /// The largest number of pairs of chroma values of a block of a lossless frame that is searched with a palette: above 8, the
    /// samples whose pair is not in the palette have a residual.
    /// </summary>
    public int MaxChromaPalettePairs;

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
    /// then to search the types of its best size.
    /// </summary>
    public int TransformSearchModes;

    /// <summary>
    /// How much more than the best mode a mode may cost with a DCT to be one of <see cref="TransformSearchModes"/>, in
    /// percent; 0 for no limit.
    /// </summary>
    public int TransformSearchMargin;

    /// <summary>
    /// How much more than the best candidate a size of transform blocks may cost before the search of
    /// <see cref="TransformSearchModes"/> gives it up, in percent.
    /// </summary>
    public int TransformSizeMargin;

    /// <summary>
    /// Whether an intra block that has coefficients is also searched without any, as a skipped
    /// block, with the modes whose prediction alone is the best.
    /// </summary>
    public bool SkippedIntraBlocks;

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
    /// for the same gain, and in the second search of the blocks (<see cref="RefinesBlocks"/>).
    /// </summary>
    public bool OptimizeLevels;

    /// <summary>
    /// Whether the optimization of the levels starts from the nearest level rather than from a level that is rounded down,
    /// repeats while it lowers a level, then drops the last levels of a block, or all of them, when they cost more together
    /// than the error they save.
    /// </summary>
    public bool ThoroughLevelOptimization;

    /// <summary>
    /// Whether the luma modes of a block are compared without the optimization of their levels, which takes longer than the
    /// rest of a candidate: only the modes of <see cref="TransformSearchModes"/> get it. Not for a block with few colors:
    /// the modes would not compare with a palette, whose residual gains less from the optimization.
    /// </summary>
    public bool ComparesRoundedLevels;

    /// <summary>
    /// Returns the cost of a candidate: its rate (in units of 1/256 bit) for a lossless frame; otherwise its squared error
    /// plus <see cref="Lambda"/> times its rate, in units of 1/256 of a squared sample difference.
    /// </summary>
    public readonly long GetCost(long distortion, long rate) => Lambda is 0 ? rate : (distortion << 8) + ((rate * Lambda) >> 10);

    /// <summary>Returns the limits of an effort, 0 (fastest) to 9 (smallest output).</summary>
    /// <param name="effort">The effort.</param>
    /// <param name="isLossyStillPicture">
    /// Whether the encoder codes a single lossy frame. The efforts 5 to 8 search its blocks twice
    /// (<see cref="RefinesBlocks"/>), and the highest effort searches every partition in full, after a survey that leaves out
    /// most of them (<see cref="SurveyMargin"/>). The same search made lossless images no smaller, and image sequences 2%
    /// smaller to 4% larger at the same quality setting.
    /// </param>
    /// <param name="refined">The limits of the second search of the blocks, when <see cref="RefinesBlocks"/> is set.</param>
    /// <param name="survey">The limits of the survey, when <see cref="SurveyMargin"/> is not 0.</param>
    public static Av1EncoderDecisions Create(int effort, bool isLossyStillPicture, out Av1EncoderDecisions refined, out Av1EncoderDecisions survey)
    {
        var decisions = Create(effort);
        decisions.RectangularPartitionThreshold = 12;
        decisions.BlockCopyProbes = 256;
        decisions.BlockCopyCell = 8;
        decisions.MaxChromaPalettePairs = Av1Constants.PaletteColors;
        refined = decisions;
        survey = decisions;
        if (isLossyStillPicture)
        {
            if (effort >= 9)
            {
                SetFullSearch(ref decisions, out survey);
            }
            else if (effort >= 5)
            {
                SetTwoSearches(effort, ref decisions, ref refined);
            }
        }

        return decisions;
    }

    /// <summary>
    /// Adds the tools of a lossless still picture to the limits of an effort. Added one after the other at effort 5, they make
    /// screenshots smaller by 24% (the table of cells of 4x4 samples and the copies of similar blocks), 25% (the split of the
    /// blocks that palettes predict), 27% (the strips) and 35% (the palettes of more than 8 pairs of chroma values).
    /// </summary>
    /// <param name="effort">The effort that the limits were created for.</param>
    public void SetLosslessStillPicture(int effort)
    {
        WidensLosslessSearch = true;
        BlockCopyCell = 4;
        BlockCopyProbes = effort <= 5 ? 32 : 64;
        MaxStripLevel = effort >= 5 ? 2 : 0;

        // Twice the pairs make the files 0.4% smaller for 5% of the time
        MaxChromaPalettePairs = effort <= 6 ? 32 : Av1PaletteStatistics.MaxPairs;
    }

    // The search of the highest effort. Each limit was measured alone against the search without any, on 14 photographs,
    // screenshots and drawings. Together, on 39 of them, they take 0.3 times its time with files 0.2% larger at equal luma
    // PSNR and 0.6% at equal MS-SSIM. Wider limits are not worth their time: 13 modes with every transform type rather than 7
    // take 1.4 times the time for files 0.1% smaller
    private static void SetFullSearch(ref Av1EncoderDecisions search, out Av1EncoderDecisions survey)
    {
        search.LoopRestoration = true;
        search.SelfGuidedRestoration = true;
        search.BlockCdefStrengths = true;
        search.ThoroughLevelOptimization = true;
        search.PaletteSizes = true;
        search.LossyBlockCopy = true;
        search.MixedBlockCopy = true;
        search.WeighsErrors = true;

        // The survey ranks the partitions: it needs the palettes, which decide how the content of a screen is split, and
        // neither the optimization of the levels nor the transform types
        survey = search;
        survey.ExtendedPartitions = false;
        survey.ExhaustiveSearch = false;
        survey.RectangularPartitionThreshold = 0;
        survey.OptimizeLevels = false;
        survey.FilterIntra = false;
        survey.LumaModeCandidates = 2;
        survey.ChromaModeCandidates = 1;
        survey.TransformTypeCandidates = 1;
        survey.TransformSizeDepth = 0;
        survey.StopsPaletteSizes = true;

        search.SurveyMargin = 40;
        search.PartitionPruningMargin = 8;
        search.SkippedIntraBlocks = true;
        search.LumaAngleModes = 2;
        search.ChromaAngleModes = 1;
        search.ComparesRoundedLevels = true;
        search.TransformSearchModes = 7;
        search.TransformSearchMargin = 20;
        search.TransformSizeMargin = 10;
        search.SmoothsSmallPalettes = true;
    }

    // Splits the search of a superblock in two: a narrow one that chooses the partitions, then a wider one of the blocks that
    // it keeps
    private static void SetTwoSearches(int effort, ref Av1EncoderDecisions search, ref Av1EncoderDecisions refined)
    {
        search.RefinesBlocks = true;
        search.LossyBlockCopy = true;
        search.OptimizeLevels = false;
        search.ExhaustiveSearch = false;
        search.FilterIntra = effort >= 7;
        search.LumaModeCandidates = effort switch { 5 => 2, 6 => 3, 7 => 4, _ => 6 };
        search.ChromaModeCandidates = effort switch { <= 6 => 1, 7 => 2, _ => 3 };
        search.TransformTypeCandidates = effort switch { <= 6 => 1, 7 => 2, _ => 4 };
        search.TransformSizeDepth = effort switch { <= 6 => 0, _ => 1 };
        search.RectangularPartitionThreshold = effort switch { 5 => 15, 6 => 14, 7 => 12, _ => 8 };
        search.BlockCopyProbes = effort switch { 5 => 32, 6 => 64, 7 => 128, _ => 256 };

        refined = search;
        refined.PaletteSizes = true;
        refined.FilterIntra = true;
        refined.OptimizeLevels = true;
        refined.ThoroughLevelOptimization = true;
        refined.LumaModeCandidates = effort switch { 5 => 3, 6 => 4, 7 => 6, _ => 13 };
        refined.LumaAngleModes = 2;
        refined.ChromaModeCandidates = effort switch { 5 => 3, 6 => 4, 7 => 6, _ => 13 };
        refined.ChromaAngleModes = 1;
        refined.TransformTypeCandidates = effort switch { <= 6 => 7, _ => 16 };
        refined.TransformSizeDepth = 2;
        refined.TransformSearchModes = effort switch { 5 => 2, 6 => 3, 7 => 5, _ => 13 };
        refined.TransformSizeMargin = 50;
        refined.StopsPaletteSizes = true;
        refined.ExhaustiveSearch = effort >= 8;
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
