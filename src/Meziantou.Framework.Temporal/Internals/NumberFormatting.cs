using System.Globalization;

namespace Meziantou.Framework.Temporal.Core;

/// <summary>Formats the numbers of the messages of the shared operations of Temporal (common/Temporal).</summary>
internal static class NumberFormatting
{
    public static string ToString(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}
