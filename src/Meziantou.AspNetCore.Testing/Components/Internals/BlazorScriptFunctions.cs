using Meziantou.AspNetCore.Testing.Components.JSInterop;
using Meziantou.Framework.WebPlatform.Dom;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Meziantou.AspNetCore.Testing.Components.Internals;

/// <summary>
/// The functions of the script of Blazor that the components of ASP.NET Core call. The test host implements them, so the
/// components work whether the page runs JavaScript or not.
/// </summary>
internal sealed class BlazorScriptFunctions
{
    private readonly Func<Document> _document;
    private readonly Func<Node, bool> _isRenderedByComponent;
    private readonly Dictionary<string, Func<IReadOnlyList<object?>, Task<object?>>> _functions = new(StringComparer.Ordinal);

    // The <NavigationLock> components that confirm the external navigations
    private readonly HashSet<string> _navigationPrompts = new(StringComparer.Ordinal);

    public BlazorScriptFunctions(Func<Document> document, PageJSRuntime runtime, Func<Node, bool> isRenderedByComponent)
    {
        _document = document;
        _isRenderedByComponent = isRenderedByComponent;

        // ElementReference.FocusAsync(), <FocusOnNavigate>
        Add("domWrapper.focus", arguments => Focus(GetElement(arguments[0]), preventScroll: arguments is [_, true]));
        Add("domWrapper.focusBySelector", arguments => FocusBySelector((string)arguments[0]!));

        // <NavigationLock ConfirmExternalNavigation="true" />
        Add("NavigationLock.enableNavigationPrompt", arguments => EnableNavigationPrompt((string)arguments[0]!));
        Add("NavigationLock.disableNavigationPrompt", arguments => DisableNavigationPrompt((string)arguments[0]!));

        // <HeadOutlet>
        AddFunction("PageTitle.getAndRemoveExistingTitle", _ => GetAndRemoveExistingTitle());

        // <InputFile>
        var inputFile = new InputFileFunctions(runtime);
        Add("InputFile.init", arguments => inputFile.Initialize(arguments[0]!, GetElement(arguments[1])));
        AddFunction("InputFile.readFileData", async arguments => await inputFile.ReadFileDataAsync(GetElement(arguments[0]), (int)arguments[1]!).ConfigureAwait(true));
        AddFunction("InputFile.toImageFile", async arguments => await inputFile.ConvertToImageFileAsync(GetElement(arguments[0]), (int)arguments[1]!, (string)arguments[2]!, (int)arguments[3]!, (int)arguments[4]!).ConfigureAwait(true));

        // <Virtualize>. The mode is an argument since .NET 11
        var virtualize = new VirtualizeFunctions(runtime);
        Add("Virtualize.init", arguments => virtualize.Initialize(arguments[0]!, GetElement(arguments[1]), GetElement(arguments[2]), arguments is [_, _, _, int mode, ..] ? (VirtualizeAnchorMode)mode : null));
        Add("Virtualize.dispose", arguments => virtualize.Dispose(arguments[0]!));
        AddObserverFunction("scrollToBottom", (observer, _) => observer.ScrollToBottom());
        AddObserverFunction("refreshObservers", (observer, arguments) => observer.Refresh(refreshViewport: arguments is [_, _, true]));
        AddObserverFunction("setAnchorMode", (observer, arguments) => observer.SetAnchorMode((VirtualizeAnchorMode)(int)arguments[1]!));
        AddObserverFunction("restoreAnchor", (observer, arguments) => observer.RestoreAnchor(onNextMutation: arguments is [_, true]));
        AddObserverFunction("beginProgrammaticScroll", (observer, _) => observer.BeginProgrammaticScroll());
        AddFunction("Virtualize.alignToItem", arguments => Task.FromResult<object?>(virtualize.Get(arguments[0]!)?.AlignToItem((int)arguments[1]!)));
        AddFunction("Virtualize.isFollowingTop", arguments => Task.FromResult<object?>(virtualize.Get(arguments[0]!) is { IsFollowingTop: true }));
        AddFunction("Virtualize.isFollowingBottom", arguments => Task.FromResult<object?>(virtualize.Get(arguments[0]!) is { IsFollowingBottom: true }));

        void AddObserverFunction(string name, Action<VirtualizeObserver, IReadOnlyList<object?>> function) => Add("Virtualize." + name, arguments =>
        {
            if (virtualize.Get(arguments[0]!) is { } observer)
            {
                function(observer, arguments);
            }
        });
    }

    /// <summary>Determines whether the test host implements a function.</summary>
    /// <param name="identifier">The identifier of the function (<c>Blazor._internal.InputFile.init</c>).</param>
    public bool IsSupported(string identifier) => _functions.ContainsKey(identifier);

    /// <summary>Calls a function. The caller runs on the event loop of the page.</summary>
    /// <param name="invocation">The call of a supported function.</param>
    public Task<object?> InvokeAsync(JSInvocation invocation) => _functions[invocation.Identifier](invocation.Arguments);

    public Element? GetElement(ElementReference reference) => _document().QuerySelector("[" + ElementReferences.GetAttributeName(reference.Id) + "]");

    private Element? GetElement(object? reference) => reference is ElementReference { Id: not null } elementReference ? GetElement(elementReference) : null;

    private void Add(string name, Action<IReadOnlyList<object?>> function) => AddFunction(name, arguments =>
    {
        function(arguments);
        return Task.FromResult<object?>(null);
    });

    private void AddFunction(string name, Func<IReadOnlyList<object?>, Task<object?>> function) => _functions.Add("Blazor._internal." + name, function);

    private static void Focus(Element? element, bool preventScroll)
    {
        switch (element)
        {
            case HtmlElement htmlElement:
                htmlElement.Focus(new FocusOptions { PreventScroll = preventScroll });
                break;

            case SvgElement svgElement when svgElement.HasAttribute("tabindex"):
                svgElement.Focus(new FocusOptions { PreventScroll = preventScroll });
                break;

            case SvgElement:
                throw new JSException("Unable to focus an SVG element that does not have a tabindex.");

            default:
                throw new JSException("Unable to focus an invalid element.");
        }
    }

    private void FocusBySelector(string selector)
    {
        if (_document().QuerySelector(selector) is not { } element)
            return;

        // An element without tabindex, as the headings of the pages (FocusOnNavigate), cannot get the focus
        if (!element.HasAttribute("tabindex"))
        {
            element.SetAttribute("tabindex", "-1");
        }

        Focus(element, preventScroll: true);
    }

    private void EnableNavigationPrompt(string id)
    {
        if (_navigationPrompts.Add(id) && _navigationPrompts.Count == 1)
        {
            _document().DefaultView?.AddEventListener("beforeunload", OnBeforeUnload);
        }
    }

    private void DisableNavigationPrompt(string id)
    {
        if (_navigationPrompts.Remove(id) && _navigationPrompts.Count == 0)
        {
            _document().DefaultView?.RemoveEventListener("beforeunload", OnBeforeUnload);
        }
    }

    private static void OnBeforeUnload(Event domEvent) => domEvent.PreventDefault();

    /// <summary>Removes the titles of the host page, which the title of a component replaces, and returns the last one.</summary>
    private Task<object?> GetAndRemoveExistingTitle()
    {
        string? result = null;
        if (_document().Head is { } head)
        {
            var titles = head.GetElementsByTagName("title").Where(title => !_isRenderedByComponent(title)).ToArray();
            result = titles.LastOrDefault()?.TextContent;
            foreach (var title in titles)
            {
                title.Remove();
            }
        }

        return Task.FromResult<object?>(result);
    }
}
