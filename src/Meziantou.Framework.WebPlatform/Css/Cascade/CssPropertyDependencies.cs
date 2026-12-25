using System.Collections.Frozen;

namespace Meziantou.Framework.WebPlatform.Css.Cascade;

/// <summary>What the values of the properties of an element change in the rest of the document.</summary>
internal static class CssPropertyDependencies
{
    /// <summary>
    /// The properties that are not inherited and whose value changes neither the computed values of the descendants that do not
    /// explicitly inherit it, nor the size of the element (the container-relative lengths of the descendants).
    /// </summary>
    private static readonly FrozenSet<string> PaintingProperties = FrozenSet.Create(StringComparer.Ordinal,
        "opacity", "transform", "transform-origin", "translate", "rotate", "scale", "perspective", "perspective-origin",
        "offset-path", "offset-distance", "offset-rotate", "offset-anchor", "offset-position",
        "filter", "backdrop-filter", "mix-blend-mode", "clip-path", "box-shadow", "z-index",
        "background-color", "background-image", "background-position-x", "background-position-y", "background-size",
        "border-top-color", "border-right-color", "border-bottom-color", "border-left-color",
        "outline-color", "outline-width", "outline-offset", "outline-style", "text-decoration-color");

    /// <summary>
    /// The properties that are not inherited and that change the position or the size of the element: the computed values of the
    /// descendants only depend on them through the size of a query container. The <c>transition-*</c> properties only affect the
    /// element.
    /// </summary>
    private static readonly FrozenSet<string> GeometryProperties = FrozenSet.Create(StringComparer.Ordinal,
        "top", "right", "bottom", "left", "width", "height", "min-width", "min-height", "max-width", "max-height",
        "margin-top", "margin-right", "margin-bottom", "margin-left", "padding-top", "padding-right", "padding-bottom", "padding-left",
        "border-top-width", "border-right-width", "border-bottom-width", "border-left-width",
        "transition-property", "transition-duration", "transition-delay", "transition-timing-function", "transition-behavior");

    /// <summary>
    /// The properties that place the box of the element in its containing block, or that apply to it once it is laid out: neither the
    /// layout of its contents nor its size in a given containing block depends on them.
    /// </summary>
    private static readonly FrozenSet<string> PlacementProperties = FrozenSet.Create(StringComparer.Ordinal,
        "top", "right", "bottom", "left", "z-index", "opacity", "transform", "transform-origin", "translate", "rotate", "scale");

    /// <summary>
    /// Returns whether a change of the value of a physical longhand of an element does not change the layout of its contents (see
    /// <see cref="PlacementProperties"/>), unless its box starts or stops being the containing block of positioned descendants, or
    /// its insets give it another size: its containing block then lays it out in another constraint space.
    /// </summary>
    public static bool OnlyPlacesElement(string property) => PlacementProperties.Contains(property);

    /// <summary>
    /// Returns whether a change of the value of a physical longhand or of a custom property of an element does not change the computed
    /// values of its descendants, unless one of its children explicitly inherits it (see <see cref="ComputedStyle.MayExplicitlyInherit"/>).
    /// </summary>
    /// <param name="property">The name of the property.</param>
    /// <param name="containerSizes">Whether the styles of the document depend on the size of a query container.</param>
    public static bool OnlyAffectsElement(string property, bool containerSizes) => PaintingProperties.Contains(property) || (!containerSizes && GeometryProperties.Contains(property));

    /// <summary>Returns whether the value of a longhand is only used to paint the element (see <see cref="PaintingProperties"/>).</summary>
    public static bool OnlyAffectsPaintingOfElement(string property) => PaintingProperties.Contains(property);
}
