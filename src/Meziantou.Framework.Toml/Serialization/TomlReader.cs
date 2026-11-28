using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Meziantou.Framework.Toml.Helpers;
using Meziantou.Framework.Toml.Serialization.Internal;
using Meziantou.Framework.Toml.Text;

namespace Meziantou.Framework.Toml.Serialization;

/// <summary>
/// Reads TOML tokens for use by <see cref="TomlConverter"/> implementations.
/// </summary>
/// <remarks>
/// The reader reads a <see cref="TomlDocument"/>, which validates the whole document first, and returns the keys of a table
/// defined in several places (for example an array of tables reopened after another table) as a single table.
/// </remarks>
public sealed class TomlReader
{
    private const ulong PropertyNameHashMask = 0x00FF_FFFF_FFFF_FFFFUL;

    private readonly TomlSerializerOptions _options;
    private List<(int Depth, TomlPropertiesMetadata Metadata, string? InlineValueName, string? LastPropertyName)>? _metadataCaptures;
    private int _depth;
    private readonly TomlSerializationOperationState _operationState;

    // The document read by the reader, walked in tree order
    private readonly TomlDocument? _document;
    private readonly bool _ownsDocument;
    private readonly bool _captureTrivia;
    private Frame[] _frames = [];
    private int _frameCount;
    private DocumentPhase _phase;
    private int _tokenIndex;
    private int _currentRow = -1;
    private TokenSource _currentSource;

    // The values read by user converters, innermost last, to check that each converter reads exactly its value
    private List<ConverterValue>? _converterValues;

    // A captured value: the buffered tokens are _buffer[_bufferStart.._bufferEnd], shared with the reader it was captured
    // from. The reader returns a StartDocument token before them and an EndDocument token after them.
    private readonly TomlReaderToken[]? _buffer;
    private readonly int[]? _bufferContainerEnds;
    private readonly int _bufferStart;
    private readonly int _bufferEnd;
    private bool _bufferStarted;
    private bool _bufferEnded;
    private readonly string? _filteredPropertyName;
    private int _bufferIndex;
    private int _bufferDepth;
    private string? _currentRawText;

    private string? _currentPropertyName;
    private string? _currentString;
    private long _currentData;
    private Utf8TomlTokenFlags _currentFlags;
    private TomlDateTime _currentDateTime;
    private bool _hasDateTime;
    private TomlSourceSpan? _currentSpan;
    private bool _currentSpanComputed;
    private bool _currentIsInline;
    private TomlTriviaMetadata[]? _currentLeadingTrivia;
    private TomlTriviaMetadata[]? _currentTrailingTrivia;
    private bool _currentTriviaComputed;
    private TomlTriviaMetadata[]? _previousTrailingTrivia;
    private TomlTokenType _tokenType;

    private TomlReader(TomlDocument document, bool ownsDocument, TomlSerializerOptions options, TomlSerializationOperationState operationState)
    {
        _document = document;
        _ownsDocument = ownsDocument;
        _options = options;
        _operationState = operationState ?? throw new ArgumentNullException(nameof(operationState));
        _captureTrivia = options.MetadataStore is not null;
        _tokenType = TomlTokenType.None;
        _currentSpanComputed = true;
        _currentTriviaComputed = true;
    }

    private TomlReader(TomlReaderBuffer buffer, string? filteredPropertyName)
    {
        _buffer = buffer.Tokens;
        _bufferContainerEnds = buffer.ContainerEnds;
        _bufferStart = buffer.Start;
        _bufferEnd = buffer.Start + buffer.Count;
        _filteredPropertyName = filteredPropertyName;
        _bufferIndex = buffer.Start;
        _options = buffer.Options;
        _operationState = buffer.OperationState;
        _tokenType = TomlTokenType.None;
        _currentSpanComputed = true;
        _currentTriviaComputed = true;
    }

    /// <summary>
    /// Creates a TOML reader over a string payload.
    /// </summary>
    /// <exception cref="TomlException">The document is not valid TOML, or is longer than <see cref="TomlSerializerOptions.MaxInputLength"/>.</exception>
    public static TomlReader Create(string toml, TomlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(toml);
        var effectiveOptions = options ?? TomlSerializerOptions.Default;
        return Create(toml, effectiveOptions, new TomlSerializationOperationState(effectiveOptions));
    }

    /// <summary>
    /// Creates a TOML reader over a text reader.
    /// </summary>
    /// <exception cref="TomlException">The document is not valid TOML, or is longer than <see cref="TomlSerializerOptions.MaxInputLength"/>.</exception>
    public static TomlReader Create(TextReader reader, TomlSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var effectiveOptions = options ?? TomlSerializerOptions.Default;
        return Create(TomlSerializer.ReadText(reader, effectiveOptions), effectiveOptions, new TomlSerializationOperationState(effectiveOptions));
    }

    /// <summary>
    /// Creates a TOML reader over a UTF-8 payload.
    /// </summary>
    /// <exception cref="TomlException">The document is not valid TOML, or is longer than <see cref="TomlSerializerOptions.MaxInputLength"/>.</exception>
    public static TomlReader Create(ReadOnlyMemory<byte> utf8Toml, TomlSerializerOptions? options = null)
    {
        var effectiveOptions = options ?? TomlSerializerOptions.Default;
        TomlSerializer.ThrowIfInputTooLong(utf8Toml.Length, effectiveOptions, "bytes");
        var document = TomlDocument.Parse(utf8Toml, effectiveOptions.GetDocumentOptions());
        return new TomlReader(document, ownsDocument: true, effectiveOptions, new TomlSerializationOperationState(effectiveOptions));
    }

    internal static TomlReader Create(string toml, TomlSerializerOptions options, TomlSerializationOperationState operationState)
    {
        ArgumentNullException.ThrowIfNull(toml);
        TomlSerializer.ThrowIfInputTooLong(toml.Length, options, "characters");
        var document = TomlDocument.Parse(toml, options.GetDocumentOptions());
        return new TomlReader(document, ownsDocument: true, options, operationState);
    }

    internal static TomlReader Create(TomlDocument document, bool ownsDocument, TomlSerializerOptions options, TomlSerializationOperationState operationState)
    {
        return new TomlReader(document, ownsDocument, options, operationState);
    }

    internal static TomlReader Create(TomlReaderBuffer buffer, string? filteredPropertyName = null)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        return new TomlReader(buffer, filteredPropertyName);
    }

    /// <summary>
    /// Gets the current token type.
    /// </summary>
    public TomlTokenType TokenType => _tokenType;

    /// <summary>
    /// Gets the current property name when <see cref="TokenType"/> is <see cref="TomlTokenType.PropertyName"/>.
    /// </summary>
    public string? PropertyName
    {
        get
        {
            if (_tokenType != TomlTokenType.PropertyName)
            {
                return null;
            }

            if (_currentPropertyName is null && _document is not null && _currentRow >= 0)
            {
                ref var row = ref _document.GetRow(_currentRow);
                _currentPropertyName = Utf8TomlStringDecoder.GetString(_document.GetKeySpan(row), row.KeyFlags);
            }

            return _currentPropertyName;
        }
    }

    /// <summary>
    /// Gets the optional source name associated with the TOML payload (for example, a file path).
    /// </summary>
    public string? SourceName => _options.SourceName;

    /// <summary>
    /// Gets the serializer options associated with this reader instance.
    /// </summary>
    public TomlSerializerOptions Options => _options;

    internal TomlSerializationOperationState OperationState => _operationState;

    /// <summary>
    /// Gets the position of the reader on the current token. Unlike <see cref="CurrentSpan"/>, it does not compute the location
    /// of the token, so it is cheap to get before reading a value, to report its errors.
    /// </summary>
    public TomlReaderState CurrentState => _buffer is not null ? new(_tokenType, _currentSpan, CurrentPosition, this) : new(_tokenType, CurrentPosition, this, _currentRow, _currentSource);

    private int CurrentPosition => _buffer is not null ? _bufferIndex : _tokenIndex;

    /// <summary>
    /// Gets the current line number (1-based).
    /// </summary>
    public int Line => CurrentSpan?.Start.Line + 1 ?? 0;

    /// <summary>
    /// Gets the current column number (1-based).
    /// </summary>
    public int Column => CurrentSpan?.Start.Column + 1 ?? 0;

    /// <summary>
    /// Gets the optional source span associated with the current token.
    /// </summary>
    public TomlSourceSpan? CurrentSpan
    {
        get
        {
            if (!_currentSpanComputed)
            {
                _currentSpanComputed = true;
                _currentSpan = ComputeCurrentSpan();
            }

            return _currentSpan;
        }
    }

    /// <summary>
    /// Gets a value indicating whether the current <see cref="TomlTokenType.StartTable"/> or <see cref="TomlTokenType.StartArray"/>
    /// token starts an inline table (<c>{</c>) or an inline array (<c>[</c>).
    /// </summary>
    /// <remarks>
    /// It is <see langword="false"/> for a table or an array of tables opened by a header or a dotted key, which a later
    /// header or dotted key can extend, and for any other token.
    /// </remarks>
    public bool IsInlineContainer => _tokenType is TomlTokenType.StartTable or TomlTokenType.StartArray && _currentIsInline;

    internal TomlTriviaMetadata[]? CurrentLeadingTrivia
    {
        get
        {
            ComputeTrivia();
            return _currentLeadingTrivia;
        }
    }

    internal TomlTriviaMetadata[]? CurrentTrailingTrivia
    {
        get
        {
            ComputeTrivia();
            return _currentTrailingTrivia;
        }
    }

    // The trailing trivia of the token before the current one, such as the end of the inline array or table just read
    internal TomlTriviaMetadata[]? PreviousTrailingTrivia => _previousTrailingTrivia;

    // How the current string or number is written
    internal Utf8TomlTokenFlags CurrentValueFlags => _currentFlags;

    /// <summary>
    /// Advances the reader to the next token.
    /// </summary>
    /// <exception cref="TomlException">The TOML document is invalid.</exception>
    public bool Read()
    {
        if (_converterValues is { Count: > 0 })
        {
            CountReadsAfterConverterValues();
        }

        if (_metadataCaptures is not { Count: > 0 } captures)
        {
            var hasToken = ReadCore();
            UpdateDepth();
            return hasToken;
        }

        // The property of a table whose metadata is captured: its name is known before the read, and its value after it
        var capture = captures[^1];
        var isCapturedProperty = _tokenType == TomlTokenType.PropertyName && capture.Depth == _depth;
        var name = isCapturedProperty ? PropertyName : null;
        var nameSpan = isCapturedProperty ? CurrentSpan : null;
        var leadingTrivia = isCapturedProperty ? CurrentLeadingTrivia : null;
        var result = ReadCore();
        UpdateDepth();
        if (isCapturedProperty)
        {
            TomlPropertyMetadataCapture.Capture(capture.Metadata, name!, nameSpan, leadingTrivia, CurrentTrailingTrivia, TomlPropertyMetadataCapture.GetDisplayKind(this));

            // The trailing comment of an inline array or table follows its closing token
            captures[^1] = capture with { InlineValueName = IsInlineContainer ? name : null, LastPropertyName = name };
        }

        // The comments after the last key of the document precede the end of its table
        if (_tokenType is TomlTokenType.EndTable && captures.Count > 0 && captures[^1] is { LastPropertyName: { } lastPropertyName } endingCapture && endingCapture.Depth > _depth)
        {
            TomlPropertyMetadataCapture.AppendTrailingTriviaAfterEndOfLine(endingCapture.Metadata, lastPropertyName, CurrentLeadingTrivia);
        }

        // A table left without EndPropertiesMetadataCapture, because an error was recovered from, stops capturing. So does the
        // capture of an inline table value when its end is read.
        while (captures.Count > 0 && captures[^1].Depth > _depth)
        {
            captures.RemoveAt(captures.Count - 1);
        }

        if (captures.Count > 0 && captures[^1] is { InlineValueName: { } inlineValueName } current && current.Depth == _depth &&
            _tokenType is TomlTokenType.EndTable or TomlTokenType.EndArray)
        {
            TomlPropertyMetadataCapture.AppendTrailingTrivia(current.Metadata, inlineValueName, CurrentTrailingTrivia);
            captures[^1] = current with { InlineValueName = null };
        }

        return result;
    }

    // The depth of the current token: a table and its properties have the same depth
    private void UpdateDepth()
    {
        switch (_tokenType)
        {
            case TomlTokenType.StartTable or TomlTokenType.StartArray:
                _depth++;
                break;
            case TomlTokenType.EndTable or TomlTokenType.EndArray:
                _depth--;
                if (_converterValues is { Count: > 0 })
                {
                    EndConverterValues();
                }

                break;
        }
    }

    // A converter reads its value and the token that follows it, as the built-in converters do: once the last token of the
    // value is read, exactly one more Read must be done
    internal object BeginConverterValue()
    {
        var isContainer = _tokenType is TomlTokenType.StartTable or TomlTokenType.StartArray;
        var value = new ConverterValue(isContainer ? _depth - 1 : _depth, isEnded: !isContainer);
        (_converterValues ??= []).Add(value);
        return value;
    }

    internal bool EndConverterValue(object value)
    {
        var converterValue = (ConverterValue)value;
        _converterValues!.Remove(converterValue);
        return converterValue.IsEnded && converterValue.ReadsAfterEnd == 1;
    }

    private void CountReadsAfterConverterValues()
    {
        foreach (var value in _converterValues!)
        {
            if (value.IsEnded)
            {
                value.ReadsAfterEnd++;
            }
        }
    }

    // The end token that returns to the depth of the parent of a container ends it
    private void EndConverterValues()
    {
        foreach (var value in _converterValues!)
        {
            if (!value.IsEnded && _depth <= value.ParentDepth)
            {
                value.IsEnded = true;
            }
        }
    }

    // Generated metadata captures how the properties of a table are written, like the reflection-based metadata does. The
    // reader records them, as the generated code reads property names in many places.
    internal TomlPropertiesMetadata? BeginPropertiesMetadataCapture()
    {
        if (_options.MetadataStore is null || _tokenType != TomlTokenType.StartTable)
        {
            return null;
        }

        var metadata = new TomlPropertiesMetadata();
        (_metadataCaptures ??= []).Add((_depth, metadata, null, null));
        return metadata;
    }

    internal void EndPropertiesMetadataCapture(TomlPropertiesMetadata metadata, object instance)
    {
        if (_metadataCaptures is { } captures)
        {
            for (var i = captures.Count - 1; i >= 0; i--)
            {
                if (ReferenceEquals(captures[i].Metadata, metadata))
                {
                    captures.RemoveAt(i);
                    break;
                }
            }
        }

        _options.MetadataStore!.SetProperties(instance, metadata);
    }

    private bool ReadCore()
    {
        _previousTrailingTrivia = _captureTrivia || _buffer is not null ? CurrentTrailingTrivia : null;
        _currentPropertyName = null;
        _currentString = null;
        _currentRawText = null;
        _hasDateTime = false;
        _currentIsInline = false;
        _currentFlags = Utf8TomlTokenFlags.None;
        if (_buffer is not null)
        {
            return ReadBuffered();
        }

        return ReadDocument();
    }

    private bool ReadBuffered()
    {
        if (!_bufferStarted)
        {
            _bufferStarted = true;
            ApplyBufferedToken(DocumentToken(TomlTokenType.StartDocument));
            return true;
        }

        while (true)
        {
            if (_bufferIndex >= _bufferEnd)
            {
                if (!_bufferEnded)
                {
                    _bufferEnded = true;
                    ApplyBufferedToken(DocumentToken(TomlTokenType.EndDocument));
                    return true;
                }

                _tokenType = TomlTokenType.EndDocument;
                _currentSpan = null;
                _currentLeadingTrivia = null;
                _currentTrailingTrivia = null;
                return false;
            }

            var token = _buffer![_bufferIndex++];
            if (token.TokenType is TomlTokenType.StartTable or TomlTokenType.StartArray)
            {
                _bufferDepth++;
            }
            else if (token.TokenType is TomlTokenType.EndTable or TomlTokenType.EndArray)
            {
                _bufferDepth--;
            }

            if (_filteredPropertyName is not null &&
                token.TokenType == TomlTokenType.PropertyName &&
                _bufferDepth == 1 &&
                string.Equals(token.PropertyName, _filteredPropertyName, StringComparison.Ordinal))
            {
                SkipBufferedValue();
                continue;
            }

            ApplyBufferedToken(token);
            return true;
        }
    }

    // Walks the document: StartDocument, the root table, then EndDocument. A table is StartTable, a PropertyName and a value
    // for each key, then EndTable. An array (an array of tables too) is StartArray, its elements, then EndArray.
    private bool ReadDocument()
    {
        _tokenIndex++;
        _currentSpanComputed = false;
        _currentTriviaComputed = false;
        var document = _document;
        switch (_phase)
        {
            case DocumentPhase.Start:
                _phase = DocumentPhase.Root;
                SetToken(TomlTokenType.StartDocument, -1, TokenSource.Document);
                return true;

            case DocumentPhase.Root:
                _phase = DocumentPhase.Values;
                PushFrame(TomlDocument.RootRow);
                SetToken(TomlTokenType.StartTable, TomlDocument.RootRow, TokenSource.ContainerStart);
                return true;

            case DocumentPhase.Values:
            {
                ref var frame = ref _frames[_frameCount - 1];
                ref var row = ref document!.GetRow(frame.Row);
                var isTable = row.Kind is TomlDocument.RowKind.Table or TomlDocument.RowKind.InlineTable;
                if (isTable && frame.Pending >= 0)
                {
                    var pending = frame.Pending;
                    frame.Pending = -1;
                    EmitValue(pending);
                    return true;
                }

                if (frame.Next >= 0)
                {
                    var child = frame.Next;
                    frame.Next = document.GetRow(child).NextSibling;
                    if (isTable)
                    {
                        frame.Pending = child;
                        SetToken(TomlTokenType.PropertyName, child, TokenSource.Key);
                    }
                    else
                    {
                        EmitValue(child);
                    }

                    return true;
                }

                var container = frame.Row;
                _frameCount--;
                SetToken(isTable ? TomlTokenType.EndTable : TomlTokenType.EndArray, container, TokenSource.ContainerEnd);
                _currentIsInline = row.Kind is TomlDocument.RowKind.InlineTable or TomlDocument.RowKind.Array;
                if (_frameCount == 0)
                {
                    _phase = DocumentPhase.End;
                }

                return true;
            }

            case DocumentPhase.End:
                _phase = DocumentPhase.Completed;
                SetToken(TomlTokenType.EndDocument, -1, TokenSource.Document);
                return true;

            default:
                _tokenType = TomlTokenType.EndDocument;
                _currentRow = -1;
                _currentSpan = null;
                _currentSpanComputed = true;
                _currentLeadingTrivia = null;
                _currentTrailingTrivia = null;
                _currentTriviaComputed = true;
                return false;
        }
    }

    private void EmitValue(int index)
    {
        ref var row = ref _document!.GetRow(index);
        switch (row.Kind)
        {
            case TomlDocument.RowKind.Table:
            case TomlDocument.RowKind.InlineTable:
                SetToken(TomlTokenType.StartTable, index, TokenSource.ContainerStart);
                _currentIsInline = row.Kind == TomlDocument.RowKind.InlineTable;
                EnsureSufficientExecutionStack();
                PushFrame(index);
                return;

            case TomlDocument.RowKind.Array:
            case TomlDocument.RowKind.ArrayOfTables:
                SetToken(TomlTokenType.StartArray, index, TokenSource.ContainerStart);
                _currentIsInline = row.Kind == TomlDocument.RowKind.Array;
                EnsureSufficientExecutionStack();
                PushFrame(index);
                return;
        }

        var token = row.Token;
        var type = token.Type switch
        {
            Utf8TomlTokenType.String => TomlTokenType.String,
            Utf8TomlTokenType.Integer => TomlTokenType.Integer,
            Utf8TomlTokenType.Float => TomlTokenType.Float,
            Utf8TomlTokenType.Boolean => TomlTokenType.Boolean,
            _ => TomlTokenType.DateTime,
        };

        SetToken(type, index, TokenSource.Value);
        _currentData = token.Data;
        _currentFlags = token.Flags;
    }

    private void SetToken(TomlTokenType type, int row, TokenSource source)
    {
        _tokenType = type;
        _currentRow = row;
        _currentSource = source;
    }

    private void PushFrame(int row)
    {
        if (_frameCount == _frames.Length)
        {
            Array.Resize(ref _frames, Math.Max(8, _frames.Length * 2));
        }

        _frames[_frameCount++] = new Frame(row, _document!.GetRow(row).FirstChild);
    }

    // Returns the pooled memory of the document, once the operation reported its errors
    internal void ReleaseDocument()
    {
        if (_ownsDocument)
        {
            _document?.Dispose();
        }
    }

    // The location is only computed for the error
    private void EnsureSufficientExecutionStack()
    {
        if (!TomlDepthHelper.HasSufficientExecutionStack())
        {
            TomlDepthHelper.EnsureSufficientExecutionStack(CurrentSpan);
        }
    }

    private TomlSourceSpan? ComputeCurrentSpan() => ComputeSpan(_currentRow, _currentSource);

    internal TomlSourceSpan? ComputeSpan(int rowIndex, TokenSource source)
    {
        if (_document is not { } document || rowIndex < 0)
        {
            return null;
        }

        ref var row = ref document.GetRow(rowIndex);
        switch (source)
        {
            case TokenSource.Key:
                return document.GetSourceSpan(row.KeyTokenStart, row.KeyTokenStart + row.KeyTokenLength - 1);

            case TokenSource.Value:
                return document.GetSourceSpan(row.Token.Start, row.Token.Start + row.Token.Length - 1);

            case TokenSource.ContainerStart:
                if (rowIndex == TomlDocument.RootRow)
                {
                    // The root table starts at the start of the document, where its errors, such as a missing required key, are reported
                    return new TomlSourceSpan(document.SourceName, new TomlTextPosition(0, 0, 0), new TomlTextPosition(0, 0, 0));
                }

                if (row.Kind is TomlDocument.RowKind.InlineTable or TomlDocument.RowKind.Array)
                {
                    return document.GetSourceSpan(row.Token.Start, row.Token.Start);
                }

                // A table or an array of tables defined by a header or a dotted key: the key that opens it
                return document.GetSourceSpan(row.KeyTokenStart, row.KeyTokenStart + row.KeyTokenLength - 1);

            case TokenSource.ContainerEnd:
                if (row.Kind is TomlDocument.RowKind.InlineTable or TomlDocument.RowKind.Array)
                {
                    var end = row.Token.Start + row.Token.Length - 1;
                    return document.GetSourceSpan(end, end);
                }

                var sectionEnd = row.SectionEnd >= 0 ? row.SectionEnd : document.Buffer.Length;
                return document.GetSourceSpan(sectionEnd, sectionEnd);

            default:
                return null;
        }
    }

    private void ComputeTrivia()
    {
        if (_currentTriviaComputed)
        {
            return;
        }

        _currentTriviaComputed = true;
        _currentLeadingTrivia = null;
        _currentTrailingTrivia = null;
        if (!_captureTrivia || _document is not { } document || _currentRow < 0)
        {
            return;
        }

        var buffer = document.Buffer;
        ref var row = ref document.GetRow(_currentRow);
        switch (_currentSource)
        {
            case TokenSource.Key:
            {
                // The comments of a header are before the header, and the comments of a key are before the key
                var isHeader = row.Kind is TomlDocument.RowKind.ArrayOfTables || (row.Kind == TomlDocument.RowKind.Table && row.Token.Type == Utf8TomlTokenType.TableHeader);
                TomlTriviaMetadata[]? leading = null;
                if (row.TriviaStart >= 0)
                {
                    var end = isHeader ? row.Token.Start : row.KeyTokenStart;
                    leading = TomlTriviaScanner.GetLeading(buffer, row.TriviaStart, end, skipEndOfPreviousLine: row.TriviaStart > document.ByteOrderMarkLength);
                    if (isHeader)
                    {
                        leading = TrimLeadingNewLines(leading);
                    }
                }

                // A later element of an array of tables has no key of its own: the comments of its header go to its first key
                if (row.Parent >= 0)
                {
                    var element = document.GetRow(row.Parent);
                    if (element.Kind == TomlDocument.RowKind.Table && element.Token.Type == Utf8TomlTokenType.ArrayOfTablesHeader && element.FirstChild == _currentRow &&
                        element.Parent >= 0 && document.GetRow(element.Parent).FirstChild != row.Parent)
                    {
                        var headerTrivia = new List<TomlTriviaMetadata>();
                        if (element.TriviaStart >= 0 && TrimLeadingNewLines(TomlTriviaScanner.GetLeading(buffer, element.TriviaStart, element.Token.Start, skipEndOfPreviousLine: true)) is { } headerLeading)
                        {
                            headerTrivia.AddRange(headerLeading);
                        }

                        if (GetHeaderTrailingTrivia(buffer, element) is { } headerTrailing)
                        {
                            foreach (var trivia in headerTrailing)
                            {
                                if (trivia.Kind == TomlTriviaKind.Comment)
                                {
                                    headerTrivia.Add(trivia);
                                    headerTrivia.Add(new TomlTriviaMetadata(TomlTriviaKind.NewLine, "\n"));
                                }
                            }
                        }

                        if (leading is not null)
                        {
                            headerTrivia.AddRange(leading);
                        }

                        leading = headerTrivia.Count > 0 ? [.. headerTrivia] : null;
                    }
                }

                _currentLeadingTrivia = leading;
                break;
            }

            case TokenSource.Value:
                _currentTrailingTrivia = TomlTriviaScanner.GetTrailing(buffer, row.Token.Start + row.Token.Length);
                break;

            // The comment after a header
            case TokenSource.ContainerStart when row.Token.Type is Utf8TomlTokenType.TableHeader or Utf8TomlTokenType.ArrayOfTablesHeader && row.Kind is TomlDocument.RowKind.Table or TomlDocument.RowKind.ArrayOfTables:
                _currentTrailingTrivia = GetHeaderTrailingTrivia(buffer, row);
                break;

            case TokenSource.ContainerEnd when row.Kind is TomlDocument.RowKind.InlineTable or TomlDocument.RowKind.Array:
                _currentTrailingTrivia = TomlTriviaScanner.GetTrailing(buffer, row.Token.Start + row.Token.Length);
                break;

            // The comments after the last key of the document
            case TokenSource.ContainerEnd when row.Kind == TomlDocument.RowKind.Table && row.SectionEnd == buffer.Length && row.SectionLastTokenEnd >= 0:
                _currentLeadingTrivia = TomlTriviaScanner.GetLeading(buffer, row.SectionLastTokenEnd, row.SectionEnd, skipEndOfPreviousLine: row.SectionLastTokenEnd > document.ByteOrderMarkLength);
                break;
        }
    }


    private static TomlTriviaMetadata[]? GetHeaderTrailingTrivia(ReadOnlySpan<byte> buffer, in TomlDocument.Row row)
    {
        var headerEnd = row.KeyTokenStart + row.KeyTokenLength;
        while (headerEnd < buffer.Length && buffer[headerEnd] is (byte)' ' or (byte)'\t')
        {
            headerEnd++;
        }

        while (headerEnd < buffer.Length && buffer[headerEnd] == ']')
        {
            headerEnd++;
        }

        return TomlTriviaScanner.GetTrailing(buffer, headerEnd);
    }

    // The blank lines before the comments of a header are not kept: the writer separates the tables itself
    private static TomlTriviaMetadata[]? TrimLeadingNewLines(TomlTriviaMetadata[]? trivia)
    {
        if (trivia is null)
        {
            return null;
        }

        var start = 0;
        while (start < trivia.Length && trivia[start].Kind is TomlTriviaKind.NewLine or TomlTriviaKind.Whitespaces)
        {
            start++;
        }

        return start == trivia.Length ? null : start == 0 ? trivia : trivia[start..];
    }
    // The current table or array of the document as a node, read without the tokens of its content, which are skipped. A
    // captured value, or the metadata store, needs the tokens.
    internal bool TryReadNode([NotNullWhen(true)] out Nodes.TomlNode? node)
    {
        if (_document is null || _currentSource != TokenSource.ContainerStart || _metadataCaptures is { Count: > 0 } || _options.MetadataStore is not null)
        {
            node = null;
            return false;
        }

        node = Nodes.TomlNode.Create(new TomlElement(_document, _currentRow));
        Skip();
        return true;
    }

    /// <summary>
    /// Checks whether the current property name matches the expected value, using an ordinal, case-sensitive comparison.
    /// </summary>
    /// <param name="expected">The expected property name.</param>
    /// <returns><c>true</c> when the property name matches; otherwise <c>false</c>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="expected"/> is <c>null</c>.</exception>
    public bool PropertyNameEquals(string expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        if (_tokenType != TomlTokenType.PropertyName)
        {
            return false;
        }

        if (_currentPropertyName is not null || _document is null)
        {
            return string.Equals(PropertyName, expected, StringComparison.Ordinal);
        }

        ref var row = ref _document.GetRow(_currentRow);
        return Utf8TomlStringDecoder.ValueEquals(_document.GetKeySpan(row), row.KeyFlags, expected.AsSpan());
    }

    /// <summary>
    /// Checks whether the current property name matches the expected UTF-8 value, using an ordinal, case-sensitive comparison.
    /// </summary>
    /// <param name="utf8Expected">The expected UTF-8 property name.</param>
    /// <returns><c>true</c> when the property name matches; otherwise <c>false</c>.</returns>
    public bool PropertyNameEquals(ReadOnlySpan<byte> utf8Expected)
    {
        if (_tokenType != TomlTokenType.PropertyName)
        {
            return false;
        }

        if (_currentPropertyName is not null || _document is null)
        {
            return PropertyName is { } name && Utf8TomlStringDecoder.ValueEquals(utf8Expected, Utf8TomlTokenFlags.RawValue, name.AsSpan());
        }

        ref var row = ref _document.GetRow(_currentRow);
        return Utf8TomlStringDecoder.ValueEquals(_document.GetKeySpan(row), row.KeyFlags, utf8Expected);
    }

    // The UTF-8 bytes of the current property name when they are its value (no escape sequence), read without allocating a string
    internal bool TryGetRawPropertyName(out ReadOnlySpan<byte> utf8)
    {
        if (_tokenType == TomlTokenType.PropertyName && _currentPropertyName is null && _document is not null && _currentRow >= 0)
        {
            ref var row = ref _document.GetRow(_currentRow);
            if (Utf8TomlStringDecoder.IsRaw(row.KeyFlags))
            {
                utf8 = _document.GetKeySpan(row);
                return true;
            }
        }

        utf8 = default;
        return false;
    }

    /// <summary>
    /// Attempts to get a stable hash for the current property name without materializing it.
    /// </summary>
    /// <param name="hash">
    /// When this method returns <c>true</c>, contains the property-name hash (case-sensitive): the 56 low bits of the FNV-1a
    /// hash of the Unicode code points of the name.
    /// </param>
    /// <returns><c>true</c> when the current token is a property name; otherwise <c>false</c>.</returns>
    public bool TryGetPropertyNameHash(out ulong hash)
    {
        if (_tokenType != TomlTokenType.PropertyName)
        {
            hash = 0;
            return false;
        }

        if (_document is null || _currentRow < 0)
        {
            hash = ComputePropertyNameHash(Encoding.UTF8.GetBytes(PropertyName ?? string.Empty));
            return true;
        }

        ref var row = ref _document.GetRow(_currentRow);
        var raw = _document.GetKeySpan(row);
        if ((row.KeyFlags & Utf8TomlTokenFlags.RawValue) != Utf8TomlTokenFlags.None)
        {
            hash = ComputePropertyNameHash(raw);
            return true;
        }

        var rented = ArrayPool<byte>.Shared.Rent(raw.Length);
        try
        {
            var length = Utf8TomlStringDecoder.Decode(raw, rented);
            hash = ComputePropertyNameHash(rented.AsSpan(0, length));
            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static ulong ComputePropertyNameHash(ReadOnlySpan<byte> utf8)
    {
        var hash = 14695981039346656037UL;
        var index = 0;
        while (index < utf8.Length)
        {
            var b = utf8[index];
            uint codePoint;
            if (b < 0x80)
            {
                codePoint = b;
                index++;
            }
            else
            {
                Rune.DecodeFromUtf8(utf8[index..], out var rune, out var consumed);
                codePoint = (uint)rune.Value;
                index += consumed;
            }

            hash ^= codePoint;
            hash *= 1099511628211UL;
        }

        return hash & PropertyNameHashMask;
    }

    private static TomlReaderToken DocumentToken(TomlTokenType tokenType)
        => new(tokenType, span: null, rawText: null, leadingTrivia: null, trailingTrivia: null, propertyName: null, stringValue: null, data: 0, flags: Utf8TomlTokenFlags.None, isInline: false, dateTime: default, hasDateTime: false);

    private void ApplyBufferedToken(TomlReaderToken token)
    {
        if (token.TokenType is TomlTokenType.StartTable or TomlTokenType.StartArray)
        {
            TomlDepthHelper.EnsureSufficientExecutionStack(token.Span);
        }

        _tokenType = token.TokenType;
        _currentSpan = token.Span;
        _currentSpanComputed = true;
        _currentRawText = token.RawText;
        _currentLeadingTrivia = token.LeadingTrivia;
        _currentTrailingTrivia = token.TrailingTrivia;
        _currentTriviaComputed = true;
        _currentPropertyName = token.PropertyName;
        _currentString = token.StringValue;
        _currentData = token.Data;
        _currentFlags = token.Flags;
        _currentIsInline = token.IsInline;
        _currentDateTime = token.DateTime;
        _hasDateTime = token.HasDateTime;
    }

    private void SkipBufferedValue()
    {
        if (_bufferIndex >= _bufferEnd)
        {
            return;
        }

        _bufferIndex = GetBufferedValueEnd(_bufferIndex);
    }

    // The index after the buffered value that starts at the index
    private int GetBufferedValueEnd(int index)
    {
        if (_buffer![index].TokenType is TomlTokenType.StartTable or TomlTokenType.StartArray)
        {
            return Math.Min(_bufferContainerEnds![index] + 1, _bufferEnd);
        }

        return index + 1;
    }

    /// <summary>
    /// Skips the current value.
    /// </summary>
    public void Skip()
    {
        if (_tokenType is not TomlTokenType.StartArray and not TomlTokenType.StartTable)
        {
            Read();
            return;
        }

        // The end token of a buffered container is read like any other token, so the depth and the metadata captures are
        // updated as if the tokens in between were read
        if (_buffer is not null && _bufferIndex > _bufferStart && _bufferContainerEnds![_bufferIndex - 1] is var endIndex &&
            endIndex >= _bufferIndex && endIndex < _bufferEnd && _buffer[endIndex].TokenType is TomlTokenType.EndArray or TomlTokenType.EndTable)
        {
            _bufferIndex = endIndex;
            Read();
            Read();
            return;
        }

        // The children of a container of the document are skipped by moving to its end
        if (_document is not null && _metadataCaptures is not { Count: > 0 } && _frameCount > 0 && _frames[_frameCount - 1].Row == _currentRow)
        {
            ref var frame = ref _frames[_frameCount - 1];
            frame.Next = -1;
            frame.Pending = -1;
            Read();
            Read();
            return;
        }

        var depth = 0;
        while (true)
        {
            if (_tokenType is TomlTokenType.StartArray or TomlTokenType.StartTable) depth++;
            else if (_tokenType is TomlTokenType.EndArray or TomlTokenType.EndTable) depth--;

            if (depth == 0)
            {
                Read();
                return;
            }

            if (!Read())
            {
                return;
            }
        }
    }

    /// <summary>
    /// Gets the current string value.
    /// </summary>
    public string GetString()
    {
        if (_tokenType != TomlTokenType.String)
        {
            throw CreateException($"Expected token {TomlTokenType.String} but was {_tokenType}.");
        }

        if (_currentString is not null)
        {
            return _currentString;
        }

        if (_document is null || _currentRow < 0)
        {
            _currentString = string.Empty;
            return _currentString;
        }

        ref var row = ref _document.GetRow(_currentRow);
        _currentString = Utf8TomlStringDecoder.GetString(_document.GetValueSpan(row), row.Token.Flags);
        return _currentString;
    }

    /// <summary>
    /// Gets the raw source text represented by the current token.
    /// </summary>
    /// <remarks>
    /// This API is intended for custom converters that need to preserve the original literal (for example, to implement exact parsing).
    /// </remarks>
    /// <exception cref="TomlException">The current token does not have a source span.</exception>
    public string GetRawText()
    {
        if (_buffer is not null)
        {
            if (_currentSpan is null)
            {
                throw CreateException("The current token does not have a source span.");
            }

            return _currentRawText ?? string.Empty;
        }

        if (_currentRawText is not null)
        {
            return _currentRawText;
        }

        if (_document is not { } document || _currentRow < 0)
        {
            throw CreateException("The current token does not have a source span.");
        }

        ref var row = ref document.GetRow(_currentRow);
        var buffer = document.Buffer;
        _currentRawText = _currentSource switch
        {
            TokenSource.Key => Encoding.UTF8.GetString(buffer.Slice(row.KeyTokenStart, row.KeyTokenLength)),
            TokenSource.Value => Encoding.UTF8.GetString(buffer.Slice(row.Token.Start, row.Token.Length)),
            _ when row.Kind is TomlDocument.RowKind.InlineTable or TomlDocument.RowKind.Array => Encoding.UTF8.GetString(buffer.Slice(row.Token.Start, row.Token.Length)),
            _ when row.KeyTokenLength > 0 => Encoding.UTF8.GetString(buffer.Slice(row.KeyTokenStart, row.KeyTokenLength)),
            _ => string.Empty,
        };

        return _currentRawText;
    }

    /// <summary>
    /// Gets the current integer value.
    /// </summary>
    public long GetInt64()
    {
        if (_tokenType != TomlTokenType.Integer)
        {
            throw CreateException($"Expected token {TomlTokenType.Integer} but was {_tokenType}.");
        }

        return _currentData;
    }

    /// <summary>
    /// Gets the current floating value.
    /// </summary>
    public double GetDouble()
    {
        if (_tokenType != TomlTokenType.Float && _tokenType != TomlTokenType.Integer)
        {
            throw CreateException($"Expected token {TomlTokenType.Float} but was {_tokenType}.");
        }

        return _tokenType == TomlTokenType.Float ? BitConverter.Int64BitsToDouble(_currentData) : _currentData;
    }

    /// <summary>
    /// Gets the current floating value as decimal.
    /// </summary>
    /// <exception cref="TomlException">The value is not a number, or is outside the range of <see cref="decimal"/>.</exception>
    public decimal GetDecimal()
    {
        if (_tokenType != TomlTokenType.Float && _tokenType != TomlTokenType.Integer)
        {
            throw CreateException($"Expected token {TomlTokenType.Float} but was {_tokenType}.");
        }

        if (_tokenType == TomlTokenType.Integer)
        {
            return GetInt64();
        }

        // Parse the literal rather than the double, which would lose digits
        if (_document is { } document && _currentRow >= 0)
        {
            ref var row = ref document.GetRow(_currentRow);
            if (Utf8TomlReader.TryGetDecimal(document.Buffer, row.Token, out var value))
            {
                return value;
            }
        }
        else if (TomlNumberParser.TryParseDecimal(Encoding.UTF8.GetBytes(GetRawText()), _currentFlags, out var value))
        {
            return value;
        }

        throw CreateException($"TOML float literal `{GetRawText()}` cannot be converted to decimal.");
    }

    /// <summary>
    /// Gets the current boolean value.
    /// </summary>
    public bool GetBoolean()
    {
        if (_tokenType != TomlTokenType.Boolean)
        {
            throw CreateException($"Expected token {TomlTokenType.Boolean} but was {_tokenType}.");
        }

        return _currentData != 0;
    }

    /// <summary>
    /// Gets the current TOML datetime value.
    /// </summary>
    public TomlDateTime GetTomlDateTime()
    {
        if (_tokenType != TomlTokenType.DateTime)
        {
            throw CreateException($"Expected token {TomlTokenType.DateTime} but was {_tokenType}.");
        }

        if (!_hasDateTime && _document is { } document && _currentRow >= 0)
        {
            ref var row = ref document.GetRow(_currentRow);
            _hasDateTime = Utf8TomlReader.TryGetTomlDateTime(document.Buffer, row.Token, out _currentDateTime);
        }

        if (!_hasDateTime)
        {
            throw CreateException("The current datetime token does not have a parsed value.");
        }

        return _currentDateTime;
    }

    /// <summary>
    /// Creates a <see cref="TomlException"/> with the current source location (when available).
    /// </summary>
    /// <param name="message">The exception message.</param>
    public TomlException CreateException(string message)
    {
        if (CurrentSpan is { } span)
        {
            return new TomlException(span, message);
        }

        return new TomlException(message);
    }

    // A key that maps to a member already read, such as Name and name when property names are case-insensitive, is an error
    // of the document: it is recorded with the others, and its value is skipped. A table that repeats a member whose first
    // table had errors cannot extend it; the document already has errors, so it is skipped without a misleading duplicate.
    internal void ReportDuplicateKey(string name)
    {
        var isRepeatedTable = _tokenType == TomlTokenType.StartTable && !IsInlineContainer;
        if (!isRepeatedTable || !_operationState.RecordsValueErrors || !_operationState.HasDiagnostics)
        {
            _operationState.RecordOrThrow(CreateException($"Duplicate key '{name}' was encountered."));
        }

        Skip();
    }

    internal bool SkipIfStateUnchanged(TomlReaderState state)
    {
        if (!IsStateUnchanged(state))
        {
            return false;
        }

        Skip();
        return true;
    }

    // Records the error of a value and continues with the next one: the value is skipped when the error happened on its first
    // token, and was already read when its errors were recorded
    internal bool TryRecoverValue(TomlException exception, TomlReaderState startState)
    {
        if (_operationState.IsRecordedValueError(exception))
        {
            return _operationState.CanContinueAfterRecordedValueError(exception, startState.TokenType, startState.Span);
        }

        if (!_operationState.CanAddDiagnostics(exception) || !IsStateUnchanged(startState))
        {
            return false;
        }

        _operationState.AddDiagnostics(exception);
        if (!_operationState.RecoversValueErrors)
        {
            return false;
        }

        Skip();
        return true;
    }

    internal bool IsStateUnchanged(TomlReaderState state)
        => _tokenType == state.TokenType && CurrentPosition == state.Position && ReferenceEquals(state.Reader, this);

    [RequiresUnreferencedCode(TomlTypeInfoResolverPipeline.ReflectionBasedSerializationMessage)]
    [RequiresDynamicCode(TomlTypeInfoResolverPipeline.ReflectionBasedSerializationMessage)]
    internal TomlTypeInfo ResolveTypeInfo(Type type)
    {
        return _operationState.ResolveTypeInfo(type);
    }

    internal TomlReaderBuffer CaptureCurrentValueToBuffer()
    {
        if (_buffer is not null)
        {
            return CaptureCurrentBufferedValueToBuffer();
        }

        var tokens = new List<TomlReaderToken>();
        AddCurrentToken(tokens);

        if (_tokenType is TomlTokenType.StartTable or TomlTokenType.StartArray)
        {
            var depth = 1;
            while (depth > 0)
            {
                if (!Read())
                {
                    break;
                }

                AddCurrentToken(tokens);

                if (_tokenType is TomlTokenType.StartTable or TomlTokenType.StartArray)
                {
                    depth++;
                }
                else if (_tokenType is TomlTokenType.EndTable or TomlTokenType.EndArray)
                {
                    depth--;
                }
            }

            Read(); // advance past container end
        }
        else
        {
            Read();
        }

        return new TomlReaderBuffer(tokens.ToArray(), 0, tokens.Count, _options, _operationState);
    }

    private TomlReaderBuffer CaptureCurrentBufferedValueToBuffer()
    {
        var currentIndex = _bufferIndex - 1;
        if (currentIndex < _bufferStart || currentIndex >= _bufferEnd)
        {
            throw new InvalidOperationException("Cannot capture before the buffered reader is positioned on a value.");
        }

        var endExclusive = GetBufferedValueEnd(currentIndex);

        // The captured value shares the tokens: copying them at every nested level would be quadratic
        var buffer = new TomlReaderBuffer(_buffer!, currentIndex, endExclusive - currentIndex, _options, _operationState, _bufferContainerEnds);

        if (_buffer![currentIndex].TokenType is TomlTokenType.StartTable or TomlTokenType.StartArray)
        {
            if (endExclusive - 1 > currentIndex && _buffer[endExclusive - 1].TokenType is TomlTokenType.EndTable or TomlTokenType.EndArray)
            {
                // The end token is read like any other, so the depths and the metadata captures are updated as if the tokens
                // of the value were read
                _bufferIndex = endExclusive - 1;
                Read(); // the end of the value
                Read(); // advance past the captured value
                return buffer;
            }

            // The value has no end token: restore the depth of its parent, which the start token increased
            _bufferDepth--;
            _depth--;
            if (_converterValues is { Count: > 0 })
            {
                EndConverterValues();
            }
        }

        _bufferIndex = endExclusive;
        Read(); // advance past the captured value

        return buffer;
    }

    private void AddCurrentToken(List<TomlReaderToken> tokens)
    {
        string? rawText = null;
        if (_tokenType is TomlTokenType.PropertyName or TomlTokenType.String or TomlTokenType.Integer or TomlTokenType.Float or TomlTokenType.Boolean or TomlTokenType.DateTime or TomlTokenType.StartTable or TomlTokenType.StartArray)
        {
            rawText = _document is not null && _currentRow >= 0 ? GetRawText() : null;
        }

        var stringValue = _tokenType == TomlTokenType.String ? GetString() : null;
        var propertyName = _tokenType == TomlTokenType.PropertyName ? PropertyName : null;
        var dateTime = _tokenType == TomlTokenType.DateTime ? GetTomlDateTime() : default;

        tokens.Add(new TomlReaderToken(
            _tokenType,
            CurrentSpan,
            rawText,
            CurrentLeadingTrivia,
            CurrentTrailingTrivia,
            propertyName,
            stringValue,
            _currentData,
            _currentFlags,
            _currentIsInline,
            dateTime,
            _tokenType == TomlTokenType.DateTime));
    }

    private enum DocumentPhase : byte
    {
        Start,
        Root,
        Values,
        End,
        Completed,
    }

    internal enum TokenSource : byte
    {
        Document,
        Key,
        Value,
        ContainerStart,
        ContainerEnd,
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private struct Frame(int row, int next)
    {
        public int Row = row;
        public int Next = next;
        public int Pending = -1;
    }

    private sealed class ConverterValue(int parentDepth, bool isEnded)
    {
        public int ParentDepth { get; } = parentDepth;

        public bool IsEnded { get; set; } = isEnded;

        public int ReadsAfterEnd { get; set; }
    }
}
