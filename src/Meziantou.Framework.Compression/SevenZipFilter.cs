namespace Meziantou.Framework.Compression;

/// <summary>A filter that makes data easier to compress, applied before the compression method.</summary>
public enum SevenZipFilter
{
    /// <summary>
    /// A filter for the executables (by their extension: .exe, .dll, .sys, ...), and no filter for the other files. The filter
    /// is <see cref="Bcj2"/> at the levels 8 and 9, and <see cref="X86"/> at the other levels.
    /// </summary>
    Auto,

    /// <summary>No filter.</summary>
    None,

    /// <summary>The x86 branch converter (BCJ), for x86 and x64 executables.</summary>
    X86,

    /// <summary>The 32-bit ARM branch converter.</summary>
    Arm,

    /// <summary>The ARM64 branch converter.</summary>
    Arm64,

    /// <summary>The ARM Thumb branch converter.</summary>
    ArmThumb,

    /// <summary>The PowerPC (big-endian) branch converter.</summary>
    PowerPC,

    /// <summary>The Itanium branch converter.</summary>
    IA64,

    /// <summary>The SPARC branch converter.</summary>
    Sparc,

    /// <summary>The RISC-V branch converter.</summary>
    RiscV,

    /// <summary>
    /// The difference between each byte and the one <see cref="SevenZipCompressionOptions.DeltaDistance"/> bytes before it, for
    /// tables of numbers, uncompressed images and sounds.
    /// </summary>
    Delta,

    /// <summary>
    /// The x86 branch converter with 4 outputs (BCJ2): the addresses of the calls and of the jumps are compressed separately
    /// from the code. x86 executables are smaller than with <see cref="X86"/>, and slower to read. It is the last filter when
    /// there are several. The addresses are kept in memory, once compressed, until their folder is complete.
    /// </summary>
    Bcj2,
}
