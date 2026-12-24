using System.Runtime.InteropServices;

namespace Meziantou.Framework.Language.Css.Syntax.InternalSyntax;

/// <summary>What a statement of the top level of a style sheet changes for the statements after it.</summary>
/// <param name="StatementIndex">The index of the statement.</param>
/// <param name="State">The state of the top level after the statement.</param>
/// <param name="NamespacePrefix">The namespace prefix the statement declares, when no statement before it does.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct TopLevelChange(int StatementIndex, LanguageParser.TopLevelState State, string? NamespacePrefix);
