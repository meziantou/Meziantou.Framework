namespace Meziantou.Framework.Compression.Internals.Rar;

internal enum RarHeaderKind : byte
{
    Main,
    File,
    Service,
    End,
    Other,
}
