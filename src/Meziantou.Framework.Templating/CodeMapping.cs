using System.Runtime.InteropServices;

namespace Meziantou.Framework.Templating;

/// <summary>Maps the code generated for a block to the text of the block, so that the diagnostics of the compiler and the stack traces give positions in the template.</summary>
/// <param name="TextOffset">The index, in <see cref="TemplateBlock.Text"/>, of the part of the text that is copied in the generated code.</param>
/// <param name="CodeOffset">The index of this part in the code returned by <see cref="TemplateBlock.BuildCode"/>.</param>
/// <param name="Length">The length of this part in <see cref="TemplateBlock.Text"/>.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct CodeMapping(int TextOffset, int CodeOffset, int Length);
