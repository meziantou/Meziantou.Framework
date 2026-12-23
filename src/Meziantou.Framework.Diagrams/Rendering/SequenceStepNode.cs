using System.Runtime.InteropServices;

namespace Meziantou.Framework.Diagrams.Rendering;

/// <summary>A step of a sequence diagram at one of its places in the diagram.</summary>
/// <param name="Step">The step.</param>
/// <param name="Block">The steps of the block, when the step is a block with a frame.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct SequenceStepNode(SequenceStep Step, SequenceBlockNode? Block);
