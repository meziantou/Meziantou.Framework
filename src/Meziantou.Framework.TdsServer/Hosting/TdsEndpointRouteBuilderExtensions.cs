using Meziantou.Framework.Tds.Handler;
using Meziantou.Framework.Tds.QueryEngine;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Meziantou.Framework.Tds.Hosting;

/// <summary>Extension methods for registering TDS callbacks on endpoint builders.</summary>
public static class TdsEndpointRouteBuilderExtensions
{
    /// <summary>Registers the TDS authentication callback.</summary>
    public static IEndpointRouteBuilder MapTdsAuthenticationHandler(this IEndpointRouteBuilder endpoints, TdsAuthenticationDelegate handler)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(handler);

        endpoints.ServiceProvider.GetRequiredService<TdsAuthenticationDelegateHolder>().Handler = handler;
        return endpoints;
    }

    /// <summary>Registers the TDS query callback.</summary>
    public static IEndpointRouteBuilder MapTdsQueryHandler(this IEndpointRouteBuilder endpoints, TdsQueryDelegate handler)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(handler);

        endpoints.ServiceProvider.GetRequiredService<TdsQueryDelegateHolder>().Handler = handler;
        return endpoints;
    }

    /// <summary>Registers the handler of the bulk loads sent by <c>SqlBulkCopy</c>.</summary>
    /// <remarks>This sets <see cref="TdsServerOptions.BulkLoadHandler"/>.</remarks>
    public static IEndpointRouteBuilder MapTdsBulkLoadHandler(this IEndpointRouteBuilder endpoints, TdsBulkLoadHandler handler)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(handler);

        endpoints.ServiceProvider.GetRequiredService<TdsServerOptions>().BulkLoadHandler = handler;
        return endpoints;
    }

    /// <summary>Registers the callback invoked when a client begins, commits or rolls back a transaction, or creates a savepoint.</summary>
    /// <remarks>This sets <see cref="TdsServerOptions.TransactionHandler"/>.</remarks>
    public static IEndpointRouteBuilder MapTdsTransactionHandler(this IEndpointRouteBuilder endpoints, TdsTransactionDelegate handler)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(handler);

        endpoints.ServiceProvider.GetRequiredService<TdsServerOptions>().TransactionHandler = handler;
        return endpoints;
    }

    /// <summary>Registers the callback invoked when an authenticated connection closes.</summary>
    /// <remarks>This sets <see cref="TdsServerOptions.ConnectionClosedHandler"/>.</remarks>
    public static IEndpointRouteBuilder MapTdsConnectionClosedHandler(this IEndpointRouteBuilder endpoints, TdsConnectionClosedDelegate handler)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(handler);

        endpoints.ServiceProvider.GetRequiredService<TdsServerOptions>().ConnectionClosedHandler = handler;
        return endpoints;
    }

    /// <summary>Registers the built-in TDS query engine as the query callback.</summary>
    [RequiresUnreferencedCode(TdsQueryEngine.RequiresUnreferencedCodeMessage)]
    [RequiresDynamicCode(TdsQueryEngine.RequiresDynamicCodeMessage)]
    public static IEndpointRouteBuilder MapTdsQueryEngine(this IEndpointRouteBuilder endpoints, TdsQueryEngineOptions options)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(options);

        endpoints.ServiceProvider.GetRequiredService<TdsQueryDelegateHolder>().Handler = TdsQueryEngine.CreateQueryHandler(options);
        return endpoints;
    }

    /// <summary>Registers both authentication and query callbacks.</summary>
    public static IEndpointRouteBuilder MapTdsHandlers(this IEndpointRouteBuilder endpoints, TdsAuthenticationDelegate authenticate, TdsQueryDelegate query)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(authenticate);
        ArgumentNullException.ThrowIfNull(query);

        endpoints.ServiceProvider.GetRequiredService<TdsAuthenticationDelegateHolder>().Handler = authenticate;
        endpoints.ServiceProvider.GetRequiredService<TdsQueryDelegateHolder>().Handler = query;
        return endpoints;
    }
}
