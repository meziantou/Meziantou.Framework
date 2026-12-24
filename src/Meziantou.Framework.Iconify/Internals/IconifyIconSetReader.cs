namespace Meziantou.Framework.Internals;

/// <summary>
/// Reads an icon set in the IconifyJSON format and resolves its aliases, following the <c>getIconData</c> function of @iconify/utils.
/// The JSON document is given as a tree: objects are <see cref="Dictionary{TKey, TValue}"/> of <see cref="string"/> to <see cref="object"/>,
/// arrays are <see cref="List{T}"/> of <see cref="object"/>, and values are <see cref="string"/>, <see cref="double"/>, <see cref="bool"/> or <see langword="null"/>.
/// The library builds it with System.Text.Json, and the source generator, which cannot depend on System.Text.Json, with its own parser.
/// </summary>
internal static class IconifyIconSetReader
{
    private const double DefaultSize = 16;

    public static IconifyIconSetData Read(object? json)
    {
        if (json is not Dictionary<string, object?> root)
            throw new FormatException("The icon set must be a JSON object.");

        if (!root.TryGetValue("prefix", out var prefixValue) || prefixValue is not string prefix || prefix.Length == 0)
            throw new FormatException("The icon set must have a non-empty 'prefix' property.");

        if (!root.TryGetValue("icons", out var iconsValue) || iconsValue is not Dictionary<string, object?> icons)
            throw new FormatException("The icon set must have an 'icons' object.");

        var aliases = root.TryGetValue("aliases", out var aliasesValue) && aliasesValue is Dictionary<string, object?> aliasesObject ? aliasesObject : null;
        var defaults = ReadProperties(root, parent: default);

        var result = new List<IconifyIconData>(icons.Count + (aliases?.Count ?? 0));

        // The icons and the aliases that are already resolved. The value is null for an alias whose chain is broken or has a cycle.
        var resolvedIcons = new Dictionary<string, ResolvedIcon?>(StringComparer.Ordinal);
        foreach (var entry in icons)
        {
            if (entry.Value is not Dictionary<string, object?> icon)
                throw new FormatException($"Icon '{entry.Key}' must be a JSON object.");

            if (!icon.TryGetValue("body", out var bodyValue) || bodyValue is not string body)
                throw new FormatException($"Icon '{entry.Key}' must have a 'body' string.");

            var resolvedIcon = new ResolvedIcon(body, ReadProperties(icon, parent: default));
            resolvedIcons.Add(entry.Key, resolvedIcon);
            result.Add(CreateIcon(entry.Key, resolvedIcon, defaults, isAlias: false));
        }

        if (aliases is not null)
        {
            foreach (var entry in aliases)
            {
                if (icons.ContainsKey(entry.Key))
                    continue;

                if (ResolveAlias(entry.Key, aliases, resolvedIcons) is { } resolvedAlias)
                {
                    result.Add(CreateIcon(entry.Key, resolvedAlias, defaults, isAlias: true));
                }
            }
        }

        return new IconifyIconSetData(prefix, ReadInfo(root), result);
    }

    /// <summary>
    /// Resolves an alias and its ancestors, or returns null when the chain is broken or has a cycle. Each alias is resolved once, so the time
    /// to resolve every alias of a file does not depend on the length of the chains.
    /// </summary>
    private static ResolvedIcon? ResolveAlias(string name, Dictionary<string, object?> aliases, Dictionary<string, ResolvedIcon?> resolvedIcons)
    {
        var chain = new List<(string Name, Dictionary<string, object?> Alias)>();
        var current = name;
        ResolvedIcon? resolved;
        while (!resolvedIcons.TryGetValue(current, out resolved))
        {
            // This value stays when the chain is broken, and stops the loop when it has a cycle
            resolvedIcons.Add(current, null);
            if (!aliases.TryGetValue(current, out var aliasValue) || aliasValue is not Dictionary<string, object?> alias)
                break;

            if (!alias.TryGetValue("parent", out var parentValue) || parentValue is not string parent)
                break;

            chain.Add((current, alias));
            current = parent;
        }

        if (resolved is null)
            return null;

        for (var i = chain.Count - 1; i >= 0; i--)
        {
            resolved = new ResolvedIcon(resolved.Body, ReadProperties(chain[i].Alias, resolved.Properties));
            resolvedIcons[chain[i].Name] = resolved;
        }

        return resolved;
    }

    private static IconifyIconData CreateIcon(string name, ResolvedIcon icon, IconProperties defaults, bool isAlias)
    {
        var properties = icon.Properties;
        return IconifySvgBuilder.ApplyTransformations(
            name,
            icon.Body,
            properties.Left ?? defaults.Left ?? 0,
            properties.Top ?? defaults.Top ?? 0,
            properties.Width ?? defaults.Width ?? DefaultSize,
            properties.Height ?? defaults.Height ?? DefaultSize,
            properties.Rotate,
            properties.HFlip,
            properties.VFlip,
            properties.Hidden ?? false,
            isAlias);
    }

    /// <summary>Reads the properties of an icon or an alias: its box and visibility replace the ones of its parent, and its transformations are combined with them.</summary>
    private static IconProperties ReadProperties(Dictionary<string, object?> value, IconProperties parent)
    {
        return new IconProperties
        {
            Left = GetNumber(value, "left") ?? parent.Left,
            Top = GetNumber(value, "top") ?? parent.Top,
            Width = GetNumber(value, "width") ?? parent.Width,
            Height = GetNumber(value, "height") ?? parent.Height,
            Hidden = GetBoolean(value, "hidden") ?? parent.Hidden,
            Rotate = (parent.Rotate + (int)((GetNumber(value, "rotate") ?? 0) % 4)) % 4,
            HFlip = parent.HFlip ^ (GetBoolean(value, "hFlip") is true),
            VFlip = parent.VFlip ^ (GetBoolean(value, "vFlip") is true),
        };
    }

    private static IconifyIconSetInfoData? ReadInfo(Dictionary<string, object?> root)
    {
        if (!root.TryGetValue("info", out var infoValue) || infoValue is not Dictionary<string, object?> info)
            return null;

        var result = new IconifyIconSetInfoData
        {
            Name = GetString(info, "name"),
            Version = GetString(info, "version"),
            Category = GetString(info, "category"),
            Palette = GetBoolean(info, "palette"),
        };

        if (GetNumber(info, "total") is { } total)
        {
            result.Total = (int)total;
        }

        if (info.TryGetValue("author", out var authorValue))
        {
            if (authorValue is Dictionary<string, object?> author)
            {
                result.AuthorName = GetString(author, "name");
                result.AuthorUrl = GetString(author, "url");
            }
            else if (authorValue is string authorName)
            {
                result.AuthorName = authorName;
            }
        }

        if (info.TryGetValue("license", out var licenseValue))
        {
            if (licenseValue is Dictionary<string, object?> license)
            {
                result.LicenseTitle = GetString(license, "title");
                result.LicenseSpdx = GetString(license, "spdx");
                result.LicenseUrl = GetString(license, "url");
            }
            else if (licenseValue is string licenseTitle)
            {
                result.LicenseTitle = licenseTitle;
            }
        }

        return result;
    }

    private static string? GetString(Dictionary<string, object?> value, string name) => value.TryGetValue(name, out var result) ? result as string : null;

    private static double? GetNumber(Dictionary<string, object?> value, string name) => value.TryGetValue(name, out var result) && result is double number ? number : null;

    private static bool? GetBoolean(Dictionary<string, object?> value, string name) => value.TryGetValue(name, out var result) && result is bool boolean ? boolean : null;

    /// <summary>An icon, or an alias with the body of its icon and the properties of its whole chain.</summary>
    private sealed class ResolvedIcon
    {
        public ResolvedIcon(string body, IconProperties properties)
        {
            Body = body;
            Properties = properties;
        }

        public string Body { get; }
        public IconProperties Properties { get; }
    }

    private struct IconProperties
    {
        public double? Left;
        public double? Top;
        public double? Width;
        public double? Height;
        public bool? Hidden;
        public int Rotate;
        public bool HFlip;
        public bool VFlip;
    }
}
