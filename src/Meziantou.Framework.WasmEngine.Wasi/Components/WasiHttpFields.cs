using System.Net.Http.Headers;
using System.Text;

namespace Meziantou.Framework.WasmEngine.Wasi.Components;

/// <summary>
/// The fields of a request or a response: the names are in lower case (as HTTP/2 sends them), the values are bytes. The
/// resources of the component share their entries when they designate the same fields, such as the headers of a request.
/// </summary>
internal sealed class WasiHttpFields
{
    private Storage _storage;
    private bool _released;

    private WasiHttpFields(Storage storage, bool isImmutable)
    {
        _storage = storage;
        IsImmutable = isImmutable;
    }

    /// <summary>Creates empty fields of the component, whose size is limited.</summary>
    public WasiHttpFields(WasiSizeLimit limit)
        : this(new Storage(limit), isImmutable: false)
    {
    }

    public bool IsImmutable { get; }

    public IReadOnlyList<(string Name, byte[] Value)> Entries => _storage.Entries;

    /// <summary>The size of a field in the limit of the fields (see <see cref="WasiOptions.MaxHttpFieldsSize"/>).</summary>
    public static long GetSize(string name, byte[] value) => name.Length + (long)value.Length + 64;

    /// <summary>
    /// Creates fields from the headers of .NET: the values are their bytes (ISO-8859-1, as HTTP/1.1 sends them), as they
    /// were received. The size of the fields of the host is not limited here.
    /// </summary>
    public static WasiHttpFields FromHeaders(params ReadOnlySpan<HttpHeaders?> headers)
    {
        var storage = new Storage(limit: null);
        foreach (var header in headers)
        {
            if (header is null)
                continue;

            foreach (var (name, values) in header.NonValidated)
            {
                // The products and the comments of these fields are one value, whose parts are separated with spaces: .NET
                // keeps the parts when the host added them with the typed properties
                var fieldName = name.ToLowerInvariant();
                if (fieldName is "user-agent" or "server")
                {
                    storage.Entries.Add((fieldName, Encoding.Latin1.GetBytes(values.ToString())));
                    continue;
                }

                foreach (var value in values)
                {
                    storage.Entries.Add((fieldName, Encoding.Latin1.GetBytes(value)));
                }
            }
        }

        return new WasiHttpFields(storage, isImmutable: true);
    }

    /// <summary>Returns the same fields, for another resource.</summary>
    public WasiHttpFields Share()
    {
        _storage.AddReference();
        return new WasiHttpFields(_storage, isImmutable: true);
    }

    /// <summary>Returns the same fields for a message that takes them: the resource of the component does not have them anymore.</summary>
    public WasiHttpFields Take()
    {
        var result = Share();
        Release();
        return result;
    }

    /// <summary>Returns a copy that can be modified, or null when the component would have too many fields.</summary>
    public WasiHttpFields? TryClone(WasiSizeLimit limit)
    {
        var storage = new Storage(limit);
        if (!storage.TryGrow(_storage.Entries.Sum(entry => GetSize(entry.Name, entry.Value))))
            return null;

        storage.Entries.AddRange(_storage.Entries);
        return new WasiHttpFields(storage, isImmutable: false);
    }

    /// <summary>Adds the values of a field: returns false when the component would have too many fields.</summary>
    public bool TryAdd(string name, params ReadOnlySpan<byte[]> values)
    {
        var size = 0L;
        foreach (var value in values)
        {
            size += GetSize(name, value);
        }

        if (!_storage.TryGrow(size))
            return false;

        var fieldName = name.ToLowerInvariant();
        foreach (var value in values)
        {
            _storage.Entries.Add((fieldName, value));
        }

        return true;
    }

    /// <summary>Replaces the values of a field: returns false, without a change, when the component would have too many fields.</summary>
    public bool TrySet(string name, params ReadOnlySpan<byte[]> values)
    {
        var count = _storage.Entries.Count;
        if (!TryAdd(name, values))
            return false;

        RemoveRange(name, count);
        return true;
    }

    public void Remove(string name) => RemoveRange(name, _storage.Entries.Count);

    /// <summary>Removes the values of a field among the first <paramref name="count"/> fields.</summary>
    private void RemoveRange(string name, int count)
    {
        var size = 0L;
        var index = 0;
        _storage.Entries.RemoveAll(entry =>
        {
            if (index++ >= count || !string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase))
                return false;

            size += GetSize(entry.Name, entry.Value);
            return true;
        });

        _storage.Shrink(size);
    }

    /// <summary>Releases the fields: the component dropped the resource, or the message that has them.</summary>
    public void Release()
    {
        if (_released)
            return;

        _released = true;
        _storage.Release();
        _storage = new Storage(limit: null);
    }

    /// <summary>The entries, and their size in the limit of the component.</summary>
    private sealed class Storage(WasiSizeLimit? limit)
    {
        private long _size;
        private int _references = 1;

        // The component can lose the fields without a drop, such as when a trap ends it: the size is then released with the
        // memory of the entries
#pragma warning disable MA0055 // Do not use finalizer
        ~Storage() => limit?.Remove(_size);
#pragma warning restore MA0055

        public List<(string Name, byte[] Value)> Entries { get; } = [];

        public void AddReference() => _references++;

        public bool TryGrow(long size)
        {
            if (limit is null)
                return true;

            if (!limit.TryAdd(size))
                return false;

            _size += size;
            return true;
        }

        public void Shrink(long size)
        {
            if (limit is not null)
            {
                limit.Remove(size);
                _size -= size;
            }
        }

        public void Release()
        {
            if (--_references == 0)
            {
                GC.SuppressFinalize(this);
                limit?.Remove(_size);
                _size = 0;
            }
        }
    }
}
