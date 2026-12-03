using System.Text.Json;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Wpt.Runner;

/// <summary>
/// The overrides of the viewport of the top-level browsing context set by the WebDriver BiDi commands of the test driver
/// (testdriver-vendor.js): <c>browsingContext.setViewport</c> (the device pixel ratio), <c>emulation.setMediaFeaturesOverride</c>,
/// <c>emulation.setScrollbarTypeOverride</c>, <c>emulation.setTouchOverride</c> and <c>emulation.setViewportMetaOverride</c>. A command sets the overrides it
/// names: a null value removes one.
/// </summary>
internal sealed class WptViewportOverrides
{
    private readonly Dictionary<string, string> _mediaFeatures = new(StringComparer.Ordinal);
    private double? _devicePixelRatio;
    private int? _maxTouchPoints;
    private bool? _overlayScrollbars;
    private bool? _viewportMeta;

    /// <summary>Applies the overrides of a command (the JSON object of testdriver-vendor.js).</summary>
    public void Apply(JsonElement overrides)
    {
        foreach (var property in overrides.EnumerateObject())
        {
            switch (property.Name)
            {
                case "devicePixelRatio":
                    _devicePixelRatio = property.Value.ValueKind == JsonValueKind.Number ? property.Value.GetDouble() : null;
                    break;

                case "maxTouchPoints":
                    _maxTouchPoints = property.Value.ValueKind == JsonValueKind.Number ? property.Value.GetInt32() : null;
                    break;

                case "overlayScrollbars":
                    _overlayScrollbars = GetBoolean(property.Value);
                    break;

                case "viewportMeta":
                    _viewportMeta = GetBoolean(property.Value);
                    break;

                case "resetMediaFeatures" when property.Value.ValueKind == JsonValueKind.True:
                    _mediaFeatures.Clear();
                    break;

                case "mediaFeatures":
                    foreach (var feature in property.Value.EnumerateObject())
                    {
                        if (feature.Value.ValueKind == JsonValueKind.String)
                        {
                            _mediaFeatures[feature.Name] = feature.Value.GetString()!;
                        }
                        else
                        {
                            _mediaFeatures.Remove(feature.Name);
                        }
                    }

                    break;
            }
        }
    }

    /// <summary>Returns the viewport of the runner with the overrides.</summary>
    public ViewportOptions Create(ViewportOptions viewport)
    {
        if (_devicePixelRatio is { } devicePixelRatio)
        {
            viewport = viewport with { DevicePixelRatio = devicePixelRatio };
        }

        if (_maxTouchPoints is { } maxTouchPoints)
        {
            viewport = viewport with { MaxTouchPoints = maxTouchPoints };
        }

        if (_overlayScrollbars is true)
        {
            viewport = viewport with { ScrollbarThickness = 0 };
        }

        if (_viewportMeta is true)
        {
            viewport = viewport with { IsMobile = true };
        }

        foreach (var (name, value) in _mediaFeatures)
        {
            viewport = (name, value) switch
            {
                ("prefers-color-scheme", "dark") => viewport with { PreferredColorScheme = PreferredColorScheme.Dark },
                ("prefers-color-scheme", "light") => viewport with { PreferredColorScheme = PreferredColorScheme.Light },
                ("prefers-reduced-motion", _) => viewport with { PrefersReducedMotion = value == "reduce" },
                ("prefers-reduced-transparency", _) => viewport with { PrefersReducedTransparency = value == "reduce" },
                ("prefers-contrast", "more") => viewport with { PreferredContrast = PreferredContrast.More },
                ("prefers-contrast", "less") => viewport with { PreferredContrast = PreferredContrast.Less },
                ("prefers-contrast", "custom") => viewport with { PreferredContrast = PreferredContrast.Custom },
                ("prefers-contrast", "no-preference") => viewport with { PreferredContrast = PreferredContrast.NoPreference },
                ("forced-colors", _) => viewport with { ForcedColors = value == "active" },
                _ => viewport,
            };
        }

        return viewport;
    }

    private static bool? GetBoolean(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };
}
