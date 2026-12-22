using System.Collections.Frozen;

namespace Meziantou.Framework.Language.Css.Internals;

/// <summary>The pseudo-classes and pseudo-elements a browser knows, as of the CSS specifications of 2026.</summary>
/// <remarks>
/// A selector naming one that is not here is still parsed, and reported as a warning: a browser drops the whole rule,
/// but the name may simply be newer than this list. Vendor-prefixed names are never reported.
/// </remarks>
internal static class KnownNames
{
    public static readonly FrozenSet<string> PseudoClasses = Set(
        "active", "active-view-transition", "any-link", "autofill", "blank", "buffering", "checked", "closed", "current", "default", "defined",
        "disabled", "empty", "enabled", "first-child", "first-of-type", "focus", "focus-visible", "focus-within", "fullscreen",
        "future", "has-slotted", "host", "hover", "in-range", "indeterminate", "invalid", "last-child", "last-of-type", "link",
        "local-link", "modal", "muted", "only-child", "only-of-type", "open", "optional", "out-of-range", "past", "paused",
        "picture-in-picture", "placeholder-shown", "playing", "popover-open", "read-only", "read-write", "required", "root",
        "scope", "seeking", "stalled", "target", "target-current", "target-within", "user-invalid", "user-valid", "valid", "visited",
        "volume-locked", "xr-overlay");

    public static readonly FrozenSet<string> FunctionalPseudoClasses = Set(
        "active-view-transition-type", "current", "dir", "has", "heading", "host", "host-context", "is", "lang", "not", "nth-child",
        "nth-col", "nth-last-child", "nth-last-col", "nth-last-of-type", "nth-of-type", "state", "where");

    public static readonly FrozenSet<string> PseudoElements = Set(
        "after", "backdrop", "before", "checkmark", "column", "cue", "cue-region", "details-content", "file-selector-button", "first-letter",
        "first-line", "grammar-error", "marker", "picker-icon", "placeholder", "scroll-marker", "scroll-marker-group", "search-text",
        "selection", "spelling-error", "target-text", "view-transition");

    public static readonly FrozenSet<string> FunctionalPseudoElements = Set(
        "cue", "cue-region", "highlight", "part", "picker", "scroll-button", "slotted", "view-transition-group", "view-transition-image-pair",
        "view-transition-new", "view-transition-old");

    /// <summary>Determines whether <paramref name="name"/> is a pseudo-element, written with or without arguments.</summary>
    public static bool IsPseudoElement(string name) => PseudoElements.Contains(name) || FunctionalPseudoElements.Contains(name);

    /// <summary>Determines whether the pseudo-element <paramref name="next"/> can come right after <paramref name="previous"/>.</summary>
    /// <remarks>
    /// A pseudo-element cannot follow another one unless a specification says so: <c>::marker</c> after <c>::before</c>, or
    /// anything after one that stands for an element, such as <c>::part()</c>. Nothing is known about an unknown name, so it
    /// can be anywhere.
    /// </remarks>
    public static bool CanFollowPseudoElement(string previous, string next)
    {
        if (!IsPseudoElement(next))
            return true;

        next = CssIdentifier.ToAsciiLowerCase(next);
        return CssIdentifier.ToAsciiLowerCase(previous) switch
        {
            "before" or "after" => next is "marker",
            "column" => next is "scroll-marker",
            "backdrop" or "cue" or "cue-region" or "first-letter" or "first-line" or "grammar-error" or "highlight" or "marker" or "placeholder" or "scroll-button"
                or "scroll-marker" or "scroll-marker-group" or "search-text" or "selection" or "spelling-error" or "target-text" or "view-transition"
                or "view-transition-group" or "view-transition-image-pair" or "view-transition-new" or "view-transition-old" => false,
            _ => true,
        };
    }

    private static FrozenSet<string> Set(params string[] names) => names.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
}
