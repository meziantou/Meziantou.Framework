using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Meziantou.Framework.Geo.Internals;

/// <summary>
/// Reads the features of a GeoJSON document from a stream, one at a time: the items of the <c>features</c> array of a
/// <c>FeatureCollection</c> are parsed as soon as they are read, and dropped from the buffer. Another document, such as
/// a <c>Feature</c> or a geometry, is read whole, as <see cref="GeoJson.Read"/> does.
/// </summary>
/// <remarks>
/// The data is read as soon as the stream returns it, so a feature is returned before the stream returns the next one. The
/// stream may return a few bytes at a time: the scan continues after the last token read, and never starts a feature again,
/// which would be quadratic in its size.
/// </remarks>
internal sealed class GeoJsonStreamReader : IDisposable
{
    private const int InitialBufferLength = 64 * 1024;

    /// <summary>The depth of the items of the 'features' array of the root object.</summary>
    private const int FeatureDepth = 2;

    private static readonly SearchValues<byte> Separators = SearchValues.Create(" \t\r\n,"u8);
    private static readonly SearchValues<byte> WhiteSpaces = SearchValues.Create(" \t\r\n"u8);
    private static readonly SearchValues<byte> NumberCharacters = SearchValues.Create("0123456789+-.eE"u8);

    private static ReadOnlySpan<byte> Utf8Bom => [0xEF, 0xBB, 0xBF];

    private byte[] _buffer = ArrayPool<byte>.Shared.Rent(InitialBufferLength);
    private int _start;
    private int _end;
    private bool _isFinalBlock;
    private bool _isFirstBlock = true;
    private bool _isReading;
    private JsonReaderState _state;

    // The start of the document while it may have to be read whole: until the 'features' array of a FeatureCollection starts
    private int _anchor;
    private int _featureStart;
    private Mode _mode;
    private Member _member;
    private string? _type;
    private bool _isNameInvalid;
    private GeoFeature? _feature;
    private GeoFeatureCollection? _features;

    // The token cut by the end of the buffer, and the position up to which its end was searched for
    private CutToken _cutToken;
    private int _cutTokenPosition;

    private GeoJsonStreamReader()
    {
    }

    private enum Mode
    {
        Start,
        Root,
        Features,
        Feature,
        Whole,
        End,
    }

    /// <summary>The member of the root object whose value is being read.</summary>
    private enum Member
    {
        Other,
        Type,
        Name,
        Features,
    }

    private enum CutToken
    {
        None,

        /// <summary>The white space and the comma before a token.</summary>
        Separator,
        String,

        /// <summary>The white space after a string, which is a property name when a colon follows.</summary>
        StringEnd,
        Number,
    }

    private enum Step
    {
        NeedMoreData,
        Feature,
        Features,
        End,
    }

    public static async IAsyncEnumerable<GeoFeature> ReadAsync(Stream stream, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var reader = new GeoJsonStreamReader();
        await reader.FillAsync(stream, cancellationToken).ConfigureAwait(false);
        while (true)
        {
            switch (reader.Next())
            {
                case Step.NeedMoreData:
                    await reader.FillAsync(stream, cancellationToken).ConfigureAwait(false);
                    break;

                case Step.Feature:
                    yield return reader._feature!;
                    reader._feature = null;
                    break;

                case Step.Features:
                    foreach (var feature in reader._features!)
                    {
                        yield return feature;
                    }

                    yield break;

                default:
                    yield break;
            }
        }
    }

    public void Dispose()
    {
        // When a read failed or was canceled, the stream may still write into the buffer: it is then left to the GC
        // instead of being returned to the pool.
        if (!_isReading)
        {
            ArrayPool<byte>.Shared.Return(_buffer);
        }

        _buffer = [];
    }

    private async ValueTask FillAsync(Stream stream, CancellationToken cancellationToken)
    {
        // Keep the bytes that are not consumed yet, the feature being read, and the whole document while it may be read whole
        var keep = _mode switch
        {
            Mode.Features or Mode.End => _start,
            Mode.Feature => _featureStart,
            _ => _anchor,
        };

        if (keep > 0)
        {
            _buffer.AsSpan(keep, _end - keep).CopyTo(_buffer);
            _start -= keep;
            _anchor -= keep;
            _featureStart -= keep;
            _cutTokenPosition -= keep;
            _end -= keep;
        }

        do
        {
            if (_end == _buffer.Length)
            {
                var buffer = ArrayPool<byte>.Shared.Rent(checked(_buffer.Length * 2));
                _buffer.AsSpan(0, _end).CopyTo(buffer);
                ArrayPool<byte>.Shared.Return(_buffer);
                _buffer = buffer;
            }

            _isReading = true;
            var read = await stream.ReadAsync(_buffer.AsMemory(_end), cancellationToken).ConfigureAwait(false);
            _isReading = false;
            _end += read;
            _isFinalBlock = read is 0;
        }
        while (!_isFinalBlock && (_isFirstBlock ? _end < Utf8Bom.Length : !IsCutTokenComplete()));

        if (_isFirstBlock)
        {
            _isFirstBlock = false;
            if (_buffer.AsSpan(0, _end).StartsWith(Utf8Bom))
            {
                _start = Utf8Bom.Length;
                _anchor = _start;
            }
        }
    }

    /// <summary>
    /// Indicates whether the token cut by the end of the buffer may now be complete. The JSON reader reads such a token from
    /// its start: doing so after each read would be quadratic in the size of a long string.
    /// </summary>
    private bool IsCutTokenComplete()
    {
        while (_cutToken is not CutToken.None)
        {
            // The position is after the end of the buffer when the character that follows a backslash is not read yet
            var data = _cutTokenPosition < _end ? _buffer.AsSpan(_cutTokenPosition, _end - _cutTokenPosition) : [];
            var index = _cutToken switch
            {
                CutToken.Separator => data.IndexOfAnyExcept(Separators),
                CutToken.String => data.IndexOfAny((byte)'"', (byte)'\\'),
                CutToken.StringEnd => data.IndexOfAnyExcept(WhiteSpaces),
                _ => data.IndexOfAnyExcept(NumberCharacters),
            };

            if (index < 0)
            {
                _cutTokenPosition = Math.Max(_cutTokenPosition, _end);
                return false;
            }

            _cutTokenPosition += index;
            switch (_cutToken)
            {
                case CutToken.Separator when data[index] is (byte)'"':
                    _cutToken = CutToken.String;
                    _cutTokenPosition++;
                    break;

                case CutToken.Separator:
                    // The other tokens are short: their first character is not one of a number, so they are read at once
                    _cutToken = CutToken.Number;
                    break;

                case CutToken.String when data[index] is (byte)'\\':
                    _cutTokenPosition += 2;
                    break;

                case CutToken.String:
                    _cutToken = CutToken.StringEnd;
                    _cutTokenPosition++;
                    break;

                default:
                    _cutToken = CutToken.None;
                    break;
            }
        }

        return true;
    }

    private Step Next()
    {
        try
        {
            return NextCore();
        }
        catch (JsonException ex)
        {
            throw new FormatException("The document is not valid JSON: " + ex.Message, ex);
        }
        catch (InvalidOperationException ex)
        {
            // A string with an escaped unpaired surrogate ("\ud800"), which a .NET string cannot be read from
            throw new FormatException("The JSON text contains a string that is not valid UTF-16: " + ex.Message, ex);
        }
    }

    private Step NextCore()
    {
        var reader = new Utf8JsonReader(_buffer.AsSpan(_start, _end - _start), _isFinalBlock, _state);
        while (reader.Read())
        {
            switch (_mode)
            {
                case Mode.Start:
                    _mode = reader.TokenType is JsonTokenType.StartObject ? Mode.Root : Mode.Whole;
                    break;

                case Mode.Root when reader.TokenType is JsonTokenType.EndObject && reader.CurrentDepth is 0:
                    // The root object of a document without a 'features' array is read whole
                    _mode = Mode.Whole;
                    break;

                // The deeper tokens are in the value of a member that is skipped
                case Mode.Root or Mode.End when reader.CurrentDepth is 1:
                    ReadRootMember(ref reader);
                    break;

                case Mode.Features when reader.TokenType is JsonTokenType.EndArray:
                    // The features were streamed: the rest of the root is checked and skipped
                    _mode = Mode.End;
                    _member = Member.Other;
                    break;

                case Mode.Features when reader.TokenType is JsonTokenType.StartObject:
                    _featureStart = _start + (int)reader.TokenStartIndex;
                    _mode = Mode.Feature;
                    break;

                case Mode.Features:
                    throw new FormatException("The items of a FeatureCollection must be features.");

                case Mode.Feature when reader.TokenType is JsonTokenType.EndObject && reader.CurrentDepth is FeatureDepth:
                    var featureEnd = _start + (int)reader.BytesConsumed;
                    using (var document = JsonDocument.Parse(_buffer.AsMemory(_featureStart, featureEnd - _featureStart)))
                    {
                        _feature = GeoJson.ReadFeature(document.RootElement);
                    }

                    _mode = Mode.Features;
                    Commit(ref reader);
                    return Step.Feature;

                case Mode.End when reader.TokenType is JsonTokenType.EndObject && reader.CurrentDepth is 0:
                    if (_type is not "FeatureCollection")
                        throw new FormatException(_type is null ? "A GeoJSON object must have a 'type' member." : "A GeoJSON object with a 'features' array must be a FeatureCollection.");

                    if (_isNameInvalid)
                        throw new FormatException("The name of the FeatureCollection is not a valid string.");

                    break;
            }
        }

        if (!_isFinalBlock)
        {
            // The reader is after the last token that is complete
            Commit(ref reader);
            _cutToken = _start == _end ? CutToken.None : CutToken.Separator;
            _cutTokenPosition = _start;
            return Step.NeedMoreData;
        }

        if (_mode is Mode.End)
            return Step.End;

        // The document is complete, and is not a FeatureCollection whose features were streamed
        using (var document = JsonDocument.Parse(_buffer.AsMemory(_anchor, _end - _anchor)))
        {
            _features = GeoJson.ReadFeatures(document.RootElement);
        }

        _mode = Mode.End;
        return Step.Features;
    }

    /// <summary>Reads a token of a member of the root object: its name, or its value, whose nested tokens are skipped.</summary>
    private void ReadRootMember(ref Utf8JsonReader reader)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.PropertyName when NameEquals(ref reader, "features"u8):
                _member = Member.Features;
                break;

            case JsonTokenType.PropertyName when NameEquals(ref reader, "type"u8):
                _member = Member.Type;
                break;

            case JsonTokenType.PropertyName when NameEquals(ref reader, "name"u8):
                _member = Member.Name;
                _isNameInvalid = false;
                break;

            case JsonTokenType.PropertyName:
                _member = Member.Other;
                break;

            case JsonTokenType.StartArray when _mode is Mode.Root && _member is Member.Features && _type is null or "FeatureCollection":
                _mode = Mode.Features;
                break;

            case JsonTokenType.String when _member is Member.Type:
                _type = reader.GetString();
                break;

            // The name of a collection is not returned, but GeoJson.Read decodes it: a name that is not a valid string makes
            // a FeatureCollection invalid
            case JsonTokenType.String when _member is Member.Name:
                _isNameInvalid = !IsValidString(ref reader);
                break;
        }
    }

    /// <summary>Compares a property name with a member of GeoJSON: a name with an escaped unpaired surrogate is none of them.</summary>
    private static bool NameEquals(ref Utf8JsonReader reader, ReadOnlySpan<byte> name)
    {
        try
        {
            return reader.ValueTextEquals(name);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Compares a property name with a member of GeoJSON: a name with an escaped unpaired surrogate is none of them.</summary>
    internal static bool NameEquals(JsonProperty property, string name)
    {
        try
        {
            return property.NameEquals(name);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static bool IsValidString(ref Utf8JsonReader reader)
    {
        try
        {
            _ = reader.GetString();
            return true;
        }
        catch (InvalidOperationException)
        {
            // Not valid UTF-8, or an escaped unpaired surrogate
            return false;
        }
    }

    private void Commit(ref Utf8JsonReader reader)
    {
        _start += (int)reader.BytesConsumed;
        _state = reader.CurrentState;
    }
}
