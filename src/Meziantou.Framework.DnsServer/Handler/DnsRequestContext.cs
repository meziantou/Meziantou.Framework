using System.Net;
using Meziantou.Framework.DnsServer.Protocol;
using DnsResponseCode = Meziantou.Framework.DnsServer.Protocol.DnsResponseCode;

namespace Meziantou.Framework.DnsServer.Handler;

/// <summary>Provides context for a DNS request being handled.</summary>
public sealed class DnsRequestContext
{
    internal DnsRequestContext(DnsMessage query, DnsServerProtocol protocol, EndPoint remoteEndPoint)
    {
        Query = query;
        Protocol = protocol;
        RemoteEndPoint = remoteEndPoint;
    }

    /// <summary>Gets the incoming DNS query message.</summary>
    public DnsMessage Query { get; }

    /// <summary>Gets the transport protocol used for this request.</summary>
    public DnsServerProtocol Protocol { get; }

    /// <summary>Gets the remote endpoint of the client.</summary>
    public EndPoint RemoteEndPoint { get; }

    /// <summary>
    /// Creates a response message with the ID, the opcode, the questions and the RD and CD flags of the query, and with an OPT
    /// record that has the DO flag of the query when the query has one.
    /// </summary>
    /// <remarks>
    /// RFC 4035 3.2.2 requires a recursive server to copy the CD flag. An authoritative server should not
    /// (RFC 4035 3.1.6): set <see cref="DnsMessage.CheckingDisabled"/> to <see langword="false"/> in its responses.
    /// </remarks>
    public DnsMessage CreateResponse()
    {
        var response = new DnsMessage
        {
            Id = Query.Id,
            IsResponse = true,
            OpCode = Query.OpCode,
            RecursionDesired = Query.RecursionDesired,
            CheckingDisabled = Query.CheckingDisabled,
            ResponseCode = DnsResponseCode.NoError,
        };

        foreach (var question in Query.Questions)
        {
            response.Questions.Add(question);
        }

        if (Query.EdnsOptions is { } edns)
        {
            response.EdnsOptions = new DnsEdnsOptions
            {
                UdpPayloadSize = 4096,
                DnssecOk = edns.DnssecOk,
            };
        }

        return response;
    }
}
