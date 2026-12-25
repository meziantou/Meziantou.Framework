using Microsoft.Extensions.Http;
using Microsoft.Extensions.Options;

namespace Meziantou.Framework.Internals;

/// <summary>
/// Configures the default client of the mock, which forwards the requests, so that the client under test gets the response
/// of the upstream server as is: the redirects are not followed, and the cookies are not kept from one request to the next.
/// </summary>
/// <remarks>
/// A filter runs before the configuration of the client. Otherwise, this handler would replace the one that the services
/// of the mock set (AddHttpClient(""), ConfigureHttpClientDefaults), and the requests would reach the network.
/// </remarks>
[SuppressMessage("Performance", "CA1812", Justification = "Use by dependency injection")]
internal sealed class DefaultHttpMessageHandlerBuilderFilter : IHttpMessageHandlerBuilderFilter
{
    public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next)
    {
        return builder =>
        {
            // The browser follows the redirects and manages the cookies itself: SocketsHttpHandler does not work there
            if (builder.Name == Options.DefaultName && !OperatingSystem.IsBrowser())
            {
                builder.PrimaryHandler = new SocketsHttpHandler
                {
                    AllowAutoRedirect = false,
                    UseCookies = false,
                };
            }

            next(builder);
        };
    }
}
