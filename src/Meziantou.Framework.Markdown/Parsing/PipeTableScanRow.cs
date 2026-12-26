using System.Runtime.InteropServices;

namespace Meziantou.Framework.Markdown.Parsing;

/// <summary>A row of a pipe table: its span and the ranges of its pipes, cells, and attributes in the owning <see cref="PipeTableScan"/>.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct PipeTableScanRow(
    int Start,
    int End,
    int PipeStart,
    int PipeCount,
    int CellStart,
    int CellCount,
    int AttributeStart,
    int AttributeCount);
