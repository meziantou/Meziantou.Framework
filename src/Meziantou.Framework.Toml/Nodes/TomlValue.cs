using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Meziantou.Framework.Toml.Helpers;
using Meziantou.Framework.Toml.Serialization.Internal;

namespace Meziantou.Framework.Toml.Nodes;

/// <summary>
/// A mutable TOML value: a string, a number, a boolean, or a date or a time.
/// </summary>
/// <remarks>
/// A value keeps the .NET type it is created from, such as <see cref="int"/> or <see cref="float"/>, and
/// <see cref="GetValue{T}"/> converts it to another compatible type. Values are equal when they are the same TOML value.
/// </remarks>
public abstract class TomlValue : TomlNode, IEquatable<TomlValue>
{
    private protected TomlValue()
    {
    }

    /// <summary>Gets the value as it is stored.</summary>
    public abstract object Value { get; }

    // Whether the value is a type the writer writes without a converter
    internal abstract bool IsTomlPrimitive { get; }

    /// <summary>Creates a string value.</summary>
    public static TomlValue Create(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new TomlValue<string>(value);
    }

    /// <summary>Creates a boolean value.</summary>
    public static TomlValue Create(bool value) => new TomlValue<bool>(value);

    /// <summary>Creates an integer value.</summary>
    public static TomlValue Create(int value) => new TomlValue<int>(value);

    /// <summary>Creates an integer value.</summary>
    public static TomlValue Create(long value) => new TomlValue<long>(value);

    /// <summary>Creates a float value.</summary>
    public static TomlValue Create(double value) => new TomlValue<double>(value);

    /// <summary>Creates a float value, written with the shortest text that reads back as the same <see cref="float"/>.</summary>
    public static TomlValue Create(float value) => new TomlValue<float>(value);

    /// <summary>Creates a float value, written with all the digits of the <see cref="decimal"/>.</summary>
    public static TomlValue Create(decimal value) => new TomlValue<decimal>(value);

    /// <summary>Creates a date or time value.</summary>
    public static TomlValue Create(TomlDateTime value) => new TomlValue<TomlDateTime>(value);

    /// <summary>Creates a date-time value: an offset date-time for a UTC or local <see cref="DateTime"/>, and a local date-time otherwise.</summary>
    public static TomlValue Create(DateTime value) => new TomlValue<DateTime>(value);

    /// <summary>Creates an offset date-time value.</summary>
    public static TomlValue Create(DateTimeOffset value) => new TomlValue<DateTimeOffset>(value);

    /// <summary>Creates a local date value.</summary>
    public static TomlValue Create(DateOnly value) => new TomlValue<DateOnly>(value);

    /// <summary>Creates a local time value.</summary>
    public static TomlValue Create(TimeOnly value) => new TomlValue<TimeOnly>(value);

    /// <summary>Creates a value of any type, which <see cref="TomlSerializer"/> writes with its converter, such as a <see cref="Guid"/> or an enum.</summary>
    /// <remarks>
    /// <see cref="TomlNode.WriteTo"/> and <see cref="TomlNode.ToTomlString"/> do not use converters: they write the values of the
    /// built-in scalar types, and throw a <see cref="TomlException"/> for the other types, such as an enum with a
    /// <see cref="Serialization.TomlConverterAttribute"/>.
    /// </remarks>
    public static TomlValue Create<T>(T value)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(value);
        return new TomlValue<T>(value);
    }

    // A value of one of the supported types, such as one read from a model
    internal static TomlValue CreateFromObject(object value)
    {
        return value switch
        {
            string s => Create(s),
            bool b => Create(b),
            int i => Create(i),
            long l => Create(l),
            double d => Create(d),
            float f => Create(f),
            decimal m => Create(m),
            TomlDateTime dt => Create(dt),
            DateTime dt => Create(dt),
            DateTimeOffset dto => Create(dto),
            DateOnly date => Create(date),
            TimeOnly time => Create(time),
            sbyte i8 => new TomlValue<sbyte>(i8),
            byte u8 => new TomlValue<byte>(u8),
            short i16 => new TomlValue<short>(i16),
            ushort u16 => new TomlValue<ushort>(u16),
            uint u32 => new TomlValue<uint>(u32),
            ulong u64 => new TomlValue<ulong>(u64),
            TomlFloatLiteral literal => new TomlValue<TomlFloatLiteral>(literal),
            _ => throw new ArgumentException($"The type '{value.GetType().FullName}' is not a TOML value.", nameof(value)),
        };
    }

    /// <summary>Gets the value converted to <typeparamref name="T"/>.</summary>
    /// <exception cref="InvalidOperationException">The value cannot be converted to <typeparamref name="T"/>.</exception>
    public new T GetValue<T>()
    {
        if (TryGetValue<T>(out var value))
        {
            return value;
        }

        throw new InvalidOperationException($"The value of type '{Value.GetType().Name}' cannot be converted to '{typeof(T).Name}'.");
    }

    /// <summary>Gets the value converted to <typeparamref name="T"/>.</summary>
    public bool TryGetValue<T>([MaybeNullWhen(false)] out T value)
    {
        if (Value is T typed)
        {
            value = typed;
            return true;
        }

        if (TomlValueConverter.TryConvert(Value, typeof(T), out var converted))
        {
            value = (T)converted;
            return true;
        }

        value = default;
        return false;
    }

    /// <inheritdoc />
    public override TomlValueKind GetValueKind() => Value switch
    {
        string => TomlValueKind.String,
        bool => TomlValueKind.Boolean,
        double or float or decimal or TomlFloatLiteral => TomlValueKind.Float,
        TomlDateTime dateTime => dateTime.Kind switch
        {
            TomlDateTimeKind.LocalDateTime => TomlValueKind.LocalDateTime,
            TomlDateTimeKind.LocalDate => TomlValueKind.LocalDate,
            TomlDateTimeKind.LocalTime => TomlValueKind.LocalTime,
            _ => TomlValueKind.OffsetDateTime,
        },
        DateTime dateTime => dateTime.Kind == DateTimeKind.Unspecified ? TomlValueKind.LocalDateTime : TomlValueKind.OffsetDateTime,
        DateTimeOffset => TomlValueKind.OffsetDateTime,
        DateOnly => TomlValueKind.LocalDate,
        TimeOnly => TomlValueKind.LocalTime,
        sbyte or byte or short or ushort or int or uint or long or ulong => TomlValueKind.Integer,
        _ => TomlValueKind.Undefined,
    };

    /// <inheritdoc />
    public bool Equals([NotNullWhen(true)] TomlValue? other) => other is not null && TomlValueConverter.ValueEquals(Value, other.Value);

    /// <inheritdoc />
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is TomlValue other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => TomlValueConverter.GetValueHashCode(Value);

    /// <summary>Compares two values.</summary>
    public static bool operator ==(TomlValue? left, TomlValue? right) => left is null ? right is null : left.Equals(right);

    /// <summary>Compares two values.</summary>
    public static bool operator !=(TomlValue? left, TomlValue? right) => !(left == right);

    private protected override bool DeepEqualsCore(TomlNode other) => other is TomlValue value && Equals(value);

    /// <inheritdoc />
    public override void WriteTo(Utf8TomlWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        TomlNodeWriter.Write(writer, this);
    }

    /// <summary>Gets the text of a string value, or the TOML text of the other values.</summary>
    public override string ToString() => Value is string text ? text : ToTomlString();
}

internal sealed class TomlValue<T> : TomlValue
    where T : notnull
{
    public TomlValue(T value)
    {
        TypedValue = value;
    }

    public T TypedValue { get; private set; }

    // Sets the value of a node of the pool of the serializer. A default value releases the previous one.
    internal void SetForReuse(T value)
    {
        TypedValue = value;
        ClearParent();
    }

    public override object Value => TypedValue;

    internal override bool IsTomlPrimitive =>
        typeof(T) == typeof(string) || typeof(T) == typeof(long) || typeof(T) == typeof(int) || typeof(T) == typeof(double) || typeof(T) == typeof(bool) ||
        typeof(T) == typeof(TomlDateTime) || typeof(T) == typeof(float) || typeof(T) == typeof(decimal) || typeof(T) == typeof(TomlFloatLiteral) ||
        typeof(T) == typeof(sbyte) || typeof(T) == typeof(byte) || typeof(T) == typeof(short) || typeof(T) == typeof(ushort) || typeof(T) == typeof(uint) || typeof(T) == typeof(ulong) ||
        typeof(T) == typeof(DateTime) || typeof(T) == typeof(DateTimeOffset) || typeof(T) == typeof(DateOnly) || typeof(T) == typeof(TimeOnly);

    public override TomlNode DeepClone() => new TomlValue<T>(TypedValue);
}
