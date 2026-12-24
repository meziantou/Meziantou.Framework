namespace Meziantou.Framework.CodeDom;

/// <summary>A text writer that supports indentation for generating formatted code.</summary>
public class IndentedTextWriter : TextWriter
{
    private bool _tabsPending;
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
        if (!CloseWriter)
            return;

        InnerWriter.Close();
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

    public override void Write(string? value)
    {
        if (!string.Equals(value, NewLine, StringComparison.Ordinal))
        {
            OutputTabs();
        }

        InnerWriter.Write(value);
        if (value is not null && value.EndsWith(NewLine, StringComparison.Ordinal))
        {
            _tabsPending = true;
        }
    }

    public override void Write(bool value)
    {
        OutputTabs();
        InnerWriter.Write(value);
    }

    public override void Write(char value)
    {
        OutputTabs();
        InnerWriter.Write(value);
    }

    public override void Write(char[]? buffer)
    {
        OutputTabs();
        InnerWriter.Write(buffer);
    }

    public override void Write(char[] buffer, int index, int count)
    {
        OutputTabs();
        InnerWriter.Write(buffer, index, count);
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
        OutputTabs();
        InnerWriter.Write(value);
    }

    public override void Write(string format, object? arg0)
    {
        OutputTabs();
        InnerWriter.Write(format, arg0);
    }

    public override void Write(string format, object? arg0, object? arg1)
    {
        OutputTabs();
        InnerWriter.Write(format, arg0, arg1);
    }

    public override void Write(string format, params object?[] arg)
    {
        OutputTabs();
        InnerWriter.Write(format, arg);
    }

    public void WriteLineNoTabs(string s)
    {
        InnerWriter.WriteLine(s);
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
