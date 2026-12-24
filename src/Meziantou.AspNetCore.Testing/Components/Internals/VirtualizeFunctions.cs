using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.AspNetCore.Testing.Components.Internals;

/// <summary>The functions that <c>Virtualize</c> calls: an observer for each component.</summary>
internal sealed class VirtualizeFunctions(PageJSRuntime runtime)
{
    private readonly Dictionary<object, VirtualizeObserver> _observers = new(ReferenceEqualityComparer.Instance);

    /// <param name="component">The <c>DotNetObjectReference</c> of the component.</param>
    /// <param name="spacerBefore">The element that takes the place of the items before the rendered ones.</param>
    /// <param name="spacerAfter">The element that takes the place of the items after the rendered ones.</param>
    /// <param name="anchorMode">The anchor mode, or null for the versions of the component that have none.</param>
    public void Initialize(object component, Element? spacerBefore, Element? spacerAfter, VirtualizeAnchorMode? anchorMode)
    {
        // The component can be removed before the call
        if (spacerBefore is HtmlElement before && spacerAfter is HtmlElement after)
        {
            _observers[component] = new VirtualizeObserver(runtime, component, before, after, anchorMode);
        }
    }

    public VirtualizeObserver? Get(object component) => _observers.GetValueOrDefault(component);

    public void Dispose(object component)
    {
        if (_observers.Remove(component, out var observer))
        {
            observer.Dispose();
        }

        (component as IDisposable)?.Dispose();
    }
}
