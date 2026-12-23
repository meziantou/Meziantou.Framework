using System.Reflection;
using Meziantou.AspNetCore.Components.Internals;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Primitives;
using Microsoft.JSInterop;

namespace Meziantou.AspNetCore.Components;

/// <summary>Provides services for synchronizing component properties with URL query string parameters.</summary>
/// <remarks>
/// <para>
/// This service allows you to bind component properties to query string parameters, making it easy to create shareable URLs
/// that preserve component state. Properties must be marked with <see cref="SupplyParameterFromQueryAttribute"/> to be synchronized.
/// To use this service, register it in your dependency injection container using <see cref="QueryStringServiceExtensions.AddQueryStringParameters"/>.
/// </para>
/// </remarks>
/// <example>
/// Register the service in <c>Program.cs</c>:
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../samples/BlazorAppSample/Program.cs" ref:region="QueryStringService_Registration" ref:dedent="true">
/// builder.Services.AddQueryStringParameters();
/// </code>
/// Use it in a component:
/// <code language="razor" xmlns:ref="urn:meziantou:file-referencer" ref:source="../../samples/BlazorAppSample/Examples/QueryStringServiceExample.razor">
/// @inject QueryStringService QueryStringService
///
/// &lt;input type="search" value="@SearchTerm" @onchange="e =&gt; UpdateSearch(e.Value as string)" /&gt;
///
/// @code {
///     [Parameter]
///     [SupplyParameterFromQuery]
///     public string? SearchTerm { get; set; }
///
///     [Parameter]
///     [SupplyParameterFromQuery]
///     public int PageNumber { get; set; } = 1;
///
///     protected override void OnInitialized()
///     {
///         // Read query string parameters and populate properties
///         QueryStringService.SetParametersFromQueryString(this);
///     }
///
///     private async Task UpdateSearch(string? newSearchTerm)
///     {
///         SearchTerm = newSearchTerm;
///         // Update the URL with new query string parameters
///         await QueryStringService.UpdateQueryString(this);
///     }
/// }
/// </code>
/// </example>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "AvailableWaitHandle of the lock is never used, so there is nothing to release")]
public sealed class QueryStringService
{
    private const string ImportPath = "./_content/Meziantou.AspNetCore.Components/QueryString.js";

    private readonly NavigationManager _navigationManager;
    private readonly IJSRuntime _jsRuntime;

    // The updates run one at a time: each one reads the URL, and writes it after some asynchronous calls to the browser
    private readonly SemaphoreSlim _updateLock = new(1, 1);

    // UpdateQueryString changed the URL of the browser without the NavigationManager, whose URL is then out of date
    private bool _urlReplaced;

    /// <summary>Initializes a new instance of the <see cref="QueryStringService"/> class.</summary>
    /// <param name="navigationManager">The navigation manager to use for URL operations.</param>
    /// <param name="jsRuntime">The JavaScript runtime to use for history manipulation.</param>
    public QueryStringService(NavigationManager navigationManager, IJSRuntime jsRuntime)
    {
        _navigationManager = navigationManager;
        _jsRuntime = jsRuntime;
    }

    /// <summary>Reads query string parameters from the current URL and sets them on the component properties marked with <see cref="SupplyParameterFromQueryAttribute"/>.</summary>
    /// <typeparam name="T">The type of the component.</typeparam>
    /// <param name="component">The component whose properties should be populated from the query string.</param>
    public void SetParametersFromQueryString<T>(T component)
        where T : IComponent
    {
        if (!Uri.TryCreate(_navigationManager.Uri, UriKind.RelativeOrAbsolute, out var uri))
            throw new InvalidOperationException("The current url is not a valid URI. Url: " + _navigationManager.Uri);

        // Parse the query string
        var queryString = QueryHelpers.ParseQuery(uri.Query);

        // Enumerate all properties of the component
        foreach (var property in GetProperties<T>())
        {
            // Get the name of the parameter to read from the query string
            var parameterName = GetQueryStringParameterName(property);
            if (parameterName is null)
                continue; // The property is not decorated by [QueryStringParameterAttribute]

            if (queryString.TryGetValue(parameterName, out var value))
            {
                // Convert the value from string to the actual property type. The query string is user-controlled,
                // so an unparsable value must leave the property untouched instead of throwing.
                if (property.PropertyType.IsSZArray)
                {
                    if (ValueConverter.TryConvertFromStrings([.. value], property.PropertyType.GetElementType()!, out var array))
                    {
                        property.SetValue(component, array);
                    }
                }
                else if (ValueConverter.TryConvertFromString(value.Count > 0 ? value[0] : null, property.PropertyType, out var convertedValue))
                {
                    property.SetValue(component, convertedValue);
                }
            }
        }
    }

    /// <summary>Updates the URL query string with values from component properties marked with <see cref="SupplyParameterFromQueryAttribute"/>.</summary>
    /// <remarks>The other parameters of the URL are kept. A collection is written as one parameter per item.</remarks>
    /// <typeparam name="T">The type of the component.</typeparam>
    /// <param name="component">The component whose properties should be written to the query string.</param>
    /// <param name="reloadPage">When <see langword="true"/> (the default), the new URL is applied by navigating to it, so the Blazor router re-renders the page. This is a client-side navigation, not a full browser reload. When <see langword="false"/>, the URL is updated in place using the browser's history API and nothing is re-rendered.</param>
    /// <param name="cancellationToken">A cancellation token to cancel the operation.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    public async ValueTask UpdateQueryString<T>(T component, bool reloadPage = true, CancellationToken cancellationToken = default)
        where T : IComponent
    {
        // Get the values of the parameters of the component. A parameter without values is removed from the URL.
        var componentParameters = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in GetProperties<T>())
        {
            var parameterName = GetQueryStringParameterName(property);
            if (parameterName is null)
                continue;

            componentParameters[parameterName] = property.GetValue(component) switch
            {
                null => [],
                System.Collections.IEnumerable values when ValueConverter.IsCollection(values) => ValueConverter.ConvertItemsToStrings(values),
                var value => ValueConverter.ConvertToString(value) is { } text ? [text] : [],
            };
        }

        try
        {
            await _updateLock.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            await UpdateQueryStringCore(componentParameters, reloadPage, cancellationToken);
        }
        finally
        {
            _updateLock.Release();
        }
    }

    private async ValueTask UpdateQueryStringCore(Dictionary<string, string[]> componentParameters, bool reloadPage, CancellationToken cancellationToken)
    {
        if (!reloadPage)
        {
            // The script reads the current URL and replaces it in a single call. The URL of the NavigationManager does not
            // contain the previous changes made here, and another component may be updating its own parameters.
            var scriptParameters = componentParameters.Select(static parameter => new { name = parameter.Key, values = parameter.Value }).ToArray();
            // The browser may run the script even if the call is canceled, so the URL is considered as replaced before the call.
            _urlReplaced = true;
            await InvokeScriptAsync(module => module.InvokeVoidAsync("updateQueryString", cancellationToken, [scriptParameters]), cancellationToken);
            return;
        }

        var currentUrl = _navigationManager.Uri;
        if (_urlReplaced)
        {
            if (!await InvokeScriptAsync(async module => currentUrl = await module.InvokeAsync<string>("getUrl", cancellationToken), cancellationToken))
                return;

            _urlReplaced = false;
        }

        if (!Uri.TryCreate(currentUrl, UriKind.RelativeOrAbsolute, out var uri))
            throw new InvalidOperationException("The current url is not a valid URI. Url: " + currentUrl);

        var parameters = QueryHelpers.ParseQuery(uri.Query);
        foreach (var (name, values) in componentParameters)
        {
            if (values.Length is 0)
            {
                parameters.Remove(name);
            }
            else
            {
                parameters[name] = values;
            }
        }

        // Compute the new URL
        var newUri = uri.GetComponents(UriComponents.Scheme | UriComponents.Host | UriComponents.Port | UriComponents.Path | UriComponents.Fragment, UriFormat.UriEscaped);
        foreach (var parameter in parameters)
        {
            foreach (var value in parameter.Value)
            {
                newUri = QueryHelpers.AddQueryString(newUri, parameter.Key, value);
            }
        }

        _navigationManager.NavigateTo(newUri);
    }

    // Returns false when the call was canceled
    private async ValueTask<bool> InvokeScriptAsync(Func<IJSObjectReference, ValueTask> action, CancellationToken cancellationToken)
    {
        try
        {
            // The browser keeps the module, so importing it again does not load it again
            await using var module = await _jsRuntime.InvokeAsync<IJSObjectReference>("import", cancellationToken, ImportPath);
            await action(module);
            return true;
        }
        catch (Exception ex) when (ex is JSDisconnectedException or OperationCanceledException or ObjectDisposedException)
        {
            // The component or the circuit is going away
            return false;
        }
    }

    private static PropertyInfo[] GetProperties<T>()
    {
        return typeof(T).GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.FlattenHierarchy);
    }

    private static string? GetQueryStringParameterName(PropertyInfo property)
    {
        if (property.GetCustomAttribute<ParameterAttribute>() is not null && property.GetCustomAttribute<SupplyParameterFromQueryAttribute>() is { } supplyAttribute)
            return supplyAttribute.Name ?? property.Name;

        return null;
    }
}
