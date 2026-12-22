using System.Runtime.InteropServices;

namespace Meziantou.Framework.Toml.Serialization.Internal;

// The key of a polymorphic table that contains the name of its type
[StructLayout(LayoutKind.Auto)]
internal readonly record struct TomlDiscriminator(string Value, TomlReaderState State, TomlPropertyMetadata? Metadata)
{
    // A document has each key once, even when the last value of a duplicate key wins, so the first one found is the only one
    public static bool TryRead(TomlCapturedValue table, string propertyName, out TomlDiscriminator discriminator)
    {
        var reader = TomlReader.Create(table);
        reader.Read(); // The first property or the end of the table
        while (reader.TokenType == TomlTokenType.PropertyName)
        {
            if (!reader.PropertyNameEquals(propertyName))
            {
                reader.Read();
                reader.Skip();
                continue;
            }

            var captureMetadata = table.Options.MetadataStore is not null;
            var nameSpan = captureMetadata ? reader.CurrentSpan : null;
            var leadingTrivia = captureMetadata ? reader.CurrentLeadingTrivia : null;
            reader.Read();
            if (reader.TokenType != TomlTokenType.String)
            {
                throw reader.CreateException($"Discriminator key '{propertyName}' must be a string.");
            }

            var metadata = captureMetadata ? TomlPropertyMetadataCapture.Create(nameSpan, leadingTrivia, reader.CurrentTrailingTrivia, TomlPropertyMetadataCapture.GetDisplayKind(reader)) : null;
            discriminator = new TomlDiscriminator(reader.GetString(), reader.CurrentState, metadata);
            return true;
        }

        discriminator = default;
        return false;
    }
}
