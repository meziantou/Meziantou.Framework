namespace Meziantou.Framework;

/// <summary>Finds the positions where a word can be hyphenated, from the hyphenation patterns of a language.</summary>
/// <remarks>
/// <para>
/// The Unicode Standard defines where a line can break (see <see cref="Unicode.EnumerateLineBreaks(ReadOnlySpan{char}, UnicodeLineBreakStrictness, UnicodeWordBreakBehavior)"/>),
/// including after a soft hyphen, but hyphenating a word needs data for its language. This class applies the pattern
/// algorithm of Franklin Liang, the one of TeX, to patterns that the caller provides: no pattern is included in this
/// package. Patterns for many languages are published by the hyph-utf8 project of the TeX community, each under its own license.
/// The <c>Meziantou.Framework.Unicode.Hyphenation</c> package registers compiled dictionaries of 46 languages in a
/// <see cref="HyphenatorRegistry"/>, which finds the hyphenator of a language.
/// </para>
/// <para>The input that <c>Parse</c> and <c>Load</c> accept is the plain text form of the patterns:</para>
/// <list type="bullet">
/// <item><description>Patterns separated by white space, such as <c>hy3ph he2n .un1</c>: a digit between two letters gives the value of a break at that position, and a dot stands for the start or the end of a word.</description></item>
/// <item><description>Optionally inside a <c>\patterns{...}</c> group, with the exceptions in a <c>\hyphenation{...}</c> group, as in a TeX file.</description></item>
/// <item><description>Exceptions are words with their breaks, such as <c>as-so-ciate</c>; a word without a hyphen is never broken.</description></item>
/// <item><description><c>%</c> starts a comment that ends with the line.</description></item>
/// </list>
/// <para>
/// No other TeX command is interpreted: a file that uses macros, <c>\lccode</c> or the <c>^^</c> notation is rejected.
/// Hyphenation that changes the spelling of a word is not supported.
/// </para>
/// <para>An instance is immutable and can be used by several threads at the same time.</para>
/// </remarks>
public abstract class Hyphenator
{
    private protected Hyphenator(int leftHyphenMin, int rightHyphenMin, int maxWordLength, bool hyphenatesCapitalizedWords)
    {
        LeftHyphenMin = leftHyphenMin;
        RightHyphenMin = rightHyphenMin;
        MaxWordLength = maxWordLength;
        HyphenatesCapitalizedWords = hyphenatesCapitalizedWords;
    }

    /// <summary>Gets the smallest number of characters before the first break of a word.</summary>
    public int LeftHyphenMin { get; }

    /// <summary>Gets the smallest number of characters after the last break of a word.</summary>
    public int RightHyphenMin { get; }

    /// <summary>Gets the greatest length, in UTF-16 code units, of a word that is hyphenated: a longer word has no break.</summary>
    public int MaxWordLength { get; }

    /// <summary>Gets a value indicating whether the words that start with an uppercase letter should be hyphenated.</summary>
    /// <remarks>
    /// It is <see langword="false"/> for the English dictionaries of <c>Meziantou.Framework.Unicode.Hyphenation</c>, where such a word is usually
    /// a proper noun. <see cref="Hyphenate(ReadOnlySpan{char}, Span{int})"/> does not apply it: the caller knows whether the word starts a sentence.
    /// </remarks>
    public bool HyphenatesCapitalizedWords { get; }

    /// <summary>Gets the number of distinct patterns. The exceptions of a compiled dictionary are patterns.</summary>
    public abstract int PatternCount { get; }

    /// <summary>Gets the number of exceptions; 0 for a compiled dictionary.</summary>
    public abstract int ExceptionCount { get; }

    /// <summary>Loads the patterns of a language from UTF-8 files.</summary>
    /// <param name="patternsPath">The path of the file of the patterns. It can also contain the exceptions, in a <c>\hyphenation{...}</c> group.</param>
    /// <param name="exceptionsPath">The path of the file of the exceptions, or <see langword="null"/>.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="HyphenatorOptions.Default"/>.</param>
    /// <returns>The hyphenator.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="patternsPath"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException">The content is not valid UTF-8, is malformed, or exceeds a limit of <paramref name="options"/>.</exception>
    /// <exception cref="IOException">A file cannot be read.</exception>
    public static Hyphenator Load(string patternsPath, string? exceptionsPath = null, HyphenatorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(patternsPath);
        options ??= HyphenatorOptions.Default;
        using var patterns = File.OpenRead(patternsPath);
        using var exceptions = exceptionsPath is null ? null : File.OpenRead(exceptionsPath);
        return Load(patterns, exceptions, options);
    }

    /// <summary>Loads the patterns of a language from UTF-8 streams.</summary>
    /// <param name="patterns">The stream of the patterns. It can also contain the exceptions, in a <c>\hyphenation{...}</c> group. It is read to its end and left open.</param>
    /// <param name="exceptions">The stream of the exceptions, or <see langword="null"/>. It is read to its end and left open.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="HyphenatorOptions.Default"/>.</param>
    /// <returns>The hyphenator.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="patterns"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException">The content is not valid UTF-8, is malformed, or exceeds a limit of <paramref name="options"/>.</exception>
    public static Hyphenator Load(Stream patterns, Stream? exceptions = null, HyphenatorOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(patterns);
        options ??= HyphenatorOptions.Default;
        var patternBytes = ReadToEnd(patterns, options.MaxInputLength);
        var exceptionBytes = exceptions is null ? [] : ReadToEnd(exceptions, options.MaxInputLength);
        return Parse(patternBytes, exceptionBytes, options);
    }

    /// <summary>Loads the patterns of a language from UTF-8 files.</summary>
    /// <param name="patternsPath">The path of the file of the patterns. It can also contain the exceptions, in a <c>\hyphenation{...}</c> group.</param>
    /// <param name="exceptionsPath">The path of the file of the exceptions, or <see langword="null"/>.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="HyphenatorOptions.Default"/>.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The hyphenator.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="patternsPath"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException">The content is not valid UTF-8, is malformed, or exceeds a limit of <paramref name="options"/>.</exception>
    /// <exception cref="IOException">A file cannot be read.</exception>
    /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
    public static async Task<Hyphenator> LoadAsync(string patternsPath, string? exceptionsPath = null, HyphenatorOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(patternsPath);
        options ??= HyphenatorOptions.Default;
        var patterns = new FileStream(patternsPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using (patterns.ConfigureAwait(false))
        {
            var patternBytes = await ReadToEndAsync(patterns, options.MaxInputLength, cancellationToken).ConfigureAwait(false);
            byte[] exceptionBytes = [];
            if (exceptionsPath is not null)
            {
                var exceptions = new FileStream(exceptionsPath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
                await using (exceptions.ConfigureAwait(false))
                {
                    exceptionBytes = await ReadToEndAsync(exceptions, options.MaxInputLength, cancellationToken).ConfigureAwait(false);
                }
            }

            return Parse(patternBytes, exceptionBytes, options);
        }
    }

    /// <summary>Loads the patterns of a language from UTF-8 streams.</summary>
    /// <param name="patterns">The stream of the patterns. It can also contain the exceptions, in a <c>\hyphenation{...}</c> group. It is read to its end and left open.</param>
    /// <param name="exceptions">The stream of the exceptions, or <see langword="null"/>. It is read to its end and left open.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="HyphenatorOptions.Default"/>.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The hyphenator.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="patterns"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException">The content is not valid UTF-8, is malformed, or exceeds a limit of <paramref name="options"/>.</exception>
    /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
    public static async Task<Hyphenator> LoadAsync(Stream patterns, Stream? exceptions = null, HyphenatorOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(patterns);
        options ??= HyphenatorOptions.Default;
        var patternBytes = await ReadToEndAsync(patterns, options.MaxInputLength, cancellationToken).ConfigureAwait(false);
        var exceptionBytes = exceptions is null ? [] : await ReadToEndAsync(exceptions, options.MaxInputLength, cancellationToken).ConfigureAwait(false);
        return Parse(patternBytes, exceptionBytes, options);
    }

    /// <summary>Creates a hyphenator from the text of the patterns of a language.</summary>
    /// <param name="patterns">The patterns. They can also contain the exceptions, in a <c>\hyphenation{...}</c> group.</param>
    /// <param name="exceptions">The exceptions, or an empty span.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="HyphenatorOptions.Default"/>.</param>
    /// <returns>The hyphenator.</returns>
    /// <exception cref="FormatException">The content is malformed, or exceeds a limit of <paramref name="options"/>.</exception>
    public static Hyphenator Parse(ReadOnlySpan<char> patterns, ReadOnlySpan<char> exceptions = default, HyphenatorOptions? options = null)
    {
        options ??= HyphenatorOptions.Default;
        if (patterns.Length > options.MaxInputLength || exceptions.Length > options.MaxInputLength)
            throw new FormatException("The hyphenation patterns exceed the maximum input length");

        return PatternHyphenator.Create(patterns, exceptions, options);
    }

    /// <summary>Creates a hyphenator from the UTF-8 text of the patterns of a language.</summary>
    /// <param name="utf8Patterns">The patterns, in UTF-8. They can also contain the exceptions, in a <c>\hyphenation{...}</c> group.</param>
    /// <param name="utf8Exceptions">The exceptions, in UTF-8, or an empty span.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="HyphenatorOptions.Default"/>.</param>
    /// <returns>The hyphenator.</returns>
    /// <exception cref="FormatException">The content is not valid UTF-8, is malformed, or exceeds a limit of <paramref name="options"/>.</exception>
    public static Hyphenator Parse(ReadOnlySpan<byte> utf8Patterns, ReadOnlySpan<byte> utf8Exceptions = default, HyphenatorOptions? options = null)
    {
        options ??= HyphenatorOptions.Default;
        if (utf8Patterns.Length > options.MaxInputLength || utf8Exceptions.Length > options.MaxInputLength)
            throw new FormatException("The hyphenation patterns exceed the maximum input length");

        return Parse(Decode(utf8Patterns), Decode(utf8Exceptions), options);
    }

    /// <summary>Finds the positions where a word can be hyphenated.</summary>
    /// <param name="word">The word, without the punctuation or the spaces around it. Its case does not matter.</param>
    /// <param name="breakPositions">The buffer that receives the positions, in increasing order. A position is the index of the UTF-16 code unit of <paramref name="word"/> before which a hyphen can be inserted. As many elements as the length of the word are always enough.</param>
    /// <returns>The number of positions written; 0 when the word cannot be hyphenated, or is longer than <see cref="MaxWordLength"/>.</returns>
    /// <remarks>
    /// <para>
    /// A break is never inside a grapheme cluster, and it leaves at least <see cref="LeftHyphenMin"/> characters before it and
    /// <see cref="RightHyphenMin"/> after it. The method does not allocate: the working buffers of a word longer than 64 UTF-16 code
    /// units are rented from <see cref="System.Buffers.ArrayPool{T}.Shared"/>.
    /// </para>
    /// <para>
    /// A compiled dictionary counts the UTF-16 code units, not the grapheme clusters, and never breaks a word before a combining mark, U+200C or
    /// U+200D. It has no break for a word with a character that is not a letter of its patterns.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="breakPositions"/> is too small.</exception>
    public abstract int Hyphenate(ReadOnlySpan<char> word, Span<int> breakPositions);

    private static string Decode(ReadOnlySpan<byte> utf8)
    {
        // A byte order mark is not part of the text.
        if (utf8.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            utf8 = utf8[3..];
        }

        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(utf8);
        }
        catch (ArgumentException exception)
        {
            throw new FormatException("The hyphenation patterns are not valid UTF-8", exception);
        }
    }

    private static byte[] ReadToEnd(Stream stream, long maxLength)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = stream.Read(chunk)) > 0)
        {
            if (buffer.Length + read > maxLength)
                throw new FormatException("The hyphenation patterns exceed the maximum input length");

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static async Task<byte[]> ReadToEndAsync(Stream stream, long maxLength, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maxLength)
                throw new FormatException("The hyphenation patterns exceed the maximum input length");

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}
