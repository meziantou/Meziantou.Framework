using System.Collections.Frozen;

namespace Meziantou.Framework.WebPlatform.Html;

/// <summary>
/// The event handler content attributes the library supports (https://html.spec.whatwg.org/multipage/webappapis.html#event-handler-content-attributes).
/// The elements compile these attributes as event handlers, so the sanitizer and Trusted Types must use the same list: an
/// attribute missing from their list would keep a script the elements run.
/// </summary>
internal static class EventHandlerContentAttributes
{
    /// <summary>The event handlers of the SVG animation elements (https://svgwg.org/specs/animations/#InterfaceSVGAnimationElement).</summary>
    public static IReadOnlyList<string> SvgAnimationTypes { get; } = ["begin", "end", "repeat"];

    /// <summary>The event handlers of the media elements (https://w3c.github.io/encrypted-media/#htmlmediaelement-extensions).</summary>
    public static IReadOnlyList<string> EncryptedMediaTypes { get; } = ["encrypted", "waitingforkey"];

    /// <summary>The event handlers of all the elements (https://fullscreen.spec.whatwg.org/#api: "supported by Element and Document objects").</summary>
    public static IReadOnlyList<string> FullscreenTypes { get; } = ["fullscreenchange", "fullscreenerror"];

    /// <summary>The event types (the names without "on") of every event handler content attribute, whatever the element.</summary>
    public static FrozenSet<string> AllTypes { get; } = FrozenSet.Create(StringComparer.Ordinal, [.. EventHandlerNames.Elements, .. EventHandlerNames.WindowReflecting, .. EncryptedMediaTypes, .. SvgAnimationTypes, .. FullscreenTypes]);

    /// <summary>Whether the attribute (with a null namespace) is an event handler content attribute of any element.</summary>
    public static bool IsEventHandlerContentAttribute(string attribute) => attribute.Length > 2 && attribute.StartsWith("on", StringComparison.Ordinal) && AllTypes.Contains(attribute[2..]);
}
