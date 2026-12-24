using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
#if !NET11_0_OR_GREATER
using Microsoft.AspNetCore.Antiforgery;
#endif

namespace Meziantou.AspNetCore.ServiceDefaults;

/// <summary>Places the middleware whose position depends on what the application adds after the default ones.</summary>
/// <remarks>
/// <see cref="WebApplication"/> adds the authentication and the authorization at the very start of the pipeline, before the
/// forwarded headers and the HTTPS redirection, when the application does not add them. What the application adds is only
/// known when the host starts, so <see cref="OnStarting"/> takes the decisions, before the pipeline is built.
/// </remarks>
internal sealed class DefaultMiddlewarePipeline
{
    // WebApplicationBuilder and the UseXxx methods use these properties to know which middleware the application adds
    private const string EndpointRouteBuilderKey = "__EndpointRouteBuilder";
    private const string AuthenticationMiddlewareSetKey = "__AuthenticationMiddlewareSet";
    private const string AuthorizationMiddlewareSetKey = "__AuthorizationMiddlewareSet";

    private readonly IApplicationBuilder _app;
    private readonly bool _useAntiforgery;
    private bool _addAuthentication;
    private bool _addAuthorization;
    private bool _isStarted;

    public DefaultMiddlewarePipeline(WebApplication app, bool useAntiforgery)
    {
        _app = app;
        _useAntiforgery = useAntiforgery;
    }

    /// <summary>Adds the authentication and the authorization here, unless the application adds them itself.</summary>
    public void UseImplicitAuthentication()
    {
        // The delegate runs when the pipeline is built, so after OnStarting
        _app.Use(next =>
        {
            if (!_addAuthentication && !_addAuthorization)
                return next;

            var branch = _app.New();

            // The request is already authenticated when the exception handler executes it again to render the error
            branch.UseWhen(static context => context.Features.Get<IExceptionHandlerPathFeature>() is null, builder =>
            {
                if (_addAuthentication)
                {
                    builder.UseAuthentication();
                }

                if (_addAuthorization)
                {
                    builder.UseAuthorization();
                }
            });
            branch.Run(next);
            return branch.Build();
        });
    }

    /// <summary>Called when the application has added all its middleware, before the pipeline is built.</summary>
    public void OnStarting()
    {
        if (_isStarted)
            return;

        _isStarted = true;

        var hasExplicitRouting = _app.Properties.ContainsKey(EndpointRouteBuilderKey);
        var hasExplicitAuthentication = _app.Properties.ContainsKey(AuthenticationMiddlewareSetKey) || _app.Properties.ContainsKey(AuthorizationMiddlewareSetKey);

#if NET11_0_OR_GREATER
        // Since .NET 11, WebApplication adds the authentication right after the UseRouting call of the application,
        // which is after the default middleware
        if (!hasExplicitRouting)
#endif
        {
            _addAuthentication = TryReplaceImplicitMiddleware(AuthenticationMiddlewareSetKey, typeof(IAuthenticationSchemeProvider));
            _addAuthorization = TryReplaceImplicitMiddleware(AuthorizationMiddlewareSetKey, typeof(IAuthorizationHandlerProvider));
        }

        if (_useAntiforgery && (hasExplicitRouting || hasExplicitAuthentication))
        {
            // The token of a user is only valid once the user is authenticated, and the middleware needs the endpoint. The
            // default antiforgery middleware runs before the ones of the application, so validate the token again after them.
#if !NET11_0_OR_GREATER
            // Reading the form fails when a previous validation has failed. The middleware removes the previous result since .NET 11.
            _app.Use(static (context, next) =>
            {
                context.Features.Set<IAntiforgeryValidationFeature>(null);
                return next(context);
            });
#endif
            _app.UseAntiforgery();
        }
    }

    // Same conditions as WebApplicationBuilder, which does not add the middleware when the property is set
    private bool TryReplaceImplicitMiddleware(string key, Type serviceType)
    {
        if (_app.Properties.ContainsKey(key) || _app.ApplicationServices.GetService<IServiceProviderIsService>()?.IsService(serviceType) is not true)
            return false;

        _app.Properties[key] = true;
        return true;
    }
}
