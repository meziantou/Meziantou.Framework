using System.Net;
using System.Net.Sockets;
using Meziantou.Framework.WebPlatform.Urls;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// The address space of an IP address (https://wicg.github.io/local-network-access/#ip-address-space): who can reach the
/// servers of the address.
/// </summary>
/// <seealso href="https://wicg.github.io/local-network-access/#enumdef-ipaddressspace"/>
[IdlInterface("IPAddressSpace", "https://wicg.github.io/local-network-access/#enumdef-ipaddressspace")]
public enum IPAddressSpace
{
    /// <summary>The addresses of the Internet, which have the same target for every device.</summary>
    /// <seealso href="https://wicg.github.io/local-network-access/#dom-ipaddressspace-public"/>
    [IdlMember("public", "https://wicg.github.io/local-network-access/#dom-ipaddressspace-public")]
    Public,

    /// <summary>The addresses whose target depends on the network of the device (e.g. <c>192.168.0.0/16</c>).</summary>
    /// <seealso href="https://wicg.github.io/local-network-access/#dom-ipaddressspace-local"/>
    [IdlMember("local", "https://wicg.github.io/local-network-access/#dom-ipaddressspace-local")]
    Local,

    /// <summary>The addresses of the device itself (e.g. <c>127.0.0.1</c>).</summary>
    /// <seealso href="https://wicg.github.io/local-network-access/#dom-ipaddressspace-loopback"/>
    [IdlMember("loopback", "https://wicg.github.io/local-network-access/#dom-ipaddressspace-loopback")]
    Loopback,
}

/// <summary>
/// Local Network Access (https://wicg.github.io/local-network-access/): the requests of a document or a worker loaded from a
/// public address to a local or a loopback address need the <c>local-network</c> or the <c>loopback-network</c> permission,
/// so that a web site cannot attack the devices of the network of the user.
/// </summary>
/// <remarks>
/// The address spaces are the ones of the responses of the loader (<see cref="DocumentResource.AddressSpace"/>). As in
/// Chromium, only the requests of the public clients are checked (the specification also restricts the requests of the local
/// clients to the loopback addresses), and the navigations of the top-level navigables are not. A client whose address space
/// is not known (e.g. a document loaded from a string) is not checked, and has no exemption of the mixed content checks.
/// </remarks>
internal static class LocalNetworkAccess
{
    // https://wicg.github.io/local-network-access/#non-public-ip-address-blocks: the first block that contains the address
    private static readonly (IPNetwork Network, IPAddressSpace AddressSpace)[] NonPublicAddressBlocks =
    [
        (IPNetwork.Parse("127.0.0.0/8"), IPAddressSpace.Loopback),
        (IPNetwork.Parse("10.0.0.0/8"), IPAddressSpace.Local),
        (IPNetwork.Parse("100.64.0.0/10"), IPAddressSpace.Local),
        (IPNetwork.Parse("172.16.0.0/12"), IPAddressSpace.Local),
        (IPNetwork.Parse("192.168.0.0/16"), IPAddressSpace.Local),
        (IPNetwork.Parse("198.18.0.0/15"), IPAddressSpace.Loopback),
        (IPNetwork.Parse("169.254.0.0/16"), IPAddressSpace.Local),
        (IPNetwork.Parse("::1/128"), IPAddressSpace.Loopback),
        (IPNetwork.Parse("fc00::/7"), IPAddressSpace.Local),
        (IPNetwork.Parse("fe80::/10"), IPAddressSpace.Local),
        (IPNetwork.Parse("fec0::/10"), IPAddressSpace.Local),
        (IPNetwork.Parse("0.0.0.0/32"), IPAddressSpace.Loopback),
        (IPNetwork.Parse("0.0.0.0/8"), IPAddressSpace.Local),
        (IPNetwork.Parse("::/128"), IPAddressSpace.Loopback),
        (IPNetwork.Parse("2001:db8::/32"), IPAddressSpace.Local),
        (IPNetwork.Parse("3fff::/20"), IPAddressSpace.Local),
    ];

    /// <summary>https://wicg.github.io/local-network-access/#determine-the-ip-address-space</summary>
    public static IPAddressSpace GetAddressSpace(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        else if (address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId != 0)
        {
            // The scope (the interface of a link-local address) is not part of the address
            address = new IPAddress(address.GetAddressBytes());
        }

        foreach (var (network, addressSpace) in NonPublicAddressBlocks)
        {
            if (network.Contains(address))
                return addressSpace;
        }

        return IPAddressSpace.Public;
    }

    /// <summary>
    /// The address space of the host of a URL that is known without resolving it: an IP address, or a name of the loopback
    /// interface (https://www.rfc-editor.org/rfc/rfc6761#section-6.3). Null for the other hosts.
    /// </summary>
    public static IPAddressSpace? GetAddressSpace(UrlRecord url)
    {
        if (url.Host is not { } host)
            return null;

        return host.Kind switch
        {
            UrlHostKind.IPv4 or UrlHostKind.IPv6 => IPAddress.TryParse(host.Serialized, out var address) ? GetAddressSpace(address) : null,
            UrlHostKind.Domain when host.Serialized == "localhost" || host.Serialized.EndsWith(".localhost", StringComparison.Ordinal) => IPAddressSpace.Loopback,
            _ => null,
        };
    }

    /// <summary>
    /// Whether the current URL of a request is exempt from the mixed content checks (https://wicg.github.io/local-network-access/#mixed-content):
    /// its target is the local network, where the devices seldom have a certificate. The target is the <c>targetAddressSpace</c>
    /// of <c>fetch()</c>, or the host of the URL tells it: a local IP address, or a <c>.local</c> name. The response of the
    /// request must then come from the local network (see <see cref="IsAllowed"/>).
    /// </summary>
    public static bool IsExemptFromMixedContent(FetchRequest request)
    {
        if (!IsEnabled(request) || request.Client is not { AddressSpace: not null } || request.CurrentUrl is not { Scheme: "http" } url)
            return false;

        if (request.TargetAddressSpace is not null and not IPAddressSpace.Public)
            return request.TargetAddressSpace == IPAddressSpace.Local;

        return GetAddressSpace(url) == IPAddressSpace.Local || (url.Host is { Kind: UrlHostKind.Domain } host && host.Serialized.EndsWith(".local", StringComparison.Ordinal));
    }

    /// <summary>
    /// https://wicg.github.io/local-network-access/#local-network-access-check: whether a request can use a response that comes
    /// from <paramref name="addressSpace"/> (null when the loader does not tell it). The user may be asked for the permission.
    /// </summary>
    public static bool IsAllowed(FetchRequest request, IPAddressSpace? addressSpace)
    {
        if (request.Client is not { } client || !IsEnabled(request) || (request.Mode == RequestMode.Navigate && request.Destination == RequestDestination.Document))
            return true;

        // The mixed content checks did not block the request because its target is the local network
        var url = request.CurrentUrl;
        if (IsExemptFromMixedContent(request) && addressSpace != IPAddressSpace.Local && MixedContent.ShouldBlockFetch(client, url))
            return false;

        if (ReferrerPolicies.IsPotentiallyTrustworthy(url) && url.SerializeOrigin() == request.Origin)
            return true;

        if (addressSpace is null)
            return true;

        // The specification does not check the permission when the target address space is explicit, but its introduction
        // does (section 2.5), as Chromium does
        if (request.TargetAddressSpace is { } target and not IPAddressSpace.Public && target != addressSpace)
            return false;

        if (client.AddressSpace != IPAddressSpace.Public || addressSpace == IPAddressSpace.Public)
            return true;

        // The permission is the one of the document (which must be a secure context, and allowed to use the feature by its
        // permissions policy) or of the worker. As in Chromium, the service workers can have the permission.
        if ((client.WorkerGlobal ?? (GlobalScope?)client.RealmWindow) is not { } global)
            return false;

        var permission = addressSpace == IPAddressSpace.Local ? PolicyControlledFeature.LocalNetwork.Name : PolicyControlledFeature.LoopbackNetwork.Name;
        var state = request.IsSpeculative ? Permissions.GetPermissionState(global, permission) : Permissions.RequestPermissionToUse(global, permission);
        return state == PermissionState.Granted;
    }

    private static bool IsEnabled(FetchRequest request) => (request.Client?.EnvironmentOptions ?? request.Navigable?.Options)?.EffectiveFeatures.LocalNetworkAccessEnabled ?? true;
}
