namespace Meziantou.Framework.RobotsTxt;

/// <summary>
/// Limits what <see cref="RobotsFile"/> reads and keeps when it parses a <c>robots.txt</c> file.
/// </summary>
/// <remarks>
/// The site that is crawled controls the content of the file, so the limits protect the memory of the application.
/// </remarks>
public sealed class RobotsParseOptions
{
    internal static RobotsParseOptions Default { get; } = new();

    /// <summary>
    /// Gets the maximum number of characters to parse. Default is 512,000.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The content after the limit is ignored, with the line that crosses the limit, and <see cref="RobotsFile.IsTruncated"/>
    /// is <see langword="true"/>.
    /// </para>
    /// <para>
    /// RFC 9309 section 2.5 requires a crawler to parse at least 500 kibibytes. A character is at least one byte of UTF-8, so
    /// the default value is never under this limit.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int MaxContentLength
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = 500 * 1024;

    /// <summary>
    /// Gets the maximum number of errors that <see cref="RobotsFile.ParseErrors"/> holds. Default is 1,000.
    /// </summary>
    /// <remarks>The next errors are not reported, but the rest of the file is parsed.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int MaxParseErrors
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = 1000;
}
