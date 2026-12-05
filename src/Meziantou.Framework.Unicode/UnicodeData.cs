namespace Meziantou.Framework;

/// <summary>The tables of the generated files (<c>Data/*/*.bin</c>), as byte literals.</summary>
/// <remarks>
/// <para>
/// The build generates a member of this class for each file of <c>Data</c>, with the <c>EmbeddedConstant</c> items and
/// the task of Meziantou.Framework.EmbeddedConstantsGenerator (see the project file): the files stay binary in the
/// repository, and the generated source, a few megabytes, only lives in the intermediate directory. Each file is a
/// table, named after its directory and its name, such as <c>UnicodeTablesLineBreakStage1Bytes</c> for
/// <c>Data/UnicodeTables/LineBreakStage1.bin</c>, and a property of a generated class returns it.
/// </para>
/// <para>
/// A byte literal is data of the image of the assembly: a table is a span over memory that is already there, and
/// nothing is copied, parsed or allocated. The trimmer and Native AOT remove the literals of the tables that an
/// application does not read, which they cannot do with embedded resources.
/// </para>
/// <para>
/// The files are not compressed. The package, and the files that a Blazor WebAssembly application downloads, are
/// compressed as a whole, which compresses the tables better than a compression of each file would, as data that is
/// already compressed does not compress again. A table read in place takes no memory of the managed heap, the pages of
/// the assembly that hold it are only loaded when it is read, and the operating system can share and discard them.
/// </para>
/// </remarks>
internal static partial class UnicodeData;
