using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace Meziantou.Framework.DependencyScanning.Tool;

/// <summary>Keeps the downloaded values for the time of a command, as many dependencies reference the same package.</summary>
internal sealed class DownloadCache<TKey, TValue>
    where TKey : notnull
{
    private readonly ConcurrentDictionary<TKey, Result> _results = new();

    /// <summary>Gets a value, and downloads it the first time. A failure is kept too, so that every dependency reports it without a new request.</summary>
    public async Task<TValue> GetOrAddAsync(TKey key, Func<CancellationToken, Task<TValue>> download, CancellationToken cancellationToken)
    {
        if (!_results.TryGetValue(key, out var result))
        {
            try
            {
                result = new Result(await download(cancellationToken).ConfigureAwait(false), Error: null);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                result = new Result(Value: default, ExceptionDispatchInfo.Capture(ex));
            }

            _results[key] = result;
        }

        result.Error?.Throw();
        return result.Value!;
    }

    private sealed record Result(TValue? Value, ExceptionDispatchInfo? Error);
}
