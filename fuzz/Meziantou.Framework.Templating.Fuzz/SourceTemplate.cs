namespace Meziantou.Framework.Templating.Fuzz;

/// <summary>A template that keeps the generated source code instead of compiling it.</summary>
internal sealed class SourceTemplate : Template
{
    protected override void Compile(string source, CancellationToken cancellationToken)
    {
    }
}
