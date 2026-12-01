using System;
using System.Collections.Generic;
using System.Globalization;
using Meziantou.Framework.Toml.Nodes;
using Meziantou.Framework.Toml.Text;

namespace Meziantou.Framework.Toml.Serialization.Converters;

internal sealed class TomlUInt128Converter : TomlConverter<UInt128>
{
    public static TomlUInt128Converter Instance { get; } = new();

    public override UInt128 Read(TomlReader reader)
    {
        if (reader.TokenType != TomlTokenType.Integer)
        {
            throw reader.CreateException($"Expected {TomlTokenType.Integer} token but was {reader.TokenType}.");
        }

        var raw = reader.GetInt64();
        if (raw < 0)
        {
            throw reader.CreateException($"TOML integer value {raw} is out of range.");
        }

        reader.Read();
        return unchecked((ulong)raw);
    }

    public override void Write(TomlWriter writer, UInt128 value) => writer.WriteIntegerValue(ToInt64(value));

    internal static long ToInt64(UInt128 value)
    {
        if (value > (UInt128)long.MaxValue)
        {
            throw new TomlException($"TOML integers are limited to signed 64-bit. Value {value} cannot be written.");
        }

        return unchecked((long)(ulong)value);
    }
}
