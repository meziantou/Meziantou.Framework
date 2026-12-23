using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using Meziantou.Framework.DnsFilter;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Meziantou.DnsProxy.Filtering;

internal sealed class FilterEngineProvider
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IOptions<DnsProxyOptions> _options;
    private readonly ILogger<FilterEngineProvider> _logger;

    /// <summary>
    /// The last good version of each list of the options, or <see langword="null"/> for a list that was never loaded. Only
    /// <see cref="RefreshAsync"/> uses it, which does not run concurrently.
    /// </summary>
    private readonly LoadedFilterList?[] _lists;
    private FilterSnapshot _snapshot;

    /// <summary>The disabled rules of the current engine that are already logged. Only used by <see cref="RefreshAsync"/>.</summary>
    private readonly HashSet<DnsFilterRule> _loggedDisabledRules = [];

    public FilterEngineProvider(IHttpClientFactory httpClientFactory, IOptions<DnsProxyOptions> options, ILogger<FilterEngineProvider> logger)
    {
        _httpClientFactory = httpClientFactory;
        _options = options;
        _logger = logger;

        _lists = [.. options.Value.Filters.Select(filter => string.IsNullOrWhiteSpace(filter.Url) ? null : LoadCachedFilterList(options.Value, filter))];
        _snapshot = CreateSnapshot();
    }

    public DnsFilterEngine Engine => Volatile.Read(ref _snapshot).Engine;

    public int RuleCount => Volatile.Read(ref _snapshot).RuleCount;

    /// <summary>
    /// Downloads the lists that changed, and builds a new engine when there is one. A list that cannot be downloaded, or whose
    /// download does not look like a list, keeps its last good version.
    /// </summary>
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        // Before the engine is replaced: the new one tries the rules again
        LogDisabledRules();

        var options = _options.Value;
        using var httpClient = _httpClientFactory.CreateClient();
        using var activity = DnsProxyTelemetry.ActivitySource.StartActivity("dns_proxy.filters.refresh");
        var filterCount = 0;
        var loadedFilterCount = 0;
        var unchangedFilterCount = 0;
        var failedFilterCount = 0;

        for (var i = 0; i < _lists.Length; i++)
        {
            var filter = options.Filters[i];
            if (string.IsNullOrWhiteSpace(filter.Url))
            {
                continue;
            }

            filterCount++;
            switch (await RefreshFilterAsync(httpClient, i, options, filter, cancellationToken).ConfigureAwait(false))
            {
                case RefreshResult.Changed:
                    loadedFilterCount++;
                    break;

                case RefreshResult.Unchanged:
                    loadedFilterCount++;
                    unchangedFilterCount++;
                    break;

                default:
                    failedFilterCount++;
                    break;
            }
        }

        // The rules of the lists that did not change are reused, but building the engine indexes all of them again
        if (loadedFilterCount > unchangedFilterCount)
        {
            Volatile.Write(ref _snapshot, CreateSnapshot());
            _loggedDisabledRules.Clear();
        }

        activity?.SetTag("dns_proxy.filter.count", filterCount);
        activity?.SetTag("dns_proxy.filter.loaded_count", loadedFilterCount);
        activity?.SetTag("dns_proxy.filter.unchanged_count", unchangedFilterCount);
        activity?.SetTag("dns_proxy.filter.failed_count", failedFilterCount);
        activity?.SetTag("dns_proxy.rule.count", RuleCount);

        if (failedFilterCount == 0)
        {
            activity?.SetStatus(ActivityStatusCode.Ok);
        }
        else
        {
            activity?.SetStatus(ActivityStatusCode.Error, $"{failedFilterCount} filter lists failed to load");
        }
    }

    /// <summary>Logs the rules that no longer block anything, because their regular expression takes too long.</summary>
    private void LogDisabledRules()
    {
        foreach (var rule in Engine.DisabledRules)
        {
            if (_loggedDisabledRules.Add(rule))
            {
                _logger.LogWarning("The filter rule {Rule} is disabled until a filter list changes: its regular expression takes too long to evaluate a name", rule.OriginalText);
            }
        }
    }

    private FilterSnapshot CreateSnapshot()
    {
        var ruleSet = new DnsFilterRuleSet();
        foreach (var list in _lists)
        {
            if (list is not null)
            {
                ruleSet.AddRange(list.Rules);
            }
        }

        return FilterSnapshot.Create(ruleSet);
    }

    private async Task<RefreshResult> RefreshFilterAsync(HttpClient httpClient, int index, DnsProxyOptions options, FilterListOption filter, CancellationToken cancellationToken)
    {
        using var activity = DnsProxyTelemetry.ActivitySource.StartActivity("dns_proxy.filters.load");
        activity?.SetTag("dns_proxy.filter.url", filter.Url);
        activity?.SetTag("dns_proxy.filter.format", GetFormat(filter).ToString());

        try
        {
            var previous = _lists[index];
            var download = await DownloadFilterListAsync(httpClient, options, filter, previous?.Validators, cancellationToken).ConfigureAwait(false);
            var result = RefreshResult.Unchanged;
            if (download is not null)
            {
                // The hash also covers the servers that ignore the conditional headers
                var contentHash = ComputeContentHash(download.Text);
                if (previous is not null && previous.ContentHash == contentHash)
                {
                    _lists[index] = previous with { Validators = download.Validators };
                    if (previous.Validators != download.Validators)
                    {
                        await WriteFilterListToCacheAsync(options, filter, listText: null, contentHash, download.Validators, cancellationToken).ConfigureAwait(false);
                    }
                }
                else
                {
                    var list = ParseFilterList(filter, download, contentHash, previous);
                    await WriteFilterListToCacheAsync(options, filter, download.Text, contentHash, download.Validators, cancellationToken).ConfigureAwait(false);
                    _lists[index] = list;
                    result = RefreshResult.Changed;
                }
            }

            activity?.SetTag("dns_proxy.filter.unchanged", result is RefreshResult.Unchanged);
            activity?.SetTag("dns_proxy.filter.rule_count", _lists[index]?.Rules.Count ?? 0);
            activity?.SetTag("dns_proxy.filter.skipped_line_count", _lists[index]?.SkippedLineCount ?? 0);
            activity?.SetStatus(ActivityStatusCode.Ok);

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (InvalidFilterListException ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            _logger.LogWarning("Rejected the download of the filter list {FilterUrl}, and kept its previous version: {Reason}", filter.Url, ex.Message);

            return RefreshResult.Failed;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            _logger.LogWarning(ex, "Cannot load filter list {FilterUrl}", filter.Url);

            return RefreshResult.Failed;
        }
    }

    /// <summary>
    /// Downloads a filter list with an explicit size limit and timeout. The lists are third-party URLs, so an
    /// oversized or slow response must not be buffered into memory unbounded.
    /// </summary>
    /// <returns>The list, or <see langword="null"/> when the server answers that it did not change since <paramref name="validators"/>.</returns>
    private static async Task<FilterListDownload?> DownloadFilterListAsync(HttpClient httpClient, DnsProxyOptions options, FilterListOption filter, CacheValidators? validators, CancellationToken cancellationToken)
    {
        var maxSize = options.MaxFilterListSizeInBytes > 0 ? options.MaxFilterListSizeInBytes : long.MaxValue;

        using var timeout = options.FilterDownloadTimeout > TimeSpan.Zero ? new CancellationTokenSource(options.FilterDownloadTimeout) : null;
        using var linked = timeout is null
            ? null
            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        var downloadCancellationToken = linked?.Token ?? cancellationToken;

        using var request = new HttpRequestMessage(HttpMethod.Get, filter.Url);
        if (validators?.EntityTag is { } entityTag && EntityTagHeaderValue.TryParse(entityTag, out var parsedEntityTag))
        {
            request.Headers.IfNoneMatch.Add(parsedEntityTag);
        }

        if (validators?.LastModified is { } lastModified)
        {
            request.Headers.IfModifiedSince = lastModified;
        }

        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, downloadCancellationToken).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.NotModified && validators is not null)
            return null;

        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is { } contentLength && contentLength > maxSize)
            throw new InvalidOperationException($"The filter list '{filter.Url}' is {contentLength} bytes, which exceeds the {maxSize} bytes limit.");

        using var stream = await response.Content.ReadAsStreamAsync(downloadCancellationToken).ConfigureAwait(false);
        using var limitedStream = new LimitedStream(stream, maxSize, filter.Url);
        using var reader = new StreamReader(limitedStream);

        var text = await reader.ReadToEndAsync(downloadCancellationToken).ConfigureAwait(false);
        return new FilterListDownload(text, CacheValidators.Create(response.Headers.ETag?.ToString(), response.Content.Headers.LastModified));
    }

    /// <summary>
    /// Parses a list, and rejects the text that is not one: a captive portal or an expired domain can answer with a web page
    /// and a success status, which must not turn the filtering off.
    /// </summary>
    /// <remarks>
    /// The content type is not checked: some servers send their lists as <c>text/html</c>, the default type of their platform.
    /// </remarks>
    private LoadedFilterList ParseFilterList(FilterListOption filter, FilterListDownload download, string contentHash, LoadedFilterList? previous)
    {
        // No line of a list starts with "<" in any of the formats, and every web page does
        if (download.Text.AsSpan().TrimStart("\uFEFF \t\r\n").StartsWith('<'))
            throw new InvalidFilterListException("it is a web page or an XML document, not a list");

        var parsed = DnsFilterListReader.ParseWithDiagnostics(download.Text, GetFormat(filter));
        var invalidLineCount = parsed.Diagnostics.Count(diagnostic => diagnostic.Error is not (DnsFilterParseError.UnsupportedRule or DnsFilterParseError.UnsupportedModifier));
        var list = new LoadedFilterList(parsed.Rules, parsed.Diagnostics.Count, invalidLineCount, contentHash, download.Validators);
        if (list.Rules.Count is 0)
        {
            if (list.SkippedLineCount > 0)
                throw new InvalidFilterListException($"none of its {list.SkippedLineCount.ToString(CultureInfo.InvariantCulture)} lines is a valid rule");

            if (previous is { Rules.Count: > 0 })
                throw new InvalidFilterListException($"it has no rule, and the previous version has {previous.Rules.Count.ToString(CultureInfo.InvariantCulture)}");
        }

        // Some lists have many invalid lines, so only a list that becomes invalid is rejected
        if (previous is not null && list.IsMostlyInvalid && !previous.IsMostlyInvalid)
            throw new InvalidFilterListException($"{list.InvalidLineCount.ToString(CultureInfo.InvariantCulture)} of its lines are not valid rules, for {list.Rules.Count.ToString(CultureInfo.InvariantCulture)} rules");

        LogSkippedLines(filter, parsed.Diagnostics);
        return list;
    }

    private LoadedFilterList? LoadCachedFilterList(DnsProxyOptions options, FilterListOption filter)
    {
        try
        {
            var cacheFilePath = GetCacheFilePath(options, filter);
            if (!File.Exists(cacheFilePath))
            {
                return null;
            }

            var listText = File.ReadAllText(cacheFilePath);
            var contentHash = ComputeContentHash(listText);
            var validators = ReadValidators(cacheFilePath, contentHash);
            return ParseFilterList(filter, new FilterListDownload(listText, validators), contentHash, previous: null);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Cannot load cached filter list {FilterUrl}", filter.Url);
            return null;
        }
    }

    /// <summary>Writes the list, unless <paramref name="listText"/> is <see langword="null"/>, then the validators of its next download.</summary>
    private async Task WriteFilterListToCacheAsync(DnsProxyOptions options, FilterListOption filter, string? listText, string contentHash, CacheValidators? validators, CancellationToken cancellationToken)
    {
        try
        {
            var cacheFilePath = GetCacheFilePath(options, filter);
            var cacheDirectory = Path.GetDirectoryName(cacheFilePath);
            if (string.IsNullOrWhiteSpace(cacheDirectory))
            {
                return;
            }

            Directory.CreateDirectory(cacheDirectory);
            if (listText is not null)
            {
                await WriteFileAsync(cacheFilePath, listText, cancellationToken).ConfigureAwait(false);
            }

            // The hash ties the validators to the list: they are ignored when only one of the two files was written
            var lines = string.Join('\n', contentHash, validators?.EntityTag, validators?.LastModified?.ToString("O", CultureInfo.InvariantCulture));
            await WriteFileAsync(GetValidatorsFilePath(cacheFilePath), lines, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Cannot cache filter list {FilterUrl}", filter.Url);
        }
    }

    private async Task WriteFileAsync(string path, string content, CancellationToken cancellationToken)
    {
        string? temporaryFilePath = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
        try
        {
            await File.WriteAllTextAsync(temporaryFilePath, content, cancellationToken).ConfigureAwait(false);
            File.Move(temporaryFilePath, path, overwrite: true);
            temporaryFilePath = null;
        }
        finally
        {
            if (temporaryFilePath is not null)
            {
                try
                {
                    File.Delete(temporaryFilePath);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Cannot delete temporary cached filter list {TemporaryFilePath}", temporaryFilePath);
                }
            }
        }
    }

    private static CacheValidators? ReadValidators(string cacheFilePath, string contentHash)
    {
        var path = GetValidatorsFilePath(cacheFilePath);
        if (!File.Exists(path))
            return null;

        var lines = File.ReadAllText(path).Split('\n');
        if (lines.Length is not 3 || lines[0] != contentHash)
            return null;

        DateTimeOffset? lastModified = DateTimeOffset.TryParseExact(lines[2], "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value) ? value : null;
        return CacheValidators.Create(lines[1].Length > 0 ? lines[1] : null, lastModified);
    }

    private static string ComputeContentHash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static DnsFilterListFormat GetFormat(FilterListOption filter)
    {
        return Enum.TryParse<DnsFilterListFormat>(filter.Format, ignoreCase: true, out var parsedFormat)
            ? parsedFormat
            : DnsFilterListFormat.AutoDetect;
    }

    /// <summary>
    /// A list whose lines were mostly discarded is indistinguishable from a healthy one if only the
    /// rule count is reported, so say how many lines were skipped and give a few examples.
    /// </summary>
    private void LogSkippedLines(FilterListOption filter, IReadOnlyList<DnsFilterParseDiagnostic> diagnostics)
    {
        if (diagnostics.Count is 0)
            return;

        var examples = string.Join(" | ", diagnostics.Take(3).Select(d => d.ToString()));
        _logger.LogWarning(
            "Skipped {SkippedLineCount} invalid or unsupported line(s) in filter list {FilterUrl}. First: {Examples}",
            diagnostics.Count,
            filter.Url,
            examples);
    }

    private static string GetCacheFilePath(DnsProxyOptions options, FilterListOption filter)
    {
        var cacheFolderPath = string.IsNullOrWhiteSpace(options.BlockListCacheFolderPath)
            ? DnsProxyOptions.GetDefaultBlockListCacheFolderPath()
            : options.BlockListCacheFolderPath;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(filter.Url))).ToLowerInvariant();

        return Path.Combine(cacheFolderPath, hash + ".txt");
    }

    private static string GetValidatorsFilePath(string cacheFilePath) => Path.ChangeExtension(cacheFilePath, ".validators");

    private enum RefreshResult
    {
        Failed,
        Unchanged,
        Changed,
    }

    private sealed record FilterListDownload(string Text, CacheValidators? Validators);

    /// <summary>The values of a response that make the next request conditional.</summary>
    private sealed record CacheValidators(string? EntityTag, DateTimeOffset? LastModified)
    {
        public static CacheValidators? Create(string? entityTag, DateTimeOffset? lastModified)
            => entityTag is null && lastModified is null ? null : new CacheValidators(entityTag, lastModified);
    }

    private sealed record LoadedFilterList(IReadOnlyList<DnsFilterRule> Rules, int SkippedLineCount, int InvalidLineCount, string ContentHash, CacheValidators? Validators)
    {
        /// <summary>
        /// Gets a value indicating whether less than one line in ten is a valid rule. The lines that do not apply to DNS, such
        /// as the cosmetic rules, are not invalid: the general ad blocking lists have many of them.
        /// </summary>
        public bool IsMostlyInvalid => InvalidLineCount / 9 > Rules.Count;
    }

    /// <summary>The downloaded text is not a filter list.</summary>
#pragma warning disable CA1032 // The exception is created by this class only
    private sealed class InvalidFilterListException(string message) : Exception(message);
#pragma warning restore CA1032

    /// <summary>
    /// The engine and the rule count are published together, so a caller that uses <see cref="RuleCount"/> as a
    /// readiness signal never gets an <see cref="Engine"/> still matching the previous rule set.
    /// </summary>
    private sealed record FilterSnapshot(DnsFilterEngine Engine, int RuleCount)
    {
        public static FilterSnapshot Create(DnsFilterRuleSet ruleSet) => new(new DnsFilterEngine(ruleSet), ruleSet.Count);
    }

    /// <summary>Fails the read as soon as more than <paramref name="maxSize"/> bytes have been consumed.</summary>
    private sealed class LimitedStream(Stream innerStream, long maxSize, string filterUrl) : Stream
    {
        private long _totalRead;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => _totalRead;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var read = innerStream.Read(buffer);
            Account(read);
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await innerStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            Account(read);
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush() => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private void Account(int read)
        {
            _totalRead += read;
            if (_totalRead > maxSize)
                throw new InvalidOperationException($"The filter list '{filterUrl}' exceeds the {maxSize} bytes limit.");
        }
    }
}
