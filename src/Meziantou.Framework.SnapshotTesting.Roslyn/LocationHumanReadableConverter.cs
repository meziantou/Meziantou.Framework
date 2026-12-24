using System.Diagnostics;
using Meziantou.Framework.HumanReadable;
using Microsoft.CodeAnalysis;

namespace Meziantou.Framework.SnapshotTesting.Roslyn;

internal sealed class LocationHumanReadableConverter : HumanReadableConverter<Location>
{
    protected override void WriteValue(HumanReadableTextWriter writer, Location? value, HumanReadableSerializerOptions options)
    {
        Debug.Assert(value is not null);
        var lineSpan = value.GetLineSpan();
        if (!lineSpan.IsValid)
        {
            writer.WriteValue(value.Kind.ToString());
            return;
        }

        writer.WriteValue(lineSpan.Path + RoslynFormatter.FormatSpan(lineSpan.Span));
    }
}
