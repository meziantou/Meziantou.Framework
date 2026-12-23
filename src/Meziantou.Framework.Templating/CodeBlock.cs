namespace Meziantou.Framework.Templating;

/// <summary>Represents a block of executable code in a template.</summary>
public class CodeBlock(Template template, string text, int index, bool isExpression = false)
    : TemplateBlock(template, text, index)
{
    /// <summary>Gets a value indicating whether this block is an evaluation expression.</summary>
    public bool IsExpression { get; } = isExpression;

    /// <inheritdoc/>
    /// <remarks>By default, <see langword="true"/> for an expression block only, even when the code of a statement block writes to the output.</remarks>
    public override bool WritesOutput => IsExpression;

    /// <summary>Builds the C# code for this code block.</summary>
    /// <returns>The generated C# code.</returns>
    public override string BuildCode()
    {
        if (IsExpression)
        {
            return Template.OutputParameterName + ".Write(" + Text + GetEndOfCall(Text);
        }

        return Text;
    }
}
