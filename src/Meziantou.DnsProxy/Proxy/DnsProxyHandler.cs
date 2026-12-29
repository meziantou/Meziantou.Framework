using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Threading.RateLimiting;
using Meziantou.DnsProxy.Filtering;
using Meziantou.DnsProxy.Forwarding;
using Meziantou.DnsProxy.History;
using Meziantou.Framework.DnsFilter;
using Meziantou.Framework.DnsServer.Handler;
using Meziantou.Framework.DnsServer.Protocol;
using Meziantou.Framework.DnsServer.Protocol.Records;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using DnsResponseCode = Meziantou.Framework.DnsServer.Protocol.DnsResponseCode;

namespace Meziantou.DnsProxy.Proxy;

internal sealed class DnsProxyHandler
{
    /// <summary>The payload size the proxy advertises in its own OPT record. 1232 bytes avoids IP fragmentation on most paths.</summary>
    private const ushort ResponseUdpPayloadSize = 1232;

    /// <summary>Upper 8 bits of BADVERS (16), reported through the OPT record per RFC 6891.</summary>
    private const byte BadVersionExtendedRCode = 1;

    /// <summary>TTL of a record synthesized from a <c>$dnsrewrite</c> directive.</summary>
    private const uint RewriteTimeToLive = 60;

    /// <summary>
    /// The maximum number of different aliases of an answer. The filter evaluates each of them, and a rule with a wildcard or a
    /// regular expression is tried for each name. The resolvers follow far fewer aliases for a query.
    /// </summary>
    internal const int MaxAliasCount = 32;

    private const int MaxAliasCountInReceiveLoop = 4;

    private readonly FilterEngineProvider _filterEngineProvider;
    private readonly FilteringPauseState _filteringPauseState;
    private readonly CustomDnsRecordProvider _customDnsRecordProvider;
    private readonly IUpstreamDnsClientProvider _upstreamDnsClientProvider;
    private readonly DnsResponseCache _dnsResponseCache;
    private readonly ClientRateLimiter _clientRateLimiter;
    private readonly ClientAccessPolicy _clientAccessPolicy;
    private readonly RequestHistoryStore _requestHistoryStore;
    private readonly SharedOperations<DnsResponseCache.CacheKey, UpstreamAnswer> _upstreamQueries = new();
    private readonly bool _filterAliases;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DnsProxyHandler> _logger;

    public DnsProxyHandler(FilterEngineProvider filterEngineProvider, FilteringPauseState filteringPauseState, CustomDnsRecordProvider customDnsRecordProvider, IUpstreamDnsClientProvider upstreamDnsClientProvider, DnsResponseCache dnsResponseCache, ClientRateLimiter clientRateLimiter, ClientAccessPolicy clientAccessPolicy, RequestHistoryStore requestHistoryStore, IOptions<DnsProxyOptions> options, TimeProvider timeProvider, ILogger<DnsProxyHandler> logger)
    {
        _filterEngineProvider = filterEngineProvider;
        _filteringPauseState = filteringPauseState;
        _customDnsRecordProvider = customDnsRecordProvider;
        _upstreamDnsClientProvider = upstreamDnsClientProvider;
        _dnsResponseCache = dnsResponseCache;
        _clientRateLimiter = clientRateLimiter;
        _clientAccessPolicy = clientAccessPolicy;
        _requestHistoryStore = requestHistoryStore;
        _filterAliases = options.Value.FilterAliases;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async ValueTask<DnsMessage> HandleAsync(DnsRequestContext context, CancellationToken cancellationToken)
    {
        var response = context.CreateResponse();
        response.ResponseCode = DnsResponseCode.NoError;
        response.RecursionAvailable = true;

        // RFC 4035, 3.2.2: the setting of the CD bit of the query must be in the response
        response.CheckingDisabled = context.Query.CheckingDisabled;

        var queryEdnsOptions = context.Query.EdnsOptions;
        ApplyResponseEdnsOptions(queryEdnsOptions, response);

        if (context.Query.OpCode is not DnsOpCode.Query)
        {
            response.ResponseCode = DnsResponseCode.NotImplemented;
            return response;
        }

        // An unsupported EDNS version must be answered with BADVERS and the highest version supported (RFC 6891, 6.1.3).
        if (queryEdnsOptions is { Version: > 0 } && response.EdnsOptions is { } responseEdns)
        {
            responseEdns.ExtendedRCode = BadVersionExtendedRCode;
            return response;
        }

        // A query carrying anything other than a single question has no defined merge semantics for the response code,
        // so it is rejected rather than answered ambiguously.
        if (context.Query.Questions.Count is not 1)
        {
            response.ResponseCode = DnsResponseCode.FormError;
            return response;
        }

        var question = context.Query.Questions[0];
        var clientAddress = context.RemoteEndPoint is IPEndPoint ipEndPoint ? ipEndPoint.Address : null;
        var historyEntryBuilder = new RequestHistoryEntryBuilder
        {
            TimestampUtc = _timeProvider.GetUtcNow(),
            Client = clientAddress?.ToString() ?? context.RemoteEndPoint.ToString() ?? "unknown",
            Protocol = context.Protocol.ToString(),
            QuestionName = question.Name,
            QuestionType = question.Type.ToString(),
            Result = "Forwarded",
            Upstream = "-",
        };

        if (!_clientAccessPolicy.IsAllowed(clientAddress))
        {
            return Complete(response, historyEntryBuilder, DnsResponseCode.Refused, "NotAllowed");
        }

        if (!_clientRateLimiter.TryAcquire(clientAddress))
        {
            return Complete(response, historyEntryBuilder, DnsResponseCode.Refused, "RateLimited");
        }

        if (_customDnsRecordProvider.TryApply(question, response))
        {
            return Complete(response, historyEntryBuilder, response.ResponseCode, "CustomRecord");
        }

        var clientInfo = new DnsClientInfo { Address = clientAddress };
        DnsFilterEngine? aliasFilterEngine = null;
        if (!_filteringPauseState.IsDisabled)
        {
            var engine = _filterEngineProvider.Engine;
            var filterResult = Evaluate(engine, question.Name, question.Type, clientInfo);
            historyEntryBuilder.Reason = filterResult.Action is DnsFilterAction.Block or DnsFilterAction.Rewrite ? filterResult.MatchingRule?.OriginalText : null;

            // An exception for the name of the question also allows its aliases
            if (_filterAliases && filterResult.Action is not DnsFilterAction.Allow)
            {
                aliasFilterEngine = engine;
            }

            if (filterResult.Action is DnsFilterAction.Rewrite && TryApplyRewrite(filterResult.Rewrite!, question, response))
            {
                return Complete(response, historyEntryBuilder, response.ResponseCode, "Rewritten");
            }

            if (filterResult.Action is DnsFilterAction.Block or DnsFilterAction.Rewrite)
            {
                return Complete(response, historyEntryBuilder, DnsResponseCode.NameError, "Blocked");
            }
        }

        string result;
        var cacheKey = DnsResponseCache.CacheKey.Create(question, queryEdnsOptions, context.Query.CheckingDisabled);
        var isCached = _dnsResponseCache.TryGet(cacheKey, response, out var answers);

        // A client whose queries get no answer must not use all the connections to the upstreams, which the other clients need.
        // A query that waits for the one of another client does not send anything.
        RateLimitLease? upstreamQueryLease = null;
        if (!isCached && !_upstreamQueries.IsRunning(cacheKey))
        {
            var leaseTask = _clientRateLimiter.AcquireUpstreamQueryAsync(clientAddress, cancellationToken);
            var hasWaited = !leaseTask.IsCompleted;
            upstreamQueryLease = await leaseTask.ConfigureAwait(false);
            if (!upstreamQueryLease.IsAcquired)
            {
                return Complete(response, historyEntryBuilder, DnsResponseCode.Refused, "TooManyUpstreamQueries");
            }

            // The query that this one waited for can be the same one
            isCached = hasWaited && _dnsResponseCache.TryGet(cacheKey, response, out answers);
        }

        using var lease = upstreamQueryLease;
        if (isCached)
        {
            historyEntryBuilder.Upstream = "Cache";
            result = "CacheHit";
        }
        else
        {
            // The clients that ask the same question while the upstream answers get the same answer: it saves the queries, and
            // several identical queries in progress would make a forged UDP answer easier to match (RFC 5452, 5)
            var upstreamAnswer = await _upstreamQueries.RunAsync(cacheKey, operationCancellationToken => QueryUpstreamsAsync(cacheKey, question, queryEdnsOptions, operationCancellationToken), cancellationToken).ConfigureAwait(false);
            historyEntryBuilder.Upstream = upstreamAnswer.UpstreamEndpoint;
            historyEntryBuilder.LatencyMs = upstreamAnswer.LatencyMs;
            if (upstreamAnswer.Message is not { } message)
            {
                return Complete(response, historyEntryBuilder, DnsResponseCode.ServerFailure, "UpstreamFailure");
            }

            CopyAnswer(message, response);
            answers = upstreamAnswer.HistoryAnswers;
            result = response.ResponseCode is DnsResponseCode.ServerFailure or DnsResponseCode.Refused ? "UpstreamFailure" : "Forwarded";
        }

        // The cache holds the answer of the upstream, because the rules can depend on the client and change with the lists
        if (aliasFilterEngine is not null && GetAliases(response) is { } aliases)
        {
            if (aliases.Count > MaxAliasCount)
            {
                ClearSections(response);
                return Complete(response, historyEntryBuilder, DnsResponseCode.ServerFailure, "TooManyAliases");
            }

            // The listener calls the handler from its receive loop, which an answer of the cache does not leave: the next
            // queries must not wait for the evaluation of many names
            if (aliases.Count > MaxAliasCountInReceiveLoop)
            {
                await Task.Yield();
            }

            if (TryGetBlockedAlias(aliasFilterEngine, aliases, question.Type, clientInfo, out var blockedAlias, out var rule))
            {
                ClearSections(response);
                historyEntryBuilder.Reason = $"{blockedAlias}: {rule.OriginalText}";
                return Complete(response, historyEntryBuilder, DnsResponseCode.NameError, "Blocked");
            }
        }

        return Complete(response, historyEntryBuilder, response.ResponseCode, result, answers);
    }

    /// <summary>Queries the upstreams, and caches the answer. The result is shared by several clients, so it must not be modified.</summary>
    private async Task<UpstreamAnswer> QueryUpstreamsAsync(DnsResponseCache.CacheKey cacheKey, DnsQuestion question, DnsEdnsOptions? queryEdnsOptions, CancellationToken cancellationToken)
    {
        var forwardResult = await ForwardToUpstreamAsync(question, queryEdnsOptions, cacheKey.CheckingDisabled, cancellationToken).ConfigureAwait(false);
        if (!forwardResult.IsSuccess)
        {
            return new UpstreamAnswer(forwardResult.UpstreamEndpoint, LatencyMs: null, Message: null, HistoryAnswers: []);
        }

        var message = new DnsMessage();
        if (!TryApplyUpstreamResponse(forwardResult.Response!, message))
        {
            // Answering without the records that hold such a name would change the meaning of the answer. The name is logged
            // in presentation format, where the control characters a label can hold are escaped.
            _logger.LogWarning("The answer of {Upstream} for {QuestionName} contains a domain name with a label that holds a dot or a non-ASCII byte, which the proxy cannot forward", forwardResult.UpstreamEndpoint, DnsNameConverter.ConvertToClientName(question.Name));
            return new UpstreamAnswer(forwardResult.UpstreamEndpoint, forwardResult.LatencyMs, Message: null, HistoryAnswers: []);
        }

        var historyAnswers = RequestHistoryEntryBuilder.FormatAnswers(message.Answers);
        _dnsResponseCache.Store(cacheKey, message, historyAnswers);
        return new UpstreamAnswer(forwardResult.UpstreamEndpoint, forwardResult.LatencyMs, message, historyAnswers);
    }

    /// <summary>Copies the answer of an upstream to the response of a client. The records are shared: nothing modifies them.</summary>
    private static void CopyAnswer(DnsMessage answer, DnsMessage response)
    {
        AddRange(response.Answers, answer.Answers);
        AddRange(response.Authorities, answer.Authorities);
        AddRange(response.AdditionalRecords, answer.AdditionalRecords);
        response.ResponseCode = answer.ResponseCode;
        response.RecursionAvailable = answer.RecursionAvailable;

        static void AddRange(IList<DnsResourceRecord> target, IList<DnsResourceRecord> records)
        {
            foreach (var record in records)
            {
                target.Add(record);
            }
        }
    }

    private static void ClearSections(DnsMessage response)
    {
        response.Answers.Clear();
        response.Authorities.Clear();
        response.AdditionalRecords.Clear();
    }

    /// <summary>
    /// Gets the different targets of the CNAME, HTTPS and SVCB records of the answer. A site can hide a blocked domain behind
    /// an alias in its own domain. The set stops at <see cref="MaxAliasCount"/> + 1 names, and is <see langword="null"/> when
    /// the answer has no alias.
    /// </summary>
    private static HashSet<string>? GetAliases(DnsMessage response)
    {
        HashSet<string>? aliases = null;
        foreach (var record in response.Answers)
        {
            var alias = record.Data switch
            {
                DnsCnameRecordData cname => cname.CanonicalName,
                DnsSvcbRecordData svcb => svcb.TargetName,
                _ => null,
            };

            // The root is not an alias: in the HTTPS and SVCB records, it stands for the name of the record
            if (alias is null or "" or ".")
                continue;

            aliases ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (aliases.Add(alias) && aliases.Count > MaxAliasCount)
                break;
        }

        return aliases;
    }

    private static bool TryGetBlockedAlias(DnsFilterEngine engine, HashSet<string> aliases, DnsQueryType questionType, DnsClientInfo clientInfo, [NotNullWhen(true)] out string? alias, [NotNullWhen(true)] out DnsFilterRule? rule)
    {
        foreach (var name in aliases)
        {
            var filterResult = Evaluate(engine, name, questionType, clientInfo);
            if (filterResult is { Action: DnsFilterAction.Block, MatchingRule: { } matchingRule })
            {
                alias = name;
                rule = matchingRule;
                return true;
            }
        }

        alias = null;
        rule = null;
        return false;
    }

    /// <summary>Evaluates a name of a DNS message. The filter reads the names in presentation format, where a backslash starts an escape sequence.</summary>
    private static DnsFilterResult Evaluate(DnsFilterEngine engine, string name, DnsQueryType queryType, DnsClientInfo clientInfo)
    {
        // The types without a name in DnsFilterQueryType are matched by number
        return engine.Evaluate(DnsNameConverter.ConvertToClientName(name), (DnsFilterQueryType)queryType, clientInfo);
    }

    private DnsMessage Complete(DnsMessage response, RequestHistoryEntryBuilder historyEntryBuilder, DnsResponseCode responseCode, string result, IReadOnlyList<string>? historyAnswers = null)
    {
        response.ResponseCode = responseCode;
        historyEntryBuilder.Result = result;
        historyEntryBuilder.ResponseCode = responseCode.ToString();
        _requestHistoryStore.Add(historyEntryBuilder.Build(historyAnswers ?? RequestHistoryEntryBuilder.FormatAnswers(response.Answers)));

        return response;
    }

    /// <summary>
    /// Copies the upstream answer to the response. Returns <see langword="false"/>, and leaves the sections of the response
    /// empty, when a record has a domain name that DnsServer cannot represent (see <see cref="DnsNameConverter"/>).
    /// </summary>
    private static bool TryApplyUpstreamResponse(Meziantou.Framework.DnsClient.Response.DnsResponseMessage upstreamResponse, DnsMessage response)
    {
        if (!TryAppendRecords(response.Answers, upstreamResponse.Answers)
            || !TryAppendRecords(response.Authorities, upstreamResponse.Authorities)
            || !TryAppendRecords(response.AdditionalRecords, upstreamResponse.AdditionalRecords))
        {
            ClearSections(response);
            return false;
        }

        response.ResponseCode = (DnsResponseCode)upstreamResponse.Header.ResponseCode;
        response.RecursionAvailable = upstreamResponse.Header.RecursionAvailable;

        // The AD bit is deliberately not forwarded: the proxy does not validate signatures itself, so it must not
        // claim the answer is authenticated. DNSSEC records are forwarded, so a client can validate for itself.
        return true;
    }

    private static bool TryAppendRecords(ICollection<DnsResourceRecord> target, IEnumerable<Meziantou.Framework.DnsClient.Response.DnsRecord> records)
    {
        foreach (var record in records)
        {
            // The proxy emits its own OPT record from DnsMessage.EdnsOptions; copying the upstream's would
            // produce a second OPT record, which RFC 6891 forbids. A TSIG record signs the message of the upstream for the
            // proxy, not the one the proxy sends.
            if (record is Meziantou.Framework.DnsClient.Response.Records.DnsOptRecord or Meziantou.Framework.DnsClient.Response.Records.DnsTsigRecord)
            {
                continue;
            }

            if (!DnsRecordConverter.TryConvertToServerRecord(record, out var converted))
                return false;

            target.Add(converted);
        }

        return true;
    }

    /// <summary>
    /// Builds the OPT record the proxy sends back. The payload size and version describe the proxy, not the client,
    /// so they are not echoed from the query.
    /// </summary>
    private static void ApplyResponseEdnsOptions(DnsEdnsOptions? queryEdnsOptions, DnsMessage response)
    {
        if (queryEdnsOptions is null)
        {
            response.EdnsOptions = null;
            return;
        }

        response.EdnsOptions = new DnsEdnsOptions
        {
            UdpPayloadSize = ResponseUdpPayloadSize,
            Version = 0,
            DnssecOk = queryEdnsOptions.DnssecOk,
            ExtendedRCode = 0,
        };
    }

    /// <summary>
    /// Applies a <c>$dnsrewrite</c> directive to the response. Returns <see langword="false"/> when
    /// the directive cannot be represented, in which case the caller falls back to blocking.
    /// </summary>
    private static bool TryApplyRewrite(DnsFilterRewriteRule rewrite, DnsQuestion question, DnsMessage response)
    {
        response.ResponseCode = rewrite.ResponseCode switch
        {
            DnsFilterRewriteResponseCode.NoError => DnsResponseCode.NoError,
            DnsFilterRewriteResponseCode.NameError => DnsResponseCode.NameError,
            DnsFilterRewriteResponseCode.Refused => DnsResponseCode.Refused,
            DnsFilterRewriteResponseCode.ServerFailure => DnsResponseCode.ServerFailure,
            _ => DnsResponseCode.NameError,
        };

        if (rewrite.RecordType is not { } recordType || rewrite.Value is not { } value)
            return true;

        var answerType = (DnsQueryType)recordType;
        if (question.Type is not DnsQueryType.ANY && question.Type != answerType)
        {
            // The rewrite targets a different record type than the one asked for; answer the
            // question with an empty NOERROR rather than a record the client did not request.
            return true;
        }

        if (!CustomDnsRecordProvider.TryCreateRecordData(answerType, value, out var data))
            return false;

        response.Answers.Add(new DnsResourceRecord
        {
            Name = question.Name,
            Type = answerType,
            Class = DnsQueryClass.IN,
            TimeToLive = RewriteTimeToLive,
            Data = data,
        });

        return true;
    }

    private async Task<ForwardResult> ForwardToUpstreamAsync(DnsQuestion question, DnsEdnsOptions? queryEdnsOptions, bool checkingDisabled, CancellationToken cancellationToken)
    {
        var upstreams = _upstreamDnsClientProvider.GetUpstreams();
        if (upstreams.Count == 0)
        {
            return ForwardResult.Failure();
        }

        // A SERVFAIL or REFUSED is an upstream problem rather than an answer, so the next upstream is tried. The last
        // such response is kept so the client sees the real response code when every upstream is unhealthy.
        var lastUnhealthyResult = ForwardResult.Failure();
        foreach (var upstream in upstreams)
        {
            try
            {
                var result = await QueryUpstreamAsync(upstream, question, queryEdnsOptions, checkingDisabled, cancellationToken).ConfigureAwait(false);
                if (!result.IsSuccess)
                {
                    continue;
                }

                // The client already asked again over TCP: the upstream cannot send the whole answer. RFC 2181 section 9: a
                // truncated answer must not be used, as it looks like a name without the missing records.
                if (result.Response!.Header.IsTruncated)
                {
                    continue;
                }

                if (IsUpstreamFailure(result.Response))
                {
                    lastUnhealthyResult = result;
                    continue;
                }

                return result;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "A query to the upstream {Upstream} failed unexpectedly", upstream.DisplayName);
                continue;
            }
        }

        return lastUnhealthyResult;
    }

    private static bool IsUpstreamFailure(Meziantou.Framework.DnsClient.Response.DnsResponseMessage response)
    {
        // NXDOMAIN and an empty NOERROR are real answers and must not trigger failover.
        return response.Header.ResponseCode is Meziantou.Framework.DnsClient.Response.DnsResponseCode.ServerFailure
            or Meziantou.Framework.DnsClient.Response.DnsResponseCode.Refused;
    }

    private async Task<ForwardResult> QueryUpstreamAsync(IUpstreamDnsClient upstream, DnsQuestion question, DnsEdnsOptions? queryEdnsOptions, bool checkingDisabled, CancellationToken cancellationToken)
    {
        var startTimestamp = Stopwatch.GetTimestamp();
        try
        {
            var query = new Meziantou.Framework.DnsClient.Query.DnsQueryMessage
            {
                RecursionDesired = true,

                // A client that validates the answers itself sets CD to get the records the upstream finds invalid
                CheckingDisabled = checkingDisabled,
            };
            query.Questions.Add(new Meziantou.Framework.DnsClient.DnsQuestion(
                DnsNameConverter.ConvertToClientName(question.Name),
                (Meziantou.Framework.DnsClient.Query.DnsQueryType)question.Type,
                (Meziantou.Framework.DnsClient.Query.DnsQueryClass)question.QueryClass));

            // The client's DNSSEC-OK bit must reach the upstream, otherwise the proxy would answer a DNSSEC-aware
            // client with unsigned data while still reporting DO in its own OPT record.
            if (queryEdnsOptions is not null)
            {
                query.EdnsOptions = new Meziantou.Framework.DnsClient.Query.DnsEdnsOptions
                {
                    UdpPayloadSize = ResponseUdpPayloadSize,
                    Version = 0,
                    DnssecOk = queryEdnsOptions.DnssecOk,
                };
            }

            var response = await upstream.SendAsync(query, cancellationToken).ConfigureAwait(false);
            return ForwardResult.Success(upstream.DisplayName, response, (long)Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ForwardResult.Failure();
        }
        catch (TimeoutException)
        {
            // The clients choose the names, and each name can have its own silent servers: a timeout must not fill the logs
            _logger.LogDebug("The upstream {Upstream} did not answer in time", upstream.DisplayName);
            return ForwardResult.Failure();
        }
        catch (Meziantou.Framework.DnsClient.DnsProtocolException)
        {
            return ForwardResult.Failure();
        }
        catch (HttpRequestException)
        {
            return ForwardResult.Failure();
        }
    }
}
