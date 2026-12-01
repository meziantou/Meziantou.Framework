using System.Buffers;
using System.Buffers.Text;
using System.Numerics;

namespace Meziantou.Framework.Bencode;

public sealed class BencodeWriter
{
    private readonly IBufferWriter<byte> _writer;
    private readonly List<ContainerState> _containers = [];
    private bool _hasWrittenRootValue;
    private bool _isComplete;

    public BencodeWriter(IBufferWriter<byte> writer)
    {
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
    }

    public void WriteInteger(long value)
    {
        var rootValueWasCompleted = StartValue();

        WriteByte((byte)'i');
        WriteInt64(value);
        WriteByte((byte)'e');

        if (rootValueWasCompleted)
        {
            _isComplete = true;
        }
    }

    /// <summary>Writes an integer of any size.</summary>
    public void WriteInteger(BigInteger value)
    {
        var rootValueWasCompleted = StartValue();

        WriteByte((byte)'i');
        WriteBytes(Encoding.ASCII.GetBytes(value.ToString(CultureInfo.InvariantCulture)));
        WriteByte((byte)'e');

        if (rootValueWasCompleted)
        {
            _isComplete = true;
        }
    }

    public void WriteString(ReadOnlyMemory<byte> value)
    {
        WriteString(value.Span);
    }

    public void WriteString(ReadOnlySpan<byte> value)
    {
        WriteStringHeader(value.Length);
        WriteBytes(value);
    }

    /// <summary>Writes a string except its bytes: the caller writes them to the underlying output.</summary>
    internal void WriteStringHeader(int length)
    {
        var rootValueWasCompleted = StartValue();
        WriteStringHeaderCore(length);

        if (rootValueWasCompleted)
        {
            _isComplete = true;
        }
    }

    /// <summary>Writes a value that is already encoded, such as the bytes a value was parsed from.</summary>
    internal void WriteEncodedValue(ReadOnlySpan<byte> value)
    {
        WriteEncodedValueStart();
        WriteBytes(value);
    }

    /// <summary>Starts a value that is already encoded: the caller writes its bytes to the underlying output.</summary>
    internal void WriteEncodedValueStart()
    {
        var rootValueWasCompleted = StartValue();

        if (rootValueWasCompleted)
        {
            _isComplete = true;
        }
    }

    public void WriteUtf8String(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        WriteString(Encoding.UTF8.GetBytes(value));
    }

    public void WriteStartList()
    {
        StartValue();
        WriteByte((byte)'l');
        _containers.Add(new ContainerState(ContainerKind.List, ExpectingDictionaryKey: false));
    }

    public void WriteEndList()
    {
        EndContainer(ContainerKind.List);
    }

    public void WriteStartDictionary()
    {
        StartValue();
        WriteByte((byte)'d');
        _containers.Add(new ContainerState(ContainerKind.Dictionary, ExpectingDictionaryKey: true));
    }

    public void WriteUtf8Key(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        WriteKey(Encoding.UTF8.GetBytes(key));
    }

    public void WriteKey(ReadOnlySpan<byte> key)
    {
        WriteKeyHeader(key.Length);
        WriteBytes(key);
    }

    /// <summary>Writes a key except its bytes: the caller writes them to the underlying output.</summary>
    internal void WriteKeyHeader(int length)
    {
        var state = GetCurrentContainer();
        if (state.Kind != ContainerKind.Dictionary)
            throw new InvalidOperationException("Dictionary keys can only be written while inside a dictionary.");

        if (!state.ExpectingDictionaryKey)
            throw new InvalidOperationException("Cannot write a dictionary key while expecting a value.");

        WriteStringHeaderCore(length);
        _containers[^1] = state with { ExpectingDictionaryKey = false };
    }

    public void WriteEndDictionary()
    {
        EndContainer(ContainerKind.Dictionary);
    }

    public void Complete()
    {
        if (_isComplete)
            return;

        if (!_hasWrittenRootValue)
            throw new InvalidOperationException("Cannot complete bencode writing because no root value has been written.");

        if (_containers.Count != 0)
            throw new InvalidOperationException("Cannot complete bencode writing while containers are not closed.");

        _isComplete = true;
    }

    private bool StartValue()
    {
        if (_isComplete)
            throw new InvalidOperationException("A complete bencode value has already been written.");

        if (_containers.Count == 0)
        {
            if (_hasWrittenRootValue)
                throw new InvalidOperationException("Only one root bencode value can be written.");

            _hasWrittenRootValue = true;
            return true;
        }

        var state = _containers[^1];
        if (state.Kind == ContainerKind.Dictionary)
        {
            if (state.ExpectingDictionaryKey)
                throw new InvalidOperationException("Cannot write a dictionary value before writing its key.");

            _containers[^1] = state with { ExpectingDictionaryKey = true };
        }

        return false;
    }

    private void EndContainer(ContainerKind expectedContainerKind)
    {
        // Every check runs before the writer state is touched, so a rejected call leaves the container open
        // and the caller can recover from the InvalidOperationException.
        if (_containers.Count == 0)
            throw new InvalidOperationException($"Cannot end a {Describe(expectedContainerKind)} because no container is open.");

        var state = _containers[^1];
        if (state.Kind != expectedContainerKind)
            throw new InvalidOperationException($"Cannot end a {Describe(expectedContainerKind)} while inside a {Describe(state.Kind)}.");

        if (state.Kind is ContainerKind.Dictionary && !state.ExpectingDictionaryKey)
            throw new InvalidOperationException("Cannot end a dictionary while expecting a value for the last key.");

        _containers.RemoveAt(_containers.Count - 1);
        WriteByte((byte)'e');

        if (_containers.Count == 0)
        {
            _isComplete = true;
        }
    }

    private static string Describe(ContainerKind kind) => kind.ToString().ToLowerInvariant();

    private ContainerState GetCurrentContainer()
    {
        if (_containers.Count == 0)
            throw new InvalidOperationException("No container is currently open.");

        return _containers[^1];
    }

    private void WriteStringHeaderCore(int length)
    {
        WriteInt32(length);
        WriteByte((byte)':');
    }

    private void WriteInt32(int value)
    {
        Span<byte> buffer = stackalloc byte[16];
        if (!Utf8Formatter.TryFormat(value, buffer, out var written))
            throw new InvalidOperationException("Unable to write integer value.");

        WriteBytes(buffer[..written]);
    }

    private void WriteInt64(long value)
    {
        Span<byte> buffer = stackalloc byte[32];
        if (!Utf8Formatter.TryFormat(value, buffer, out var written))
            throw new InvalidOperationException("Unable to write integer value.");

        WriteBytes(buffer[..written]);
    }

    private void WriteByte(byte value)
    {
        var span = _writer.GetSpan(1);
        span[0] = value;
        _writer.Advance(1);
    }

    private void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        var span = _writer.GetSpan(bytes.Length);
        bytes.CopyTo(span);
        _writer.Advance(bytes.Length);
    }

    private enum ContainerKind
    {
        List,
        Dictionary,
    }

    private readonly record struct ContainerState(ContainerKind Kind, bool ExpectingDictionaryKey);
}
