using Meziantou.Framework.DnsServer.Protocol;

namespace Meziantou.DnsProxy.Proxy;

/// <summary>The answer of the upstreams to a question. <see cref="Message"/> is <see langword="null"/> when none of them gave one that can be forwarded.</summary>
internal sealed record UpstreamAnswer(string UpstreamEndpoint, long? LatencyMs, DnsMessage? Message, IReadOnlyList<string> HistoryAnswers);
