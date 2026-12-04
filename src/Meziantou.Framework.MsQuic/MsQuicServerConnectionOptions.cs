using System.Net.Security;

namespace Meziantou.Framework.MsQuic;

/// <summary>The options of a connection a <see cref="MsQuicListener"/> accepts.</summary>
public sealed class MsQuicServerConnectionOptions : MsQuicConnectionOptions
{
    /// <summary>
    /// Gets or sets the TLS options. <see cref="SslServerAuthenticationOptions.ServerCertificate"/> or
    /// <see cref="SslServerAuthenticationOptions.ServerCertificateContext"/> is required. Client certificates are not
    /// supported: setting <see cref="SslServerAuthenticationOptions.ClientCertificateRequired"/> or
    /// <see cref="SslServerAuthenticationOptions.RemoteCertificateValidationCallback"/> throws an <see cref="ArgumentException"/>
    /// instead of accepting the clients without authenticating them.
    /// </summary>
    public SslServerAuthenticationOptions ServerAuthenticationOptions { get; set; } = new();

    internal static void Validate(MsQuicServerConnectionOptions options)
    {
        MsQuicConnectionOptions.Validate(options);
        var authenticationOptions = options.ServerAuthenticationOptions;
        if (authenticationOptions is null || (authenticationOptions.ServerCertificate is null && authenticationOptions.ServerCertificateContext is null))
            throw new ArgumentException($"{nameof(ServerAuthenticationOptions)} must set a server certificate.", nameof(options));

        // The server never requests a client certificate: an application that relies on these options would accept the
        // clients without authenticating them
        if (authenticationOptions.ClientCertificateRequired)
            throw new ArgumentException($"Client certificates are not supported: {nameof(ServerAuthenticationOptions)}.{nameof(SslServerAuthenticationOptions.ClientCertificateRequired)} must be false.", nameof(options));

        if (authenticationOptions.RemoteCertificateValidationCallback is not null)
            throw new ArgumentException($"Client certificates are not supported: {nameof(ServerAuthenticationOptions)}.{nameof(SslServerAuthenticationOptions.RemoteCertificateValidationCallback)} must be null.", nameof(options));
    }
}
