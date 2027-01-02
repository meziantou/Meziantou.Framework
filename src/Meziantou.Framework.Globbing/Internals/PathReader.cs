using System.Runtime.InteropServices;
using System.Diagnostics;

namespace Meziantou.Framework.Globbing.Internals;

[StructLayout(LayoutKind.Auto)]
internal ref struct PathReader
{
    private ReadOnlySpan<char> _filename;
    private int _currentSegmentLength;
    private readonly bool _pathSeparatorAware;
    private readonly bool _slashSeparatorOnly;

    /// <param name="path">The directory, or the whole path when <paramref name="filename"/> is empty.</param>
    /// <param name="filename">The file name, which must not contain a separator.</param>
    /// <param name="itemType">The type of the item, or <see langword="null"/> to read it from a trailing separator.</param>
    /// <param name="pathSeparatorAware">Whether the path is made of segments, rather than a plain string.</param>
    /// <param name="slashSeparatorOnly">
    ///     Whether only '/' separates the segments, as in the paths of a git repository. Otherwise, the separators of
    ///     the OS do: on Windows, a '\' separates the segments too.
    /// </param>
    public PathReader(ReadOnlySpan<char> path, ReadOnlySpan<char> filename, PathItemType? itemType, bool pathSeparatorAware = true, bool slashSeparatorOnly = false)
    {
        _pathSeparatorAware = pathSeparatorAware;
        _slashSeparatorOnly = slashSeparatorOnly;
        if (path.IsEmpty)
        {
            CurrentText = filename;
            _filename = [];
        }
        else
        {
            CurrentText = path;
            _filename = filename;
        }

        _currentSegmentLength = int.MinValue;

        if (itemType is null)
        {
            // A pattern that is not path-separator aware matches a plain string: a trailing '/' belongs to it and
            // says nothing about the kind of item, so it must not be trimmed.
            if (_pathSeparatorAware)
            {
                if (!_filename.IsEmpty)
                {
                    if (IsSeparator(_filename[^1]))
                    {
                        _filename = _filename[..^1];
                        IsDirectory = true;
                    }
                }
                else
                {
                    if (!CurrentText.IsEmpty && IsSeparator(CurrentText[^1]))
                    {
                        CurrentText = CurrentText[..^1];
                        IsDirectory = true;
                    }
                }
            }
        }
        else
        {
            IsDirectory = itemType is PathItemType.Directory;
        }

        if (!_filename.IsEmpty && IndexOfSeparatorInPath(_filename) >= 0)
            throw new ArgumentException("Filename contains a directory separator", nameof(filename));
    }

    public bool IsDirectory { get; }

    public ReadOnlySpan<char> CurrentText { get; private set; }
    public ReadOnlySpan<char> CurrentSegment => CurrentText[..CurrentSegmentLength];

    /// <summary>The text that ends with the last segment of the path.</summary>
    public readonly ReadOnlySpan<char> EndText => _filename.IsEmpty ? TextWithoutTrailingSeparator : _filename;

    /// <summary>
    ///     <see cref="CurrentText"/> without its trailing separator, which only ends the last segment: the matcher
    ///     consumes it with <see cref="ConsumeEndOfSegment"/>, so "a/b/" ends with the segment "b", not with an empty one.
    /// </summary>
    private readonly ReadOnlySpan<char> TextWithoutTrailingSeparator => !CurrentText.IsEmpty && IsSeparator(CurrentText[^1]) ? CurrentText[..^1] : CurrentText;

    public int CurrentSegmentLength
    {
        get
        {
            if (_currentSegmentLength == int.MinValue)
            {
                _currentSegmentLength = _pathSeparatorAware ? IndexOfSeparatorInPath(CurrentText) : -1;
                if (_currentSegmentLength == -1)
                {
                    _currentSegmentLength = CurrentText.Length;
                }
            }

            return _currentSegmentLength;
        }
    }

    public readonly bool IsEndOfCurrentSegment => CurrentText.IsEmpty || (_pathSeparatorAware && IsSeparator(CurrentText[0]));

    public readonly ReadOnlySpan<char> LastSegment
    {
        get
        {
            if (!_filename.IsEmpty)
                return _filename;

            var endSegmentIndex = LastIndexOfSeparatorInPath(CurrentText);
            if (endSegmentIndex == -1)
                return CurrentText;

            return CurrentText[(endSegmentIndex + 1)..];
        }
    }

    public readonly bool IsEndOfPath => CurrentText.IsEmpty;

    /// <summary>
    ///     The length of the text left to read, which identifies the position of the reader at the start of a segment: it
    ///     decreases with each segment, and it is 0 at the end of the path.
    /// </summary>
    public readonly int RemainingLength => CurrentText.Length + _filename.Length;

    /// <summary>The <see cref="RemainingLength"/> at the start of the last segment that starts with a dot, or 0 when no segment left to read does.</summary>
    public readonly int RemainingLengthAtLastSegmentStartingWithDot
    {
        get
        {
            if (!_filename.IsEmpty && _filename[0] == '.')
                return _filename.Length;

            var text = CurrentText;
            var index = text.LastIndexOf(['/', '.']);
            if (!IsSlashTheOnlySeparator(_slashSeparatorOnly))
            {
                index = Math.Max(index, text.LastIndexOf([Path.DirectorySeparatorChar, '.']));
            }

            if (index >= 0)
                return text.Length - (index + 1) + _filename.Length;

            return !text.IsEmpty && text[0] == '.' ? RemainingLength : 0;
        }
    }

    public void ConsumeInSegment(int count)
    {
        Debug.Assert(count > 0);
        Debug.Assert(count <= CurrentSegmentLength);

        CurrentText = CurrentText[count..];
        if (_currentSegmentLength != int.MinValue)
        {
            _currentSegmentLength -= count;
        }
    }

    public void ConsumeEndOfSegment()
    {
        if (!_pathSeparatorAware)
        {
            CurrentText = _filename;
            _filename = [];
            _currentSegmentLength = CurrentText.Length;
            return;
        }

        if (CurrentText.IsEmpty)
        {
            CurrentText = _filename;
            _filename = [];
            _currentSegmentLength = CurrentText.Length;
        }
        else
        {
            Debug.Assert(IsPathSeparator());
            CurrentText = CurrentText[1..];
            _currentSegmentLength = int.MinValue;
            MoveToFileNameAfterTrailingSeparator();
        }
    }

    /// <summary>
    ///     A directory given with a trailing separator, such as "src/" or the root "/", is exhausted once that
    ///     separator is consumed, and the file name is the next segment.
    /// </summary>
    private void MoveToFileNameAfterTrailingSeparator()
    {
        if (CurrentText.IsEmpty && !_filename.IsEmpty)
        {
            CurrentText = _filename;
            _filename = [];
            _currentSegmentLength = CurrentText.Length;
        }
    }

    public void ConsumeToLastSegment()
    {
        if (!_filename.IsEmpty)
        {
            CurrentText = _filename;
            _filename = [];
        }
        else
        {
            // When the text holds no separator, index is -1 and the slice starts at 0, which keeps the whole text.
            var text = TextWithoutTrailingSeparator;
            var index = LastIndexOfSeparatorInPath(text);
            CurrentText = text[(index + 1)..];
        }

        _currentSegmentLength = CurrentText.Length;
    }

    public void ConsumeSegment()
    {
        if (!_pathSeparatorAware)
        {
            CurrentText = _filename;
            _filename = [];
            _currentSegmentLength = CurrentText.Length;
            return;
        }

        var endSegmentIndex = IndexOfSeparatorInPath(CurrentText);
        if (endSegmentIndex == -1)
        {
            CurrentText = _filename;
            _filename = [];
            _currentSegmentLength = CurrentText.Length;
        }
        else
        {
            CurrentText = CurrentText[(endSegmentIndex + 1)..];
        }

        _currentSegmentLength = int.MinValue;
        MoveToFileNameAfterTrailingSeparator();
    }

    public void ConsumeToEnd()
    {
        CurrentText = [];
        _filename = [];
        _currentSegmentLength = 0;
    }

    public bool TryConsumePathSuffix(string[] segments, StringComparison comparison)
    {
        // The trailing separator of the directory only separates it from the file name, or ends the last segment
        ReadOnlySpan<char> currentText = TextWithoutTrailingSeparator;
        ReadOnlySpan<char> filename = _filename;

        for (var i = segments.Length - 1; i >= 0; i--)
        {
            ReadOnlySpan<char> currentSegment;
            if (!filename.IsEmpty)
            {
                currentSegment = filename;
                filename = [];
            }
            else
            {
                if (currentText.IsEmpty)
                    return false;

                var endSegmentIndex = LastIndexOfSeparatorInPath(currentText);
                if (endSegmentIndex == -1)
                {
                    currentSegment = currentText;
                    currentText = [];
                }
                else
                {
                    currentSegment = currentText[(endSegmentIndex + 1)..];
                    currentText = currentText[..endSegmentIndex];
                }
            }

            if (!currentSegment.Equals(segments[i].AsSpan(), comparison))
                return false;
        }

        ConsumeToEnd();
        return true;
    }

    /// <summary>Whether one of the segments of the text left to read starts with a dot.</summary>
    public readonly bool HasSegmentStartingWithDot()
    {
        if (!_filename.IsEmpty && _filename[0] == '.')
            return true;

        return HasSegmentStartingWithDot(CurrentText, _slashSeparatorOnly);
    }

    /// <summary>Whether one of the segments of <paramref name="text"/> starts with a dot.</summary>
    public static bool HasSegmentStartingWithDot(ReadOnlySpan<char> text, bool slashSeparatorOnly)
    {
        if (!text.IsEmpty && text[0] == '.')
            return true;

        // A single search for the separator followed by a dot, rather than one search per dot: a path such as
        // 'src/Meziantou.Framework.Globbing/Glob.cs' holds a dot in most of its segments.
        if (text.IndexOf(['/', '.']) >= 0)
            return true;

        return !IsSlashTheOnlySeparator(slashSeparatorOnly) && text.IndexOf([Path.DirectorySeparatorChar, '.']) >= 0;
    }

    // Both separators are '/' on Unix, where a search for a single character is faster. The condition is a
    // constant for the JIT.
    public static int IndexOfSeparator(ReadOnlySpan<char> text)
    {
        return Path.DirectorySeparatorChar == Path.AltDirectorySeparatorChar ? text.IndexOf(Path.DirectorySeparatorChar) : text.IndexOfAny(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static int LastIndexOfSeparator(ReadOnlySpan<char> text)
    {
        return Path.DirectorySeparatorChar == Path.AltDirectorySeparatorChar ? text.LastIndexOf(Path.DirectorySeparatorChar) : text.LastIndexOfAny(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static bool IsPathSeparator(char c)
    {
        return c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar;
    }

    public readonly bool IsPathSeparator()
    {
        if (!_pathSeparatorAware || CurrentText.IsEmpty)
            return false;

        return IsSeparator(CurrentText[0]);
    }

    /// <summary>
    ///     Gets whether the paths of the dialect are the paths of a git repository, where only '/' separates the
    ///     segments and a '\' is an ordinary character, whatever the OS.
    /// </summary>
    public static bool UsesSlashSeparatorOnly(GlobDialect dialect) => dialect is GlobDialect.GitHubCodeOwners or GlobDialect.GitLabCodeOwners;

    // '/' is the only separator of the OS on Unix, where the condition is a constant for the JIT
    public static bool IsSlashTheOnlySeparator(bool slashSeparatorOnly) => Path.DirectorySeparatorChar == '/' || slashSeparatorOnly;

    public static int IndexOfSeparator(ReadOnlySpan<char> text, bool slashSeparatorOnly) => IsSlashTheOnlySeparator(slashSeparatorOnly) ? text.IndexOf('/') : IndexOfSeparator(text);

    public static int LastIndexOfSeparator(ReadOnlySpan<char> text, bool slashSeparatorOnly) => IsSlashTheOnlySeparator(slashSeparatorOnly) ? text.LastIndexOf('/') : LastIndexOfSeparator(text);

    public static bool IsSeparator(char c, bool slashSeparatorOnly) => IsSlashTheOnlySeparator(slashSeparatorOnly) ? c == '/' : IsPathSeparator(c);

    private readonly int IndexOfSeparatorInPath(ReadOnlySpan<char> text) => IndexOfSeparator(text, _slashSeparatorOnly);

    private readonly int LastIndexOfSeparatorInPath(ReadOnlySpan<char> text) => LastIndexOfSeparator(text, _slashSeparatorOnly);

    private readonly bool IsSeparator(char c) => IsSeparator(c, _slashSeparatorOnly);
}
