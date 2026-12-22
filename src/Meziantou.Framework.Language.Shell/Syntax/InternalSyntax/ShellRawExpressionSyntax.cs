using Meziantou.Framework.Language.InternalSyntax;

namespace Meziantou.Framework.Language.Shell.Syntax.InternalSyntax;

internal sealed partial class ShellRawExpressionSyntax
{
    /// <summary>Creates an expression whose text holds no command.</summary>
    public ShellRawExpressionSyntax(GreenNode textToken)
        : this(textToken, textParts: null)
    {
    }
}
