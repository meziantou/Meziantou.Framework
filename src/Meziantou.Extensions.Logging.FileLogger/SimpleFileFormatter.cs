using System.Buffers;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Meziantou.Extensions.Logging;

/// <summary>A <see cref="FileFormatter"/> that writes one human-readable line per log entry.</summary>
public sealed class SimpleFileFormatter : FileFormatter
{
    // The characters of char.IsControl, the line and paragraph separators, which some viewers show as line breaks, the bidirectional embeddings,
    // overrides and isolates, which change the order of the text that follows them, and the backslash that starts the escape sequences
    private static readonly SearchValues<char> EscapedCharacters = SearchValues.Create(
    [
        .. Enumerable.Range(0, 0x20).Concat(Enumerable.Range(0x7F, 0x21)).Concat(Enumerable.Range(0x2028, 7)).Concat(Enumerable.Range(0x2066, 4)).Select(c => (char)c),
        '\\',
    ]);

    /// <summary>Gets a shared instance of the <see cref="SimpleFileFormatter"/> class.</summary>
    public static SimpleFileFormatter Instance { get; } = new();

    /// <summary>Initializes a new instance of the <see cref="SimpleFileFormatter"/> class.</summary>
    public SimpleFileFormatter()
        : base(FileFormatterNames.Simple)
    {
    }

    /// <inheritdoc/>
    public override void Write<TState>(in LogEntry<TState> logEntry, DateTimeOffset timestamp, FileLoggerOptions options, IExternalScopeProvider? scopeProvider, TextWriter textWriter)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(textWriter);

        var message = logEntry.Formatter(logEntry.State, logEntry.Exception);
        if (string.IsNullOrEmpty(message) && logEntry.Exception is null)
            return;

        var escape = options.EscapeControlCharacters;
        if (options.TimestampFormat is not null)
        {
            Span<char> timestampBuffer = stackalloc char[64];
            if (timestamp.TryFormat(timestampBuffer, out var written, options.TimestampFormat, CultureInfo.InvariantCulture))
            {
                textWriter.Write('[');
                textWriter.Write(timestampBuffer[..written]);
                textWriter.Write("] ");
            }
            else
            {
                WriteSegment(textWriter, timestamp.ToString(options.TimestampFormat, CultureInfo.InvariantCulture), escape: false);
            }
        }

        if (options.IncludeLogLevel)
        {
            WriteSegment(textWriter, GetLogLevelString(logEntry.LogLevel), escape: false);
        }

        if (options.IncludeCategory)
        {
            WriteSegment(textWriter, logEntry.Category, escape);
        }

        if (options.IncludeEventId)
        {
            textWriter.Write("[EventId:");
            textWriter.Write(logEntry.EventId.Id.ToString(CultureInfo.InvariantCulture));
            if (logEntry.EventId.Name is not null)
            {
                textWriter.Write(':');
                WriteValue(textWriter, logEntry.EventId.Name, escape);
            }

            textWriter.Write("] ");
        }

        if (options.IncludeThreadId)
        {
            textWriter.Write("[ThreadId:");
            textWriter.Write(Environment.CurrentManagedThreadId.ToString(CultureInfo.InvariantCulture));
            textWriter.Write("] ");
        }

        if (options.IncludeActivityTracking && Activity.Current is { } activity)
        {
            textWriter.Write("[TraceId:");
            textWriter.Write(activity.TraceId.ToHexString());
            textWriter.Write(" SpanId:");
            textWriter.Write(activity.SpanId.ToHexString());
            textWriter.Write("] ");
        }

        scopeProvider?.ForEachScope(
            (scope, state) =>
            {
                state.TextWriter.Write("=> ");
                WriteValue(state.TextWriter, Convert.ToString(scope, CultureInfo.InvariantCulture), state.Escape);
                state.TextWriter.Write(' ');
            }, (TextWriter: textWriter, Escape: escape));

        WriteValue(textWriter, message, escape);

        if (logEntry.Exception is not null)
        {
            // Escaping the exception would be pointless if it could start a new line by itself
            if (escape)
            {
                textWriter.Write(' ');
            }
            else
            {
                textWriter.WriteLine();
            }

            WriteValue(textWriter, logEntry.Exception.ToString(), escape);
        }
    }

    private static void WriteValue(TextWriter textWriter, string? value, bool escape)
    {
        if (value is null)
            return;

        if (!escape)
        {
            textWriter.Write(value);
            return;
        }

        var remaining = value.AsSpan();
        while (remaining.IndexOfAny(EscapedCharacters) is >= 0 and var index)
        {
            textWriter.Write(remaining[..index]);
            var c = remaining[index];
            switch (c)
            {
                case '\\':
                    textWriter.Write("\\\\");
                    break;

                case '\r':
                    textWriter.Write("\\r");
                    break;

                case '\n':
                    textWriter.Write("\\n");
                    break;

                case '\t':
                    textWriter.Write("\\t");
                    break;

                default:
                    textWriter.Write("\\u");
                    textWriter.Write(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    break;
            }

            remaining = remaining[(index + 1)..];
        }

        textWriter.Write(remaining);
    }

    private static void WriteSegment(TextWriter textWriter, string value, bool escape)
    {
        textWriter.Write('[');
        WriteValue(textWriter, value, escape);
        textWriter.Write("] ");
    }
}
