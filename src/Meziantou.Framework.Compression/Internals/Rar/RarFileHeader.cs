namespace Meziantou.Framework.Compression.Internals.Rar;

/// <summary>
/// The header of a file or of a service (comment, ...). An archive opened for random access keeps the headers of all its
/// files, so the fields are packed, and the ones that most entries do not have are in another object.
/// </summary>
internal sealed class RarFileHeader : RarHeader
{
    private const long NoTime = long.MinValue;

    private Flags _flags;
    private byte _hostOperatingSystem;
    private byte _method;
    private short _unpackVersion;
    private short _lastWriteTimeOffsetMinutes;
    private uint _crc32;
    private long _lastWriteTimeTicks = NoTime;
    private OptionalFields? _optional;

    [Flags]
    private enum Flags : byte
    {
        None = 0,
        Rar5 = 1,
        SplitBefore = 2,
        SplitAfter = 4,
        Directory = 8,
        Solid = 16,
        Encrypted = 32,
        Crc32 = 64,
    }

    public RarFormatVersion Format
    {
        get => HasFlag(Flags.Rar5) ? RarFormatVersion.Rar5 : RarFormatVersion.Rar4;
        init => SetFlag(Flags.Rar5, value is RarFormatVersion.Rar5);
    }

    public string Name { get; set; } = "";

    public long UnpackedSize { get; set; }

    public bool SplitBefore
    {
        get => HasFlag(Flags.SplitBefore);
        set => SetFlag(Flags.SplitBefore, value);
    }

    public bool SplitAfter
    {
        get => HasFlag(Flags.SplitAfter);
        set => SetFlag(Flags.SplitAfter, value);
    }

    public bool IsDirectory
    {
        get => HasFlag(Flags.Directory);
        set => SetFlag(Flags.Directory, value);
    }

    public bool IsSolid
    {
        get => HasFlag(Flags.Solid);
        set => SetFlag(Flags.Solid, value);
    }

    public RarHostOperatingSystem HostOperatingSystem
    {
        get => (RarHostOperatingSystem)_hostOperatingSystem;
        set => _hostOperatingSystem = (byte)value;
    }

    public uint Attributes { get; set; }

    public DateTimeOffset? LastWriteTime
    {
        get => _lastWriteTimeTicks is NoTime ? null : new DateTimeOffset(_lastWriteTimeTicks, TimeSpan.FromMinutes(_lastWriteTimeOffsetMinutes));
        set
        {
            _lastWriteTimeTicks = value?.Ticks ?? NoTime;
            _lastWriteTimeOffsetMinutes = (short)(value?.TotalOffsetMinutes ?? 0);
        }
    }

    public DateTimeOffset? CreationTime
    {
        get => _optional?.CreationTime;
        set => SetOptional(value, static (fields, value) => fields.CreationTime = value);
    }

    public DateTimeOffset? LastAccessTime
    {
        get => _optional?.LastAccessTime;
        set => SetOptional(value, static (fields, value) => fields.LastAccessTime = value);
    }

    public uint? Crc32
    {
        get => HasFlag(Flags.Crc32) ? _crc32 : null;
        set
        {
            SetFlag(Flags.Crc32, value is not null);
            _crc32 = value.GetValueOrDefault();
        }
    }

    public byte[]? Blake2
    {
        get => _optional?.Blake2;
        set => SetOptional(value, static (fields, value) => fields.Blake2 = value);
    }

    /// <summary>Gets or sets the version of the compression: the UNP_VER of RAR 1.5-4.x (15, 20, 26, 29, 36), 50 or 70 for RAR5.</summary>
    public int UnpackVersion
    {
        get => _unpackVersion;
        set => _unpackVersion = (short)value;
    }

    public int Method
    {
        get => _method;
        set => _method = (byte)value;
    }

    public long DictionarySize { get; set; }

    public bool IsEncrypted
    {
        get => HasFlag(Flags.Encrypted);
        set => SetFlag(Flags.Encrypted, value);
    }

    public RarEncryption? Encryption
    {
        get => _optional?.Encryption;
        set => SetOptional(value, static (fields, value) => fields.Encryption = value);
    }

    public RarRedirectionType RedirectionType
    {
        get => _optional?.RedirectionType ?? RarRedirectionType.None;
        set => (_optional ??= new()).RedirectionType = value;
    }

    public string? RedirectionTarget
    {
        get => _optional?.RedirectionTarget;
        set => SetOptional(value, static (fields, value) => fields.RedirectionTarget = value);
    }

    /// <summary>Gets or sets the version number of the file (-ver), or 0.</summary>
    public long FileVersion
    {
        get => _optional?.FileVersion ?? 0;
        set => (_optional ??= new()).FileVersion = value;
    }

    private bool HasFlag(Flags flag) => (_flags & flag) != Flags.None;

    private void SetFlag(Flags flag, bool value) => _flags = value ? _flags | flag : _flags & ~flag;

    private void SetOptional<T>(T value, Action<OptionalFields, T> set)
    {
        if (value is null && _optional is null)
            return;

        set(_optional ??= new(), value);
    }

    private sealed class OptionalFields
    {
        public DateTimeOffset? CreationTime { get; set; }

        public DateTimeOffset? LastAccessTime { get; set; }

        public byte[]? Blake2 { get; set; }

        public RarEncryption? Encryption { get; set; }

        public RarRedirectionType RedirectionType { get; set; }

        public string? RedirectionTarget { get; set; }

        public long FileVersion { get; set; }
    }
}
