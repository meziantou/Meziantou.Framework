namespace Meziantou.Framework.Imaging.Internals;

/// <summary>An opcode of a <see cref="DngOpcodeList"/> that a <see cref="DngRowSource"/> applies to its rows, band after band.</summary>
internal abstract class DngOpcodePass
{
    /// <summary>Applies the opcode to the rows that are held.</summary>
    public abstract void Apply(DngPlanes rows, ImageCodecContext context);
}
