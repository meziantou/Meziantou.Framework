using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace Meziantou.DnsProxy.Proxy;

/// <summary>Converts the domain names of the configuration, which can be internationalized, to the ones of the DNS messages.</summary>
internal static class DnsNameMapping
{
    private static readonly IdnMapping IdnMapping = new();

    /// <summary>Converts the labels of a name to punycode, and removes its final dot.</summary>
    /// <returns><see langword="false"/> when a label cannot be converted.</returns>
    public static bool TryConvertToAscii(string name, [NotNullWhen(true)] out string? result)
    {
        var normalized = name.Trim().TrimEnd('.');
        if (Ascii.IsValid(normalized))
        {
            result = normalized;
            return true;
        }

        try
        {
            // The ASCII labels are kept as is: they can hold characters that are valid in the DNS only, such as "_" and "*"
            var labels = normalized.Split('.', '\u3002', '\uFF0E', '\uFF61');
            for (var i = 0; i < labels.Length; i++)
            {
                if (!Ascii.IsValid(labels[i]))
                {
                    labels[i] = IdnMapping.GetAscii(labels[i]);
                }
            }

            result = string.Join('.', labels);
            return true;
        }
        catch (ArgumentException)
        {
            result = null;
            return false;
        }
    }
}
