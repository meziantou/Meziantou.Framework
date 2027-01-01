namespace Meziantou.Framework.CodeDom;

/// <summary>A text writer that supports indentation for generating formatted code.</summary>
public class IndentedTextWriter : TextWriter
{
    private bool _tabsPending;
    private bool _disposed;
    public const string DefaultTabString = "    ";

    public override Encoding Encoding => InnerWriter.Encoding;

    [AllowNull]
    public override string NewLine
    {
        get => InnerWriter.NewLine;
        set => InnerWriter.NewLine = value;
    }

    public int Indent
    {
        get;
        set
        {
            if (value < 0)
            {
                value = 0;
            }

            field = value;
        }
    }

    /// <summary>Gets or sets the nullable context set by the last <c>#nullable</c> directive that the generator wrote.</summary>
    internal NullableContext NullableContext { get; set; }

    /// <summary>Gets the nullable contexts to go back to after the code objects that are being written and that set their own context.</summary>
    internal Stack<NullableContext> OuterNullableContexts { get; } = new();

    /// <summary>Gets or sets the expression that the generator is writing in another form than the usual one, because of its place in the code.</summary>
    internal Expression? AlternateFormExpression { get; set; }

    /// <summary>Gets whether disposing this writer disposes the <see cref="InnerWriter"/>.</summary>
    public bool CloseWriter { get; }
    public TextWriter InnerWriter { get; }
    public string TabString { get; }

    public IndentedTextWriter(TextWriter writer)
      : this(writer, DefaultTabString)
    {
    }

    public IndentedTextWriter(TextWriter writer, string tabString)
        : this(writer, tabString, closeWriter: true)
    {
    }

    public IndentedTextWriter(TextWriter writer, string tabString, bool closeWriter)
      : base(CultureInfo.InvariantCulture)
    {
        TabString = tabString;
        InnerWriter = writer;
        CloseWriter = closeWriter;
        _tabsPending = true;
    }

    public override void Close()
    {
        Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            if (CloseWriter)
            {
                InnerWriter.Dispose();
            }
        }

        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            // The base method calls Dispose, which must not dispose the inner writer again
            _disposed = true;
            if (CloseWriter)
            {
                await InnerWriter.DisposeAsync().ConfigureAwait(false);
            }
        }

        await base.DisposeAsync().ConfigureAwait(false);
    }

    public override void Flush()
    {
        InnerWriter.Flush();
    }

    protected virtual void OutputTabs()
    {
        if (!_tabsPending)
            return;

        for (var index = 0; index < Indent; index++)
        {
            InnerWriter.Write(TabString);
        }

        _tabsPending = false;
    }

    public void EnsureNewLine()
    {
        if (_tabsPending)
            return;

        WriteLine();
    }

    /// <summary>Writes the indentation before a text, except when the text only ends the line: an empty line has no indentation.</summary>
    private void OutputTabsBefore(ReadOnlySpan<char> text)
    {
        if (text is not "\n" && !text.SequenceEqual(NewLine))
        {
            OutputTabs();
        }
    }

    /// <summary>
    /// Indents the next text when this one ends with a new line. The new lines inside a text are not followed by an indentation,
    /// because they can be a part of a string literal.
    /// </summary>
    private void SetTabsPendingAfter(ReadOnlySpan<char> text)
    {
        if (text.EndsWith('\n') || text.EndsWith(NewLine, StringComparison.Ordinal))
        {
            _tabsPending = true;
        }
    }

    public override void Write(string? value)
    {
        OutputTabsBefore(value);
        InnerWriter.Write(value);
        SetTabsPendingAfter(value);
    }

    public override void Write(bool value)
    {
        OutputTabs();
        InnerWriter.Write(value);
    }

    public override void Write(char value)
    {
        OutputTabsBefore([value]);
        InnerWriter.Write(value);
        SetTabsPendingAfter([value]);
    }

    public override void Write(char[]? buffer)
    {
        OutputTabsBefore(buffer);
        InnerWriter.Write(buffer);
        SetTabsPendingAfter(buffer);
    }

    public override void Write(char[] buffer, int index, int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);

        var text = buffer.AsSpan(index, count);
        OutputTabsBefore(text);
        InnerWriter.Write(buffer, index, count);
        SetTabsPendingAfter(text);
    }

    // The base implementation writes each chunk as a text, so a new line at the end of a chunk would indent the next one
    public override void Write(StringBuilder? value)
    {
        if (value is not null)
        {
            Write(value.ToString());
        }
    }

    public override void Write(double value)
    {
        OutputTabs();
        InnerWriter.Write(value);
    }

    public override void Write(float value)
    {
        OutputTabs();
        InnerWriter.Write(value);
    }

    public override void Write(int value)
    {
        OutputTabs();
        InnerWriter.Write(value);
    }

    public override void Write(long value)
    {
        OutputTabs();
        InnerWriter.Write(value);
    }

    public override void Write(object? value)
    {
        Write(value is IFormattable formattable ? formattable.ToString(format: null, InnerWriter.FormatProvider) : value?.ToString());
    }

    public override void Write(string format, object? arg0)
    {
        Write(string.Format(InnerWriter.FormatProvider, format, arg0));
    }

    public override void Write(string format, object? arg0, object? arg1)
    {
        Write(string.Format(InnerWriter.FormatProvider, format, arg0, arg1));
    }

    public override void Write(string format, params object?[] arg)
    {
        Write(string.Format(InnerWriter.FormatProvider, format, arg));
    }

    public void WriteLineNoTabs(string s)
    {
        InnerWriter.WriteLine(s);
        _tabsPending = true;
    }

    public override void WriteLine(string? value)
    {
        if (value is null)
        {
            WriteLine();
            return;
        }

        OutputTabs();
        InnerWriter.WriteLine(value);
        _tabsPending = true;
    }

    public override void WriteLine(StringBuilder? value)
    {
        WriteLine(value?.ToString());
    }

    public override void WriteLine()
    {
        //OutputTabs(); // do not create a line with only empty spaces
        InnerWriter.WriteLine();
        _tabsPending = true;
    }

    // The base implementation writes the line terminator as regular text, so the next line would not be indented
    public override async Task WriteLineAsync()
    {
        await InnerWriter.WriteLineAsync().ConfigureAwait(false);
        _tabsPending = true;
    }

    // TextWriter.WriteLineAsync(CancellationToken), which is not virtual, calls this method with the line terminator of the base class
    public override async Task WriteAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
    {
        if (!buffer.IsEmpty && buffer.Span.SequenceEqual(CoreNewLine))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await WriteLineAsync().ConfigureAwait(false);
            return;
        }

        await base.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
    }

    // The base implementation writes each chunk as a text, as Write(StringBuilder)
    public override Task WriteAsync(StringBuilder? value, CancellationToken cancellationToken = default)
    {
        if (cancellationToken.IsCancellationRequested)
            return Task.FromCanceled(cancellationToken);

        return value is null ? Task.CompletedTask : WriteAsync(value.ToString());
    }

    public override async Task WriteLineAsync(StringBuilder? value, CancellationToken cancellationToken = default)
    {
        OutputTabs();
        await InnerWriter.WriteLineAsync(value, cancellationToken).ConfigureAwait(false);
        _tabsPending = true;
    }

    public override void WriteLine(bool value)
    {
        OutputTabs();
        InnerWriter.WriteLine(value);
        _tabsPending = true;
    }

    public override void WriteLine(char value)
    {
        OutputTabs();
        InnerWriter.WriteLine(value);
        _tabsPending = true;
    }

    public override void WriteLine(char[]? buffer)
    {
        OutputTabs();
        InnerWriter.WriteLine(buffer);
        _tabsPending = true;
    }

    public override void WriteLine(char[] buffer, int index, int count)
    {
        OutputTabs();
        InnerWriter.WriteLine(buffer, index, count);
        _tabsPending = true;
    }

    public override void WriteLine(double value)
    {
        OutputTabs();
        InnerWriter.WriteLine(value);
        _tabsPending = true;
    }

    public override void WriteLine(float value)
    {
        OutputTabs();
        InnerWriter.WriteLine(value);
        _tabsPending = true;
    }

    public override void WriteLine(int value)
    {
        OutputTabs();
        InnerWriter.WriteLine(value);
        _tabsPending = true;
    }

    public override void WriteLine(long value)
    {
        OutputTabs();
        InnerWriter.WriteLine(value);
        _tabsPending = true;
    }

    public override void WriteLine(object? value)
    {
        OutputTabs();
        InnerWriter.WriteLine(value);
        _tabsPending = true;
    }

    public override void WriteLine(string format, object? arg0)
    {
        OutputTabs();
        InnerWriter.WriteLine(format, arg0);
        _tabsPending = true;
    }

    public override void WriteLine(string format, object? arg0, object? arg1)
    {
        OutputTabs();
        InnerWriter.WriteLine(format, arg0, arg1);
        _tabsPending = true;
    }

    public override void WriteLine(string format, params object?[] arg)
    {
        OutputTabs();
        InnerWriter.WriteLine(format, arg);
        _tabsPending = true;
    }

    public override void WriteLine(uint value)
    {
        OutputTabs();
        InnerWriter.WriteLine(value);
        _tabsPending = true;
    }
}
