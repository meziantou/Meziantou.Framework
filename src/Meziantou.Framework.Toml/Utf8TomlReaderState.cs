using System.Runtime.InteropServices;

namespace Meziantou.Framework.Toml;

/// <summary>
/// The state of a <see cref="Utf8TomlReader"/>, to continue reading in a new reader when the input comes in several buffers.
/// </summary>
/// <remarks>
/// Get it from <see cref="Utf8TomlReader.CurrentState"/>, drop the first <see cref="Utf8TomlReader.BytesConsumed"/> bytes of
/// the input, and pass it with the remaining bytes followed by the new data to the constructor of the next reader.
/// </remarks>
[StructLayout(LayoutKind.Auto)]
public struct Utf8TomlReaderState
{
    internal Utf8TomlReader.StateData _data;

    /// <summary>Initializes a new state with the specified options.</summary>
    /// <param name="options">The options of the reader.</param>
    public Utf8TomlReaderState(Utf8TomlReaderOptions options)
    {
        Options = options;
    }

    /// <summary>Gets the options of the reader.</summary>
    public Utf8TomlReaderOptions Options { get; }
}
