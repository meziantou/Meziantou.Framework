#pragma warning disable RS0030 // Do not use banned APIs
#pragma warning disable IDE0250 // Make struct readonly
#pragma warning disable MA0182 // Unused internal type
using System.ComponentModel;
using System.Net;
using System.Numerics;
using System.Reflection;
using System.Text;
using Meziantou.Framework.Annotations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.Extensions.Configuration;
using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;
using Newtonsoft.Json;

// Validate the assembly-level configuration is applied to all the types of the assembly
[assembly: StronglyTypedIdDefaults(AddCodeGeneratedAttribute = false)]

namespace Meziantou.Framework.StronglyTypedId.GeneratorTests;

public sealed partial class StronglyTypedIdTests
{
    static StronglyTypedIdTests()
    {
        BsonSerializer.RegisterSerializer(new GuidSerializer(GuidRepresentation.Standard));
    }

    [Fact]
    public void ReadmeExample_Format()
    {
        #region StronglyTypedId_Format
        var id = ProjectId.FromInt32(42);
        Assert.Equal("ProjectId { Value = 42 }", $"{id}");
        Assert.Equal("00042", $"{id:D5}");
        #endregion
    }

    [Fact]
    public void ReadmeExample_GuidVersion7()
    {
        #region StronglyTypedId_GuidVersion7Usage
        var id = InvoiceId.New(); // Uses Guid.CreateVersion7()
        Assert.Equal(7, id.Value.Version);
        #endregion
    }

    [Fact]
    public void ReadmeExample_GuidNone()
    {
        Assert.Null(typeof(ExternalId).GetMethod("New"));
    }

    [Fact]
    public void ReadmeExample_Comparable()
    {
        #region StronglyTypedId_ComparableUsage
        var low = Priority.FromInt32(1);
        var high = Priority.FromInt32(2);

        // IComparable<Priority> and the comparison operators are generated
        Assert.True(low < high);
        Assert.True(high >= low);
        Assert.Equal(-1, low.CompareTo(high));
        #endregion
    }

    [Fact]
    public void ReadmeExample_Interfaces()
    {
        #region StronglyTypedId_Interfaces
        // The generated type implements IStronglyTypedId and IStronglyTypedId<int>
        var userId = UserId.FromInt32(42);

        // Access via interface
        IStronglyTypedId stronglyTypedId = userId;
        Assert.Equal("42", stronglyTypedId.ValueAsString);
        Assert.Equal(typeof(int), stronglyTypedId.UnderlyingType);

        // Access via generic interface
        Assert.Equal(42, GetValue(userId));

        static T GetValue<T>(IStronglyTypedId<T> id) => id.Value;
        #endregion
    }

    [Fact]
    public void Docs_Usage()
    {
        #region StronglyTypedId_Usage
        var id = ProjectId.FromInt32(42);
        Assert.Equal(42, id.Value);
        Assert.Equal("42", id.ValueAsString);
        Assert.Equal("ProjectId { Value = 42 }", id.ToString());

        // Two ids are equal when their values are equal
        Assert.Equal(ProjectId.FromInt32(42), id);

        Assert.Equal(id, ProjectId.Parse("42"));
        Assert.True(ProjectId.TryParse("42", out var parsed));
        Assert.Equal(id, parsed);
        Assert.False(ProjectId.TryParse("abc", out _));
        #endregion
    }

    [Fact]
    public void Docs_DeclarationKinds()
    {
        #region StronglyTypedId_DeclarationKindsUsage
        var sku = Sku.FromString("ABC-123");
        Assert.Equal("ABC-123", sku.Value);

        var trackingNumber = TrackingNumber.FromInt64(1234567890);
        Assert.Equal(1234567890L, trackingNumber.Value);
        #endregion
    }

    [Fact]
    public void Docs_Validation()
    {
        #region StronglyTypedId_ValidationUsage
        Assert.Equal(42, OrderNumber.FromInt32(42).Value);
        Assert.Throws<ArgumentOutOfRangeException>("value", () => OrderNumber.FromInt32(0));

        // TryParse returns false when the constructor throws, and Parse throws a FormatException
        Assert.False(OrderNumber.TryParse("0", out _));
        Assert.Throws<FormatException>(() => OrderNumber.Parse("0"));

        // The default value of a struct does not call the constructor
        Assert.Equal(0, default(OrderNumber).Value);
        #endregion
    }

    [Fact]
    public void Docs_ToStringAsValue()
    {
        #region StronglyTypedId_ToStringAsValueUsage
        var number = InvoiceNumber.FromInt32(1042);
        Assert.Equal("1042", number.ToString());
        Assert.Equal("Invoice 1042", $"Invoice {number}");
        #endregion
    }

    [Fact]
    public void Docs_StringComparison()
    {
        #region StronglyTypedId_StringComparisonUsage
        var code = CountryCode.FromString("fr");
        Assert.Equal(CountryCode.FromString("FR"), code);
        Assert.Equal(CountryCode.FromString("FR").GetHashCode(), code.GetHashCode());

        // The value is kept as it was created
        Assert.Equal("fr", code.Value);
        #endregion
    }

    [Fact]
    public void Docs_DisableConverters()
    {
        Assert.Null(typeof(TagId).GetCustomAttribute<Newtonsoft.Json.JsonConverterAttribute>());
        Assert.Null(typeof(TagId).GetCustomAttribute<MongoDB.Bson.Serialization.Attributes.BsonSerializerAttribute>());
        Assert.Null(typeof(TagId).GetCustomAttribute<Meziantou.Framework.Toml.Serialization.TomlConverterAttribute>());
        Assert.NotNull(typeof(TagId).GetCustomAttribute<Meziantou.Framework.Yaml.Serialization.YamlConverterAttribute>());
        Assert.NotNull(typeof(TagId).GetCustomAttribute<System.Text.Json.Serialization.JsonConverterAttribute>());
        Assert.NotNull(typeof(TagId).GetCustomAttribute<TypeConverterAttribute>());
    }

    [Fact]
    public void Docs_SystemTextJson()
    {
        #region StronglyTypedId_SystemTextJson
        var line = new OrderLine(ProductId.FromGuid(new Guid("0f8fad5b-d9cb-469f-a165-70867728950e")), ProjectId.FromInt32(42), Quantity: 3);

        var json = System.Text.Json.JsonSerializer.Serialize(line);
        Assert.Equal("""{"ProductId":"0f8fad5b-d9cb-469f-a165-70867728950e","ProjectId":42,"Quantity":3}""", json);

        var deserialized = System.Text.Json.JsonSerializer.Deserialize<OrderLine>(json);
        Assert.Equal(line, deserialized);
        #endregion
    }

    [Fact]
    public void Docs_SystemTextJsonDictionaryKey()
    {
        #region StronglyTypedId_SystemTextJsonDictionaryKey
        var budgets = new Dictionary<ProjectId, decimal> { [ProjectId.FromInt32(42)] = 1500m };

        var json = System.Text.Json.JsonSerializer.Serialize(budgets);
        Assert.Equal("""{"42":1500}""", json);

        var deserialized = System.Text.Json.JsonSerializer.Deserialize<Dictionary<ProjectId, decimal>>(json);
        Assert.Equal(1500m, deserialized![ProjectId.FromInt32(42)]);
        #endregion
    }

    [Fact]
    public void Docs_SystemTextJsonSourceGeneration()
    {
        #region StronglyTypedId_SystemTextJsonSourceGeneration
        // The generated converters are public: register them in the options of the context
        var options = new System.Text.Json.JsonSerializerOptions
        {
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            Converters = { new ProductId.ProductIdJsonConverter(), new ProjectId.ProjectIdJsonConverter() },
        };
        var context = new OrderJsonContext(options);

        var line = new OrderLine(ProductId.FromGuid(new Guid("0f8fad5b-d9cb-469f-a165-70867728950e")), ProjectId.FromInt32(42), Quantity: 3);
        var json = System.Text.Json.JsonSerializer.Serialize(line, context.OrderLine);
        Assert.Equal("""{"ProductId":"0f8fad5b-d9cb-469f-a165-70867728950e","ProjectId":42,"Quantity":3}""", json);

        var deserialized = System.Text.Json.JsonSerializer.Deserialize(json, context.OrderLine);
        Assert.Equal(line, deserialized);
        #endregion
    }

    [Fact]
    public void Docs_ConvertersArePublic()
    {
        Assert.True(typeof(ShipmentId.ShipmentIdJsonConverter).IsNestedPublic);
        Assert.True(typeof(ShipmentId.ShipmentIdNewtonsoftJsonConverter).IsNestedPublic);
        Assert.True(typeof(ShipmentId.ShipmentIdTypeConverter).IsNestedPublic);
        Assert.True(typeof(ShipmentId.ShipmentIdBsonConverter).IsNestedPublic);
        Assert.True(typeof(ShipmentId.ShipmentIdYamlConverter).IsNestedPublic);
        Assert.True(typeof(ShipmentId.ShipmentIdTomlConverter).IsNestedPublic);
    }

    [Fact]
    public void Docs_ConverterAccessibility()
    {
        Assert.True(typeof(WarehouseId.WarehouseIdJsonConverter).IsNestedAssembly);
        Assert.True(typeof(WarehouseId.WarehouseIdTypeConverter).IsNestedPublic);
        Assert.Equal("7", System.Text.Json.JsonSerializer.Serialize(WarehouseId.FromInt32(7)));
    }

    [Fact]
    public void Docs_SystemTextJsonObjectForm()
    {
        #region StronglyTypedId_SystemTextJsonObjectForm
        // An object with a "Value" property is also accepted; the other properties are ignored
        var id = System.Text.Json.JsonSerializer.Deserialize<ProjectId>("""{"Value":42,"Name":"Documentation"}""");
        Assert.Equal(ProjectId.FromInt32(42), id);
        #endregion
    }

    [Fact]
    public void Docs_Yaml()
    {
        #region StronglyTypedId_Yaml
        var line = new OrderLine(ProductId.FromGuid(new Guid("0f8fad5b-d9cb-469f-a165-70867728950e")), ProjectId.FromInt32(42), Quantity: 3);

        var yaml = Meziantou.Framework.Yaml.YamlSerializer.Serialize(line);
        Assert.Equal("""
            ProductId: 0f8fad5b-d9cb-469f-a165-70867728950e
            ProjectId: 42
            Quantity: 3

            """, yaml);

        var deserialized = Meziantou.Framework.Yaml.YamlSerializer.Deserialize<OrderLine>(yaml);
        Assert.Equal(line, deserialized);
        #endregion
    }

    [Fact]
    public void Docs_YamlDictionaryKey()
    {
        #region StronglyTypedId_YamlDictionaryKey
        var budgets = new Dictionary<ProjectId, decimal> { [ProjectId.FromInt32(42)] = 1500m };

        var yaml = Meziantou.Framework.Yaml.YamlSerializer.Serialize(budgets);
        Assert.Equal("""
            42: 1500

            """, yaml);

        var deserialized = Meziantou.Framework.Yaml.YamlSerializer.Deserialize<Dictionary<ProjectId, decimal>>(yaml);
        Assert.Equal(1500m, deserialized![ProjectId.FromInt32(42)]);
        #endregion
    }

    [Fact]
    public void Yaml_StringIdDictionaryKeyThatLooksLikeANumber()
    {
        var value = new Dictionary<IdString, int> { [IdString.FromString("42")] = 1 };
        var yaml = Meziantou.Framework.Yaml.YamlSerializer.Serialize(value);
        Assert.Equal(1, Meziantou.Framework.Yaml.YamlSerializer.Deserialize<Dictionary<IdString, int>>(yaml)![IdString.FromString("42")]);
    }

    [Fact]
    public void Docs_YamlSourceGeneration()
    {
        #region StronglyTypedId_YamlSourceGeneration
        // The generated converters are public: register them in the options of the context
        var options = new Meziantou.Framework.Yaml.YamlSerializerOptions
        {
            Converters = [new ProductId.ProductIdYamlConverter(), new ProjectId.ProjectIdYamlConverter()],
        };
        var context = new OrderYamlContext(options);

        var line = new OrderLine(ProductId.FromGuid(new Guid("0f8fad5b-d9cb-469f-a165-70867728950e")), ProjectId.FromInt32(42), Quantity: 3);
        var yaml = Meziantou.Framework.Yaml.YamlSerializer.Serialize(line, context.StronglyTypedIdTestsOrderLine);
        Assert.Equal("""
            ProductId: 0f8fad5b-d9cb-469f-a165-70867728950e
            ProjectId: 42
            Quantity: 3

            """, yaml);

        var deserialized = Meziantou.Framework.Yaml.YamlSerializer.Deserialize(yaml, context.StronglyTypedIdTestsOrderLine);
        Assert.Equal(line, deserialized);
        #endregion
    }

    [Fact]
    public void Docs_Toml()
    {
        #region StronglyTypedId_Toml
        var line = new OrderLine(ProductId.FromGuid(new Guid("0f8fad5b-d9cb-469f-a165-70867728950e")), ProjectId.FromInt32(42), Quantity: 3);

        var toml = Meziantou.Framework.Toml.TomlSerializer.Serialize(line);
        Assert.Equal("""
            ProductId = "0f8fad5b-d9cb-469f-a165-70867728950e"
            ProjectId = 42
            Quantity = 3

            """, toml);

        var deserialized = Meziantou.Framework.Toml.TomlSerializer.Deserialize<OrderLine>(toml);
        Assert.Equal(line, deserialized);
        #endregion
    }

    [Fact]
    public void Docs_TomlSourceGeneration()
    {
        #region StronglyTypedId_TomlSourceGeneration
        // The generated converters are public: register them in options that use the context
        var options = new Meziantou.Framework.Toml.TomlSerializerOptions
        {
            TypeInfoResolver = OrderTomlContext.Default,
            Converters = [new ProductId.ProductIdTomlConverter(), new ProjectId.ProjectIdTomlConverter()],
        };
        var typeInfo = (Meziantou.Framework.Toml.TomlTypeInfo<OrderLine>)options.TypeInfoResolver.GetTypeInfo(typeof(OrderLine), options)!;

        var line = new OrderLine(ProductId.FromGuid(new Guid("0f8fad5b-d9cb-469f-a165-70867728950e")), ProjectId.FromInt32(42), Quantity: 3);
        var toml = Meziantou.Framework.Toml.TomlSerializer.Serialize(line, typeInfo);
        Assert.Equal("""
            ProductId = "0f8fad5b-d9cb-469f-a165-70867728950e"
            ProjectId = 42
            Quantity = 3

            """, toml);

        var deserialized = Meziantou.Framework.Toml.TomlSerializer.Deserialize(toml, typeInfo);
        Assert.Equal(line, deserialized);
        #endregion
    }

    [Fact]
    public void Yaml_NullClassId()
    {
        Assert.Equal("null\n", Meziantou.Framework.Yaml.YamlSerializer.Serialize<IdClassInt32?>(null));
        Assert.Null(Meziantou.Framework.Yaml.YamlSerializer.Deserialize<IdClassInt32>("null"));
        Assert.Null(Meziantou.Framework.Yaml.YamlSerializer.Deserialize<IdClassString>("~"));
    }

    [Fact]
    public void Yaml_NullableStructId()
    {
        Assert.Equal("null\n", Meziantou.Framework.Yaml.YamlSerializer.Serialize<IdInt32?>(null));
        Assert.Null(Meziantou.Framework.Yaml.YamlSerializer.Deserialize<IdInt32?>("null"));
        Assert.Equal(IdInt32.FromInt32(42), Meziantou.Framework.Yaml.YamlSerializer.Deserialize<IdInt32?>("42"));
    }

    [Fact]
    public void Yaml_StringIdThatLooksLikeANumber()
    {
        var yaml = Meziantou.Framework.Yaml.YamlSerializer.Serialize(IdString.FromString("42"));
        Assert.Equal(IdString.FromString("42"), Meziantou.Framework.Yaml.YamlSerializer.Deserialize<IdString>(yaml));
    }

    [Fact]
    public void Yaml_InvalidValue()
    {
        Assert.Throws<Meziantou.Framework.Yaml.YamlException>(() => Meziantou.Framework.Yaml.YamlSerializer.Deserialize<IdInt32>("abc"));
    }

    [Fact]
    public void Yaml_UsesTheConverterOfTheUnderlyingTypeFromTheOptions()
    {
        var options = new Meziantou.Framework.Yaml.YamlSerializerOptions { Converters = [new HexInt32YamlConverter()] };

        var yaml = Meziantou.Framework.Yaml.YamlSerializer.Serialize(IdInt32.FromInt32(255), options);
        Assert.Equal("0xFF\n", yaml);
        Assert.Equal(IdInt32.FromInt32(255), Meziantou.Framework.Yaml.YamlSerializer.Deserialize<IdInt32>(yaml, options));
    }

    [Fact]
    public void Toml_NullClassId()
    {
        // TOML has no null value: the serializer omits the property
        var toml = Meziantou.Framework.Toml.TomlSerializer.Serialize(new TomlIdContainer { ClassId = null });
        Assert.DoesNotContain("ClassId =", toml, StringComparison.Ordinal);

        Assert.Throws<Meziantou.Framework.Toml.TomlException>(() => new IdClassInt32.IdClassInt32TomlConverter().Write(new Meziantou.Framework.Toml.Serialization.TomlWriter(TextWriter.Null), null!));
    }

    [Fact]
    public void Toml_NullStringValue()
    {
        Assert.Throws<Meziantou.Framework.Toml.TomlException>(() => Meziantou.Framework.Toml.TomlSerializer.Serialize(new TomlIdContainer { StringId = IdString.FromString(null!) }));
    }

    [Fact]
    public void Toml_LargeIntegersAreWrittenAsStrings()
    {
        var value = new TomlIdContainer { UInt64 = IdUInt64.FromUInt64(ulong.MaxValue), Int128 = IdInt128.FromInt128(Int128.MinValue) };
        var toml = Meziantou.Framework.Toml.TomlSerializer.Serialize(value);
        Assert.Contains("UInt64 = \"18446744073709551615\"", toml, StringComparison.Ordinal);
        Assert.Contains("Int128 = \"-170141183460469231731687303715884105728\"", toml, StringComparison.Ordinal);

        var deserialized = Meziantou.Framework.Toml.TomlSerializer.Deserialize<TomlIdContainer>(toml)!;
        Assert.Equal(value.UInt64, deserialized.UInt64);
        Assert.Equal(value.Int128, deserialized.Int128);

        // Values that fit in a TOML integer are written as integers
        toml = Meziantou.Framework.Toml.TomlSerializer.Serialize(new TomlIdContainer { UInt64 = IdUInt64.FromUInt64(42), Int128 = IdInt128.FromInt128(-42) });
        Assert.Contains("UInt64 = 42", toml, StringComparison.Ordinal);
        Assert.Contains("Int128 = -42", toml, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Int16 = 32768")]
    [InlineData("UInt64 = -1")]
    [InlineData("UInt64 = \"abc\"")]
    [InlineData("Guid = \"abc\"")]
    [InlineData("Guid = 42")]
    [InlineData("DateTimeOffset = 2024-01-02T03:04:05")]
    [InlineData("DateTime = 03:04:05")]
    public void Toml_InvalidValue(string toml)
    {
        Assert.Throws<Meziantou.Framework.Toml.TomlException>(() => Meziantou.Framework.Toml.TomlSerializer.Deserialize<TomlIdContainer>(toml));
    }

    [Fact]
    public void Toml_DateTimeKinds()
    {
        var utc = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc).AddTicks(1234500);
        var unspecified = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Unspecified);
        var toml = Meziantou.Framework.Toml.TomlSerializer.Serialize(new TomlIdContainer { DateTime = IdDateTime.FromDateTime(utc), LocalDateTime = IdDateTime.FromDateTime(unspecified), DateTimeOffset = IdDateTimeOffset.FromDateTimeOffset(new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.FromHours(2))) });
        Assert.Contains("DateTime = 2024-01-02T03:04:05.12345Z", toml, StringComparison.Ordinal);
        Assert.Contains("LocalDateTime = 2024-01-02T03:04:05\n", toml, StringComparison.Ordinal);
        Assert.Contains("DateTimeOffset = 2024-01-02T03:04:05+02:00", toml, StringComparison.Ordinal);

        var deserialized = Meziantou.Framework.Toml.TomlSerializer.Deserialize<TomlIdContainer>(toml)!;
        Assert.Equal(DateTimeKind.Utc, deserialized.DateTime.Value.Kind);
        Assert.Equal(utc, deserialized.DateTime.Value);
        Assert.Equal(DateTimeKind.Unspecified, deserialized.LocalDateTime.Value.Kind);
        Assert.Equal(unspecified, deserialized.LocalDateTime.Value);
        Assert.Equal(new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.FromHours(2)), deserialized.DateTimeOffset.Value);
    }

    [Fact]
    public void Toml_DateTimeOutOfTheLocalRange_Throws()
    {
        // The local time of an instant near DateTime.MinValue or MaxValue is out of range in some time zones. There is
        // nothing to check in a time zone whose offset is zero at both ends.
        var minOffset = TimeZoneInfo.Local.GetUtcOffset(DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc));
        if (minOffset < TimeSpan.Zero)
        {
            Assert.Throws<Meziantou.Framework.Toml.TomlException>(() => Meziantou.Framework.Toml.TomlSerializer.Deserialize<TomlIdContainer>("DateTime = 0001-01-01T00:00:00+00:00"));
        }

        var maxOffset = TimeZoneInfo.Local.GetUtcOffset(DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc));
        if (maxOffset > TimeSpan.Zero)
        {
            Assert.Throws<Meziantou.Framework.Toml.TomlException>(() => Meziantou.Framework.Toml.TomlSerializer.Deserialize<TomlIdContainer>("DateTime = 9999-12-31T23:59:59+00:00"));
        }

        var localMax = DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Local);
        if (TimeZoneInfo.Local.GetUtcOffset(localMax) < TimeSpan.Zero)
        {
            Assert.Throws<Meziantou.Framework.Toml.TomlException>(() => Meziantou.Framework.Toml.TomlSerializer.Serialize(new TomlIdContainer { DateTime = IdDateTime.FromDateTime(localMax) }));
        }

        var localMin = DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Local);
        if (TimeZoneInfo.Local.GetUtcOffset(localMin) > TimeSpan.Zero)
        {
            Assert.Throws<Meziantou.Framework.Toml.TomlException>(() => Meziantou.Framework.Toml.TomlSerializer.Serialize(new TomlIdContainer { DateTime = IdDateTime.FromDateTime(localMin) }));
        }
    }

    [Fact]
    public void Toml_LocalDateTime_RoundTrips()
    {
        var local = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Local);
        var toml = Meziantou.Framework.Toml.TomlSerializer.Serialize(new TomlIdContainer { DateTime = IdDateTime.FromDateTime(local) });
        var deserialized = Meziantou.Framework.Toml.TomlSerializer.Deserialize<TomlIdContainer>(toml)!;
        Assert.Equal(DateTimeKind.Local, deserialized.DateTime.Value.Kind);
        Assert.Equal(local, deserialized.DateTime.Value);
    }

    [Fact]
    public void Toml_DecimalKeepsItsDigits()
    {
        var value = new TomlIdContainer { Decimal = IdDecimal.FromDecimal(0.1234567890123456789012345678m) };
        var toml = Meziantou.Framework.Toml.TomlSerializer.Serialize(value);
        Assert.Equal(value.Decimal, Meziantou.Framework.Toml.TomlSerializer.Deserialize<TomlIdContainer>(toml)!.Decimal);
    }

    [Fact]
    public void Docs_SystemTextJsonInvalidValue()
    {
        #region StronglyTypedId_SystemTextJsonInvalidValue
        var exception = Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize<ProjectId[]>("""[1,"abc"]"""));
        Assert.Equal("$[1]", exception.Path);
        #endregion
    }

    [Fact]
    public void Docs_NewtonsoftJsonStringSettings()
    {
        #region StronglyTypedId_NewtonsoftJsonStringSettings
        var json = "\"2024-01-02T03:04:05\"";

        // By default, Newtonsoft.Json converts the strings that look like dates before the converter reads them
        Assert.Throws<Newtonsoft.Json.JsonSerializationException>(() => Newtonsoft.Json.JsonConvert.DeserializeObject<Sku>(json));

        var settings = new Newtonsoft.Json.JsonSerializerSettings { DateParseHandling = Newtonsoft.Json.DateParseHandling.None };
        var sku = Newtonsoft.Json.JsonConvert.DeserializeObject<Sku>(json, settings);
        Assert.Equal("2024-01-02T03:04:05", sku!.Value);
        #endregion
    }

    [Fact]
    public void Docs_NewtonsoftJson()
    {
        #region StronglyTypedId_NewtonsoftJson
        var line = new OrderLine(ProductId.FromGuid(new Guid("0f8fad5b-d9cb-469f-a165-70867728950e")), ProjectId.FromInt32(42), Quantity: 3);

        var json = Newtonsoft.Json.JsonConvert.SerializeObject(line);
        Assert.Equal("""{"ProductId":"0f8fad5b-d9cb-469f-a165-70867728950e","ProjectId":42,"Quantity":3}""", json);

        var deserialized = Newtonsoft.Json.JsonConvert.DeserializeObject<OrderLine>(json);
        Assert.Equal(line, deserialized);
        #endregion
    }

    [Fact]
    public void Docs_MongoDB()
    {
        #region StronglyTypedId_MongoDB
        var project = new ProjectDocument { Id = ProjectId.FromInt32(42), Name = "Documentation" };

        var document = project.ToBsonDocument();
        Assert.Equal(42, document["_id"].AsInt32);

        var deserialized = BsonSerializer.Deserialize<ProjectDocument>(document);
        Assert.Equal(ProjectId.FromInt32(42), deserialized.Id);
        #endregion
    }

    [Fact]
    public void Docs_TypeConverter()
    {
        #region StronglyTypedId_TypeConverter
        var converter = TypeDescriptor.GetConverter(typeof(ProjectId));

        Assert.Equal(ProjectId.FromInt32(42), converter.ConvertFromInvariantString("42"));
        Assert.Equal(ProjectId.FromInt32(42), converter.ConvertFrom(42));
        Assert.Equal("42", converter.ConvertToInvariantString(ProjectId.FromInt32(42)));
        #endregion
    }

    [Fact]
    public void Docs_BindConfiguration()
    {
        #region StronglyTypedId_BindConfiguration
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Import:DefaultProject"] = "42",
                ["Import:ArchivedProjects:0"] = "7",
                ["Import:ArchivedProjects:1"] = "8",
            })
            .Build();

        // The configuration binder converts the strings with the generated TypeConverter
        var options = configuration.GetSection("Import").Get<ImportOptions>();
        Assert.Equal(ProjectId.FromInt32(42), options!.DefaultProject);
        Assert.Equal([ProjectId.FromInt32(7), ProjectId.FromInt32(8)], options.ArchivedProjects);
        #endregion
    }

#pragma warning disable xUnit1051 // Calls to methods which accept CancellationToken should use TestContext.Current.CancellationToken
    [Fact]
    public async Task Docs_AspNetCoreMinimalApi()
    {
        #region StronglyTypedId_AspNetCoreMinimalApi
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer(); // Runs the application in memory
        await using var app = builder.Build();

        // Route and query string values are parsed with the generated TryParse method
        app.MapGet("/projects/{id}", (ProjectId id) => $"Project {id.Value}");
        app.MapGet("/projects", (ProjectId? owner) => owner is { } value ? $"Projects of {value.Value}" : "All projects");
        await app.StartAsync();

        using var client = app.GetTestClient();
        Assert.Equal("Project 42", await client.GetStringAsync(new Uri("/projects/42", UriKind.Relative)));
        Assert.Equal("Projects of 7", await client.GetStringAsync(new Uri("/projects?owner=7", UriKind.Relative)));
        Assert.Equal("All projects", await client.GetStringAsync(new Uri("/projects", UriKind.Relative)));

        // A value that cannot be parsed is rejected
        using var response = await client.GetAsync(new Uri("/projects/abc", UriKind.Relative));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        #endregion
    }

    [Fact]
    public async Task Docs_EntityFrameworkCore()
    {
        #region StronglyTypedId_EntityFrameworkCore
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<ProjectsContext>().UseSqlite(connection).Options;

        await using (var context = new ProjectsContext(options))
        {
            await context.Database.EnsureCreatedAsync();
            context.Projects.Add(new Project { Id = ProjectId.FromInt32(42), Name = "Documentation" });
            await context.SaveChangesAsync();
        }

        await using (var context = new ProjectsContext(options))
        {
            // The id in the query is converted to its value
            var project = await context.Projects.SingleAsync(p => p.Id == ProjectId.FromInt32(42));
            Assert.Equal("Documentation", project.Name);
        }
        #endregion
    }
#pragma warning restore xUnit1051

    public static TheoryData<Type, string, object> GetData()
    {
        var now = DateTime.UtcNow;
        now = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second, DateTimeKind.Utc); // MongoDB serializer truncates milliseconds.

        return new TheoryData<Type, string, object>
        {
            { typeof(IdBigInteger), "FromBigInteger", BigInteger.Parse("123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890", CultureInfo.InvariantCulture) },
            { typeof(IdBoolean), "FromBoolean", true },
            { typeof(IdByte), "FromByte", (byte)42 },
            { typeof(IdDateTime), "FromDateTime", now },
            { typeof(IdDateTimeOffset), "FromDateTimeOffset", new DateTimeOffset(now, TimeSpan.Zero) },
            { typeof(IdDecimal), "FromDecimal", 42m },
            { typeof(IdDouble), "FromDouble", 42d },
            { typeof(IdGuid), "FromGuid", Guid.NewGuid() },
            { typeof(IdHalf), "FromHalf", Half.MaxValue },
            { typeof(IdInt16), "FromInt16", (short)42 },
            { typeof(IdInt32), "FromInt32", 42 },
            { typeof(IdInt64), "FromInt64", 42L },
            { typeof(IdInt128), "FromInt128", Int128.MaxValue },
            { typeof(IdSByte), "FromSByte", (sbyte)42 },
            { typeof(IdSingle), "FromSingle", 42f },
            { typeof(IdString), "FromString", "test" },
            { typeof(IdStringOrdinalIgnoreCase), "FromString", "test" },
            { typeof(IdUInt16), "FromUInt16", (ushort) 42 },
            { typeof(IdUInt32), "FromUInt32", (uint) 42 },
            { typeof(IdUInt64), "FromUInt64", (ulong) 42 },
            { typeof(IdUInt128), "FromUInt128", UInt128.MaxValue },

            { typeof(IdClassBoolean), "FromBoolean", true },
            { typeof(IdClassByte), "FromByte", (byte)42 },
            { typeof(IdClassDateTime), "FromDateTime", now },
            { typeof(IdClassDateTimeOffset), "FromDateTimeOffset", new DateTimeOffset(now, TimeSpan.Zero) },
            { typeof(IdClassDecimal), "FromDecimal", 42m },
            { typeof(IdClassDouble), "FromDouble", 42d },
            { typeof(IdClassGuid), "FromGuid", Guid.NewGuid() },
            { typeof(IdClassInt16), "FromInt16", (short)42 },
            { typeof(IdClassInt32), "FromInt32", 42 },
            { typeof(IdClassInt64), "FromInt64", 42L },
            { typeof(IdClassSByte), "FromSByte", (sbyte)42 },
            { typeof(IdClassSingle), "FromSingle", 42f },
            { typeof(IdClassString), "FromString", "test" },
            { typeof(IdClassUInt16), "FromUInt16", (ushort) 42 },
            { typeof(IdClassUInt32), "FromUInt32", (uint) 42 },
            { typeof(IdClassUInt64), "FromUInt64", (ulong) 42 },

            { typeof(IdRecordInt32), "FromInt32", 42 },
            { typeof(IdRecordStructInt32), "FromInt32", 42 },

            { typeof(BsonObjectId), "FromObjectId", ObjectId.GenerateNewId() },
        };
    }

    [Theory]
    [MemberData(nameof(GetData))]
    public void ValidateType(Type type, string fromMethodName, object value)
    {
        var from = (MethodInfo)type.GetMember(fromMethodName).Single();
        var instance = from.Invoke(null, [value]);

        // System.Text.Json
        {
            var json = System.Text.Json.JsonSerializer.Serialize(instance);
            var deserialized = System.Text.Json.JsonSerializer.Deserialize(json, type);
            var deserialized2 = System.Text.Json.JsonSerializer.Deserialize(@"{ ""a"": {}, ""b"": false, ""Value"": " + json + " }", type);

            Assert.Equal(instance, deserialized);
            Assert.Equal(instance, deserialized2);
        }

        // Newtonsoft.Json
        {
            var json = Newtonsoft.Json.JsonConvert.SerializeObject(instance);
            var deserialized = Newtonsoft.Json.JsonConvert.DeserializeObject(json, type);
            var deserialized2 = Newtonsoft.Json.JsonConvert.DeserializeObject(@"{ ""a"": {}, ""b"": false, ""Value"": " + json + " }", type);

            Assert.Equal(instance, deserialized);
            Assert.Equal(instance, deserialized2);
        }

        // TypeConverter ToString - FromString
        {
            var converter = TypeDescriptor.GetConverter(type);
            Assert.True(converter.CanConvertTo(typeof(string)));
            var str = converter.ConvertTo(instance, typeof(string))!;

            Assert.True(converter.CanConvertFrom(typeof(string)));
            Assert.Equal(instance, converter.ConvertFrom(str));
        }

        // BsonConverter
        {
            var json = BsonExtensionMethods.ToJson(instance, type);
            var deserialized = BsonSerializer.Deserialize(json, type);

            Assert.Equal(instance, deserialized);
        }

        // Meziantou.Framework.Yaml
        {
            var yaml = Meziantou.Framework.Yaml.YamlSerializer.Serialize(instance, type);
            var deserialized = Meziantou.Framework.Yaml.YamlSerializer.Deserialize(yaml, type);

            Assert.Equal(instance, deserialized);
        }

        // Meziantou.Framework.Toml
        {
            var options = new Meziantou.Framework.Toml.TomlSerializerOptions { RootValueHandling = Meziantou.Framework.Toml.TomlRootValueHandling.WrapInRootKey };
            var toml = Meziantou.Framework.Toml.TomlSerializer.Serialize(instance, type, options);
            var deserialized = Meziantou.Framework.Toml.TomlSerializer.Deserialize(toml, type, options);

            Assert.Equal(instance, deserialized);
        }

        var defaultValue = value.GetType() == typeof(string) ? null : Activator.CreateInstance(value.GetType());
        var defaultInstance = from.Invoke(null, [defaultValue]);
        Assert.NotEqual(instance, defaultInstance);
    }

    [Theory]
    [MemberData(nameof(GetData))]
    public void TypeConverter_ConvertsFromAndToEveryDeclaredType(Type type, string fromMethodName, object value)
    {
        var instance = ((MethodInfo)type.GetMember(fromMethodName).Single()).Invoke(null, [value]);
        var converter = TypeDescriptor.GetConverter(type);
        foreach (var otherType in new[] { typeof(string), value.GetType(), type })
        {
            Assert.True(converter.CanConvertTo(otherType));
            var converted = converter.ConvertTo(instance, otherType)!;
            Assert.Equal(otherType, converted.GetType());

            Assert.True(converter.CanConvertFrom(otherType));
            Assert.Equal(instance, converter.ConvertFrom(converted));
        }

        Assert.Equal("", converter.ConvertTo(null, typeof(string)));
    }

    [Theory]
    [MemberData(nameof(GetData))]
    public void SystemTextJson_InvalidValue_ThrowsJsonExceptionWithPath(Type type, string fromMethodName, object value)
    {
        _ = fromMethodName;
        var arrayType = type.MakeArrayType();
        foreach (var json in new[] { "[[]]", "[{\"Value\":[]}]" })
        {
            Assert.StartsWith("$[0]", Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize(json, arrayType)).Path);
        }

        if (value is string)
            return;

        foreach (var json in new[] { "[\"abc\"]", "[{\"Value\":\"abc\"}]", "[{\"Value\":null}]", value is bool ? "[1]" : "[true]" })
        {
            Assert.StartsWith("$[0]", Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize(json, arrayType)).Path);
        }

        var dictionaryType = typeof(Dictionary<,>).MakeGenericType(type, typeof(int));
        Assert.Equal("$.abc", Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize("""{"abc":1}""", dictionaryType)).Path);
    }

    [Fact]
    public void SystemTextJson_EscapedString()
    {
        Assert.Equal(IdInt128.FromInt128(1), System.Text.Json.JsonSerializer.Deserialize<IdInt128>("""  "\u0031"  """));
        Assert.Equal(IdUInt128.FromUInt128(1), System.Text.Json.JsonSerializer.Deserialize<IdUInt128>("""  "\u0031"  """));
        Assert.Equal(IdBigInteger.FromBigInteger(1), System.Text.Json.JsonSerializer.Deserialize<IdBigInteger>("""  "\u0031"  """));
        Assert.Equal(IdHalf.FromHalf((Half)1), System.Text.Json.JsonSerializer.Deserialize<IdHalf>("""  "\u0031"  """));
        Assert.Equal(BsonObjectId.Parse("1f77bcf86cd799439011abcd"), System.Text.Json.JsonSerializer.Deserialize<BsonObjectId>("""  "\u0031f77bcf86cd799439011abcd"  """));
    }

    [Fact]
    public void SystemTextJson_DictionaryKeyRejectedByTheConstructor_ThrowsJsonException()
    {
        Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize<Dictionary<IdInt32Validated, int>>("""{"-1":1}"""));
    }

    [Fact]
    public async Task SystemTextJson_ObjectForm_FromStream()
    {
        // The JSON is larger than the buffers of the serializer, so the converter gets a reader that does not have the end of the text
        var json = "[" + string.Join(',', Enumerable.Repeat("""{"a":{"b":[1,2,3]},"Value":42,"c":[{}]}""", 5000)) + "]";
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        var ids = await System.Text.Json.JsonSerializer.DeserializeAsync<IdInt32[]>(stream, cancellationToken: XunitCancellationToken);
        Assert.HasCount(5000, ids!);
        Assert.All(ids!, id => Assert.Equal(IdInt32.FromInt32(42), id));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("""{"Other" """)]
    [InlineData("""{"Other":[1""")]
    [InlineData("""{"Other":1""")]
    [InlineData("""{"Value":"1" """)]
    [InlineData("""{"Value":"1","Other":{""")]
    public void SystemTextJson_ObjectForm_IncompleteReader_ThrowsJsonException(string json)
    {
        Check(new IdString.IdStringJsonConverter());
        Check(new IdClassString.IdClassStringJsonConverter());
        Check(new IdBigInteger.IdBigIntegerJsonConverter());

        void Check<T>(System.Text.Json.Serialization.JsonConverter<T> converter)
        {
            Assert.Throws<System.Text.Json.JsonException>(() =>
            {
                var reader = new System.Text.Json.Utf8JsonReader(Encoding.UTF8.GetBytes(json), isFinalBlock: false, state: default);
                Assert.True(reader.Read());
                converter.Read(ref reader, typeof(T), System.Text.Json.JsonSerializerOptions.Default);
            });
        }
    }

    private sealed record IdRequest<T>(T Id);

    [Fact]
    public async Task AspNetCore_InvalidJsonBody_IsBadRequest()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        app.MapPost("/int", (IdRequest<IdInt32> request) => "ok");
        app.MapPost("/int128", (IdRequest<IdInt128> request) => "ok");
        app.MapPost("/biginteger", (IdRequest<IdBigInteger> request) => "ok");
        app.MapPost("/ids", (Dictionary<IdInt32, int> request) => "ok");
        await app.StartAsync(XunitCancellationToken);

        using var client = app.GetTestClient();
        Assert.Equal(HttpStatusCode.OK, await Post("/int", """{"id":1}"""));
        Assert.Equal(HttpStatusCode.OK, await Post("/int128", """{"id":1}"""));
        Assert.Equal(HttpStatusCode.OK, await Post("/ids", """{"1":1}"""));
        Assert.Equal(HttpStatusCode.BadRequest, await Post("/int", """{"id":"abc"}"""));
        Assert.Equal(HttpStatusCode.BadRequest, await Post("/int128", """{"id":"abc"}"""));
        Assert.Equal(HttpStatusCode.BadRequest, await Post("/biginteger", """{"id":"abc"}"""));
        Assert.Equal(HttpStatusCode.BadRequest, await Post("/ids", """{"abc":1}"""));

        async Task<HttpStatusCode> Post(string path, string json)
        {
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(new Uri(path, UriKind.Relative), content, XunitCancellationToken);
            return response.StatusCode;
        }
    }

    [Theory]
    [InlineData("1e100000000")]
    [InlineData("1E3")]
    public void BigInteger_ExponentIsNotAccepted(string value)
    {
        Assert.False(IdBigInteger.TryParse(value, out _));
        Assert.False(IdBigInteger.TryParse(value.AsSpan(), out _));
        Assert.False(TryParseUtf8<IdBigInteger>(Encoding.UTF8.GetBytes(value), out _));
        Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize<IdBigInteger>(value));
        Assert.Throws<System.Text.Json.JsonException>(() => System.Text.Json.JsonSerializer.Deserialize<IdBigInteger>("\"" + value + "\""));

        static bool TryParseUtf8<T>(ReadOnlySpan<byte> value, [MaybeNullWhen(false)] out T result) where T : IUtf8SpanParsable<T> => T.TryParse(value, provider: null, out result);
    }

    [Theory]
    [InlineData("0", "0")]
    [InlineData("-12345678901234567890123456789012345678901234567890", "-12345678901234567890123456789012345678901234567890")]
    [InlineData(" 1,234.00 ", "1234")]
    public void BigInteger_Parse(string value, string expected)
    {
        var id = IdBigInteger.Parse(value);
        Assert.Equal(expected, id.ValueAsString);
        Assert.Equal(id, IdBigInteger.Parse(id.ValueAsString));
    }

    [Fact]
    public void NaN_IsEqualToItself()
    {
        Check(IdDouble.FromDouble(double.NaN), IdDouble.FromDouble(0));
        Check(IdSingle.FromSingle(float.NaN), IdSingle.FromSingle(0));
        Check(IdHalf.FromHalf(Half.NaN), IdHalf.FromHalf(Half.Zero));
        Check(IdClassDouble.FromDouble(double.NaN), IdClassDouble.FromDouble(0));
        Check(IdClassSingle.FromSingle(float.NaN), IdClassSingle.FromSingle(0));
        Check(IdClassHalf.FromHalf(Half.NaN), IdClassHalf.FromHalf(Half.Zero));

        static void Check<T>(T nan, T zero) where T : IEquatable<T>
        {
            Assert.True(nan.Equals(nan));
            Assert.True(nan.Equals((object)nan));
            Assert.False(nan.Equals(zero));
            Assert.False(zero.Equals(nan));
            Assert.Contains(nan, new HashSet<T> { nan });
        }
    }

    [Fact]
    public void String_ParseDoesNotCopyTheString()
    {
        var text = new string('a', 200);
        Assert.Same(text, IdString.Parse(text).Value);
        Assert.True(IdString.TryParse(text, out var id));
        Assert.Same(text, id.Value);

        var allocatedBytes = GC.GetAllocatedBytesForCurrentThread();
        _ = IdString.Parse(text);
        _ = IdString.TryParse(text, out _);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - allocatedBytes);
    }

    [Theory]
    [InlineData("2024-01-01T00:00:00Z")]
    [InlineData("2024-01-01T00:00:00+02:00")]
    [InlineData("1.10")]
    [InlineData("abc")]
    public void NewtonsoftJson_StringId_NeverGetsAnotherText(string value)
    {
        var json = "\"" + value + "\"";
        var settings = new Newtonsoft.Json.JsonSerializerSettings { DateParseHandling = Newtonsoft.Json.DateParseHandling.None };
        Assert.Equal(value, Newtonsoft.Json.JsonConvert.DeserializeObject<IdString>(json, settings).Value);
        Assert.Equal(value, Newtonsoft.Json.JsonConvert.DeserializeObject<IdClassString>(json, settings)!.Value);

        // The converter chooses how the value of the object form is read
        Assert.Equal(value, Newtonsoft.Json.JsonConvert.DeserializeObject<IdString>("{\"Value\":" + json + "}").Value);

        // By default, the reader converts the text to a date before it calls the converter
        if (value.Contains('T', StringComparison.Ordinal))
        {
            var exception = Assert.Throws<Newtonsoft.Json.JsonSerializationException>(() => Newtonsoft.Json.JsonConvert.DeserializeObject<IdString[]>("[" + json + "]"));
            Assert.Contains("DateParseHandling.None", exception.Message, StringComparison.Ordinal);
            Assert.Contains("Path '[0]'", exception.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(value, Newtonsoft.Json.JsonConvert.DeserializeObject<IdString>(json).Value);
        }
    }

    [Fact]
    public void NewtonsoftJson_StringId_OtherTokens()
    {
        var settings = new Newtonsoft.Json.JsonSerializerSettings { FloatParseHandling = Newtonsoft.Json.FloatParseHandling.Decimal };
        Assert.Throws<Newtonsoft.Json.JsonSerializationException>(() => Newtonsoft.Json.JsonConvert.DeserializeObject<IdString>("1.10"));
        Assert.Equal("1.10", Newtonsoft.Json.JsonConvert.DeserializeObject<IdString>("1.10", settings).Value);
        Assert.Equal("1.10", Newtonsoft.Json.JsonConvert.DeserializeObject<IdString>("""{"Value":1.10}""").Value);
        Assert.Equal("42", Newtonsoft.Json.JsonConvert.DeserializeObject<IdString>("42").Value);
        Assert.Equal("true", Newtonsoft.Json.JsonConvert.DeserializeObject<IdString>("true").Value);
        Assert.Equal("true", Newtonsoft.Json.JsonConvert.DeserializeObject<IdString>("""{"Value":true}""").Value);
    }

    [Fact]
    public void NewtonsoftJson_CommentBeforeTheValue()
    {
        // The value after the comment is checked like a value without a comment
        Assert.Throws<Newtonsoft.Json.JsonSerializationException>(() => Newtonsoft.Json.JsonConvert.DeserializeObject<IdString>("/*a*/ \"2024-01-02T03:04:05\""));
        Assert.Throws<Newtonsoft.Json.JsonSerializationException>(() => Newtonsoft.Json.JsonConvert.DeserializeObject<IdString>("//a\n/*b*/1.10"));
        Assert.Throws<Newtonsoft.Json.JsonSerializationException>(() => Newtonsoft.Json.JsonConvert.DeserializeObject<IdString[]>("[/*a*/ 1e400]"));

        Assert.Equal("abc", Newtonsoft.Json.JsonConvert.DeserializeObject<IdString>("/*a*/ /*b*/ \"abc\"").Value);
        Assert.Equal("2024-01-02T03:04:05", Newtonsoft.Json.JsonConvert.DeserializeObject<IdString>("""/*a*/{/*b*/"Value":/*c*/"2024-01-02T03:04:05"/*d*/}""").Value);
        Assert.Equal(42, Newtonsoft.Json.JsonConvert.DeserializeObject<IdInt32>("""/*a*/{"a":/*b*/{"Value":1},/*c*/"Value":/*d*/42/*e*/}""").Value);
        Assert.Null(Newtonsoft.Json.JsonConvert.DeserializeObject<IdInt32?>("/*a*/ null"));
    }

    [Theory]
    [InlineData("1.10", "1.1")]
    [InlineData("-0.25", "-0.25")]
    [InlineData("12345678901234.5678", null)]
    [InlineData("1234567890123456789.12345678", null)]
    public void NewtonsoftJson_DecimalId(string json, string? defaultSettingsValue)
    {
        var settings = new Newtonsoft.Json.JsonSerializerSettings { FloatParseHandling = Newtonsoft.Json.FloatParseHandling.Decimal };
        Assert.Equal(json, Newtonsoft.Json.JsonConvert.DeserializeObject<IdDecimal>(json, settings).ValueAsString);
        Assert.Equal(json, Newtonsoft.Json.JsonConvert.DeserializeObject<IdDecimal>("{\"Value\":" + json + "}").ValueAsString);

        // With the default settings, the reader gives a double, which has 15 to 17 digits
        if (defaultSettingsValue is not null)
        {
            Assert.Equal(defaultSettingsValue, Newtonsoft.Json.JsonConvert.DeserializeObject<IdDecimal>(json).ValueAsString);
        }
    }

    [Fact]
    public void NewtonsoftJson_DateTimeOffsetId()
    {
        const string Json = "\"2024-01-01T01:02:03+02:00\"";
        var expected = new DateTimeOffset(2024, 1, 1, 1, 2, 3, TimeSpan.FromHours(2));

        // With the default settings, only the offset is lost
        Assert.Equal(expected, Newtonsoft.Json.JsonConvert.DeserializeObject<IdDateTimeOffset>(Json).Value);

        foreach (var dateParseHandling in new[] { Newtonsoft.Json.DateParseHandling.None, Newtonsoft.Json.DateParseHandling.DateTimeOffset })
        {
            var settings = new Newtonsoft.Json.JsonSerializerSettings { DateParseHandling = dateParseHandling };
            var value = Newtonsoft.Json.JsonConvert.DeserializeObject<IdDateTimeOffset>(Json, settings).Value;
            Assert.Equal(expected, value);
            Assert.Equal(expected.Offset, value.Offset);
        }

        var objectFormValue = Newtonsoft.Json.JsonConvert.DeserializeObject<IdDateTimeOffset>("{\"Value\":" + Json + "}").Value;
        Assert.Equal(expected, objectFormValue);
        Assert.Equal(expected.Offset, objectFormValue.Offset);
    }

    [Theory]
    [InlineData("\"2024-01-02T03:04:05\"")]
    [InlineData("\"2024-01-02T03:04:05+05:00\"")]
    public void NewtonsoftJson_DateTimeOffsetId_UtcDateTimeZoneHandling(string json)
    {
        var settings = new Newtonsoft.Json.JsonSerializerSettings { DateTimeZoneHandling = Newtonsoft.Json.DateTimeZoneHandling.Utc };
        var id = Newtonsoft.Json.JsonConvert.DeserializeObject<IdDateTimeOffset>(json, settings);
        Assert.Equal(TimeSpan.Zero, id.Value.Offset);
        Assert.Equal(id, Newtonsoft.Json.JsonConvert.DeserializeObject<IdDateTimeOffset>("{\"Value\":" + json + "}", settings));
    }

    [Fact]
    public void NewtonsoftJson_CustomDateConverter()
    {
        var expected = new DateTimeOffset(2024, 12, 31, 0, 0, 0, TimeSpan.Zero);
        Check("1735603200", new Newtonsoft.Json.Converters.UnixDateTimeConverter());
        Check("\"31/12/2024\"", new Newtonsoft.Json.Converters.IsoDateTimeConverter { DateTimeFormat = "dd/MM/yyyy", Culture = CultureInfo.InvariantCulture, DateTimeStyles = DateTimeStyles.AssumeUniversal });

        void Check(string json, Newtonsoft.Json.JsonConverter converter)
        {
            foreach (var text in new[] { json, "{\"Value\":" + json + "}" })
            {
                Assert.Equal(expected, Newtonsoft.Json.JsonConvert.DeserializeObject<IdDateTimeOffset>(text, converter).Value);
                Assert.Equal(expected, Newtonsoft.Json.JsonConvert.DeserializeObject<IdClassDateTimeOffset>(text, converter)!.Value);
            }
        }
    }

    [Theory]
    [InlineData("2", "20")]
    [InlineData("1.5", "15")]
    [InlineData("\"2.5\"", "25")]
    public void NewtonsoftJson_CustomDecimalConverter(string json, string expected)
    {
        var converterSettings = new Newtonsoft.Json.JsonSerializerSettings { Converters = [new MultiplyByTenConverter()] };
        var contractSettings = new Newtonsoft.Json.JsonSerializerSettings { ContractResolver = new MultiplyByTenContractResolver() };
        foreach (var settings in new[] { converterSettings, contractSettings })
        {
            foreach (var text in new[] { json, "{\"Value\":" + json + "}" })
            {
                Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), Newtonsoft.Json.JsonConvert.DeserializeObject<IdDecimal>(text, settings).Value);
            }
        }
    }

    [Fact]
    public void NewtonsoftJson_CustomStringConverter()
    {
        var converter = new UpperCaseConverter();
        foreach (var json in new[] { "true", "{\"Value\":true}", "\"true\"", "{\"Value\":\"true\"}" })
        {
            Assert.Equal("TRUE", Newtonsoft.Json.JsonConvert.DeserializeObject<IdString>(json, converter).Value);
        }
    }

    private sealed class MultiplyByTenConverter : Newtonsoft.Json.JsonConverter<decimal>
    {
        public override decimal ReadJson(Newtonsoft.Json.JsonReader reader, Type objectType, decimal existingValue, bool hasExistingValue, Newtonsoft.Json.JsonSerializer serializer) => Convert.ToDecimal(reader.Value, CultureInfo.InvariantCulture) * 10;

        public override void WriteJson(Newtonsoft.Json.JsonWriter writer, decimal value, Newtonsoft.Json.JsonSerializer serializer) => throw new NotSupportedException();
    }

    private sealed class MultiplyByTenContractResolver : Newtonsoft.Json.Serialization.DefaultContractResolver
    {
        protected override Newtonsoft.Json.JsonConverter? ResolveContractConverter(Type objectType) => objectType == typeof(decimal) ? new MultiplyByTenConverter() : base.ResolveContractConverter(objectType);
    }

    private sealed class UpperCaseConverter : Newtonsoft.Json.JsonConverter<string>
    {
        public override string? ReadJson(Newtonsoft.Json.JsonReader reader, Type objectType, string? existingValue, bool hasExistingValue, Newtonsoft.Json.JsonSerializer serializer) => Convert.ToString(reader.Value, CultureInfo.InvariantCulture)?.ToUpperInvariant();

        public override void WriteJson(Newtonsoft.Json.JsonWriter writer, string? value, Newtonsoft.Json.JsonSerializer serializer) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData("1e2147483647400")]
    [InlineData("1e21474836471000001")]
    [InlineData("79228162514264337593543950335.7")]
    [InlineData("79228162514264337593543950336.0")]
    [InlineData("1e400")]
    [InlineData("NaN")]
    [InlineData("\"\"")]
    public void NewtonsoftJson_InvalidDecimal_ThrowsJsonException(string json)
    {
        foreach (var text in new[] { json, "{\"Value\":" + json + "}" })
        {
            Assert.ThrowsAny<Newtonsoft.Json.JsonException>(() => Newtonsoft.Json.JsonConvert.DeserializeObject<IdDecimal>(text));
            Assert.ThrowsAny<Newtonsoft.Json.JsonException>(() => Newtonsoft.Json.JsonConvert.DeserializeObject<IdDecimal?>(text));
            Assert.ThrowsAny<Newtonsoft.Json.JsonException>(() => Newtonsoft.Json.JsonConvert.DeserializeObject<IdClassDecimal>(text));
        }
    }

    [Fact]
    public void NewtonsoftJson_ObjectForm_RestoresTheReaderSettings()
    {
        // The settings of the reader only change for the value of the ID
        var values = Newtonsoft.Json.JsonConvert.DeserializeObject<object[]>("""[1.5,"2024-01-02T03:04:05Z"]""")!;
        var tuple = Newtonsoft.Json.JsonConvert.DeserializeObject<Tuple<IdDecimal, IdDateTimeOffset, object, object>>("""{"Item1":{"Value":1.5},"Item2":{"Value":"2024-01-02T03:04:05Z"},"Item3":1.5,"Item4":"2024-01-02T03:04:05Z"}""")!;
        Assert.IsType<double>(tuple.Item3);
        Assert.IsType<DateTime>(tuple.Item4);
        Assert.Equal(values, [tuple.Item3, tuple.Item4]);
    }

    [Theory]
    [MemberData(nameof(GetData))]
    public void NewtonsoftJson_InvalidJson_ThrowsJsonException(Type type, string fromMethodName, object value)
    {
        _ = fromMethodName;
        foreach (var json in new[] { "{", "{\"a\"", "{\"a\":", "{\"a\":1", "{\"a\":[", "{\"Value\"", "{\"Value\":", "{\"Value\":1", "[]", "{\"Value\":[]}" })
        {
            Assert.ThrowsAny<Newtonsoft.Json.JsonException>(() => Newtonsoft.Json.JsonConvert.DeserializeObject(json, type));
        }

        if (value is not string)
        {
            Assert.ThrowsAny<Newtonsoft.Json.JsonException>(() => Newtonsoft.Json.JsonConvert.DeserializeObject("\"abc\"", type));
        }
    }

    [Theory]
    [InlineData("-170141183460469231731687303715884105729")]
    [InlineData("170141183460469231731687303715884105728")]
    [InlineData("1e300")]
    public void NewtonsoftJson_Int128OutOfRange_ThrowsJsonException(string json)
    {
        Assert.Throws<Newtonsoft.Json.JsonSerializationException>(() => Newtonsoft.Json.JsonConvert.DeserializeObject<IdInt128>(json));
        Assert.Throws<Newtonsoft.Json.JsonSerializationException>(() => Newtonsoft.Json.JsonConvert.DeserializeObject<IdUInt128>("-1"));
    }

    [Fact]
    public void Yaml_InvalidObjectId_ThrowsYamlException()
    {
        var exception = Assert.Throws<Meziantou.Framework.Yaml.YamlException>(() => Meziantou.Framework.Yaml.YamlSerializer.Deserialize<BsonObjectId>("abc"));
        Assert.Contains("Invalid ObjectId value 'abc'.", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TestNullableClass()
    {
        IdClassInt32 value = IdClassInt32.FromInt32(42);
#pragma warning disable MFAS0007 // Preserve the generated == operator validation
        Assert.False(value == null);
#pragma warning restore MFAS0007
    }

    [Fact]
    public void DisableSomeGenerator()
    {
        Assert.Null(typeof(IdRecordInt32WithoutSystemTextJson).GetCustomAttribute<System.Text.Json.Serialization.JsonConverterAttribute>());
    }

    [Fact]
    public void CodeGeneratedAttribute()
    {
        Assert.NotNull(typeof(IdInt32WithCodeGeneratedAttribute).GetMethod("FromInt32")!.GetCustomAttribute<System.CodeDom.Compiler.GeneratedCodeAttribute>());
        Assert.Null(typeof(IdInt32WithoutCodeGeneratedAttribute).GetMethod("FromInt32")!.GetCustomAttribute<System.CodeDom.Compiler.GeneratedCodeAttribute>());

        // The assembly-level configuration sets AddCodeGeneratedAttribute to false
        Assert.Null(typeof(IdInt32).GetMethod("FromInt32")!.GetCustomAttribute<System.CodeDom.Compiler.GeneratedCodeAttribute>());
    }

    [Fact]
    public void IParsable_Int32()
    {
        Parse<IdInt32>("test");
        static void Parse<T>(string _) where T : IParsable<IdInt32>
        { }
    }

    [Fact]
    public void ISpanParsable_Int32()
    {
        Parse<IdInt32>("test");
        static void Parse<T>(string _) where T : ISpanParsable<IdInt32>
        { }
    }

    [Fact]
    public void IUtf8SpanParsable_Int32()
    {
        Parse<IdInt32>("test");
        static void Parse<T>(string _) where T : IUtf8SpanParsable<IdInt32>
        { }
    }

    [Fact]
    public void IFormattable_Int32()
    {
        Format<IdInt32>("test");
        static void Format<T>(string _) where T : IFormattable, ISpanFormattable, IUtf8SpanFormattable
        { }
    }

    [Theory]
    [MemberData(nameof(GetData))]
    public void Format_WithoutFormat_IsSameAsToString(Type type, string fromMethodName, object value)
    {
        var from = (MethodInfo)type.GetMember(fromMethodName).Single();
        var instance = from.Invoke(null, [value])!;
        var expected = instance.ToString()!;

        Assert.Equal(expected, ((IFormattable)instance).ToString(format: null, formatProvider: null));
        Assert.Equal(expected, ((IFormattable)instance).ToString(format: "", CommaDecimalSeparatorProvider));
        Assert.Equal(expected, FormattableString.Invariant($"{instance}"));

        var chars = new char[expected.Length];
        Assert.True(((ISpanFormattable)instance).TryFormat(chars, out var charsWritten, format: default, CommaDecimalSeparatorProvider));
        Assert.Equal(expected, new string(chars, 0, charsWritten));
        for (var length = 0; length < chars.Length; length++)
        {
            Assert.False(((ISpanFormattable)instance).TryFormat(chars.AsSpan(0, length), out charsWritten, format: default, provider: null));
            Assert.Equal(0, charsWritten);
        }

        var bytes = new byte[Encoding.UTF8.GetByteCount(expected)];
        Assert.True(((IUtf8SpanFormattable)instance).TryFormat(bytes, out var bytesWritten, format: default, CommaDecimalSeparatorProvider));
        Assert.Equal(expected, Encoding.UTF8.GetString(bytes, 0, bytesWritten));
        for (var length = 0; length < bytes.Length; length++)
        {
            Assert.False(((IUtf8SpanFormattable)instance).TryFormat(bytes.AsSpan(0, length), out bytesWritten, format: default, provider: null));
            Assert.Equal(0, bytesWritten);
        }
    }

    [Theory]
    [MemberData(nameof(GetData))]
    public void IUtf8SpanParsable_RoundTrip(Type type, string fromMethodName, object value)
    {
        var from = (MethodInfo)type.GetMember(fromMethodName).Single();
        var instance = from.Invoke(null, [value])!;
        var utf8Text = Encoding.UTF8.GetBytes((string)type.GetProperty("ValueAsString")!.GetValue(instance)!);

        var method = typeof(StronglyTypedIdTests).GetMethod(nameof(ParseUtf8), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(type);
        Assert.Equal(instance, method.Invoke(null, [utf8Text]));
    }

    private static T ParseUtf8<T>(byte[] utf8Text) where T : IUtf8SpanParsable<T>
    {
        Assert.True(T.TryParse(utf8Text, provider: null, out var result));
        Assert.Equal(result, T.Parse(utf8Text, provider: null));
        return result;
    }

    [Fact]
    public void Format_WithFormat_FormatsValue()
    {
        var id = IdInt32.FromInt32(42);
        Assert.Equal("00042", ((IFormattable)id).ToString("D5", formatProvider: null));
        Assert.Equal("00042", FormattableString.Invariant($"{id:D5}"));
        Assert.Equal("00042", FormatUtf8(id, "D5", CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Format_WithFormat_IgnoresProvider()
    {
        var id = IdDouble.FromDouble(1.5);
        Assert.Equal("1.50", ((IFormattable)id).ToString("F2", CommaDecimalSeparatorProvider));
        Assert.Equal("1.50", string.Format(CommaDecimalSeparatorProvider, "{0:F2}", id));
        Assert.Equal("1.50", FormatChars(id, "F2", CommaDecimalSeparatorProvider));
        Assert.Equal("1.50", FormatUtf8(id, "F2", CommaDecimalSeparatorProvider));

        var dateTime = IdDateTime.FromDateTime(new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        Assert.Equal("01/02/2024", string.Format(CreateDateSeparatorProvider("-"), "{0:d}", dateTime));
        Assert.Equal("01/02/2024", FormatChars(dateTime, "d", CreateDateSeparatorProvider("-")));
        Assert.Equal("01/02/2024", FormatUtf8(dateTime, "d", CreateDateSeparatorProvider("-")));
    }

    [Fact]
    public void Parse_IgnoresProvider()
    {
        Assert.Equal(1.5, ParseWithProvider<IdDouble>("1.5", CommaDecimalSeparatorProvider).Value);
    }

    private static T ParseWithProvider<T>(string value, IFormatProvider provider) where T : IParsable<T>, ISpanParsable<T>, IUtf8SpanParsable<T>
    {
        var result = T.Parse(value, provider);
        Assert.Equal(result, T.Parse(value.AsSpan(), provider));
        Assert.Equal(result, T.Parse(Encoding.UTF8.GetBytes(value), provider));

        Assert.True(T.TryParse(value, provider, out var tryParseResult));
        Assert.Equal(result, tryParseResult);
        Assert.True(T.TryParse(value.AsSpan(), provider, out tryParseResult));
        Assert.Equal(result, tryParseResult);
        Assert.True(T.TryParse(Encoding.UTF8.GetBytes(value), provider, out tryParseResult));
        Assert.Equal(result, tryParseResult);
        return result;
    }

    [Fact]
    public void Format_WithFormat_Guid()
    {
        var guid = Guid.NewGuid();
        var id = IdGuid.FromGuid(guid);
        Assert.Equal(guid.ToString("N"), FormattableString.Invariant($"{id:N}"));
        Assert.Equal(guid.ToString("N"), FormatUtf8(id, "N", provider: null));
    }

    [Fact]
    public void Format_WithFormat_BigInteger()
    {
        // BigInteger does not expose a public UTF-8 TryFormat method
        var id = IdBigInteger.FromBigInteger(42);
        Assert.Equal("00042", FormattableString.Invariant($"{id:D5}"));
        Assert.Equal("00042", FormatUtf8(id, "D5", CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Format_WithFormat_DateTimeOffset_KeepsOffset()
    {
        var id = IdDateTimeOffset.FromDateTimeOffset(new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.FromHours(2)));
        Assert.Equal("IdDateTimeOffset { Value = 2024-01-02T01:04:05.0000000Z }", FormattableString.Invariant($"{id}"));
        Assert.Equal("2024-01-02 03:04 +02:00", FormattableString.Invariant($"{id:yyyy-MM-dd HH:mm zzz}"));
        Assert.Equal("2024-01-02 03:04 +02:00", FormatUtf8(id, "yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Format_WithFormat_NotFormattableValue_IgnoresFormat()
    {
        var id = IdString.FromString("test");
        Assert.Equal("test", FormattableString.Invariant($"{id:X}"));
        Assert.Equal("test", FormatUtf8(id, "X", provider: null));

        var boolean = IdBoolean.FromBoolean(true);
        Assert.Equal("True", FormattableString.Invariant($"{boolean:X}"));
        Assert.Equal("True", FormatUtf8(boolean, "X", provider: null));
    }

    [Fact]
    public void Format_NullString()
    {
        var id = IdClassString.FromString(null!);
        Assert.Equal("IdClassString { Value = <null> }", FormattableString.Invariant($"{id}"));
        Assert.Equal("IdClassString { Value = <null> }", FormatUtf8(id, format: null, provider: null));
        Assert.Equal("", FormattableString.Invariant($"{id:X}"));

        var raw = IdString_RawToString.FromString(null!);
        Assert.Equal("", FormattableString.Invariant($"{raw}"));
        Assert.Equal("", FormatUtf8(raw, format: null, provider: null));
    }

    [Fact]
    public void Format_NonAsciiString()
    {
        var id = IdString_RawToString.FromString("é日本🎉");
        Assert.Equal("é日本🎉", FormattableString.Invariant($"{id}"));
        Assert.Equal("é日本🎉", FormatUtf8(id, format: null, provider: null));
    }

    [Fact]
    public void Format_UserDefinedToString()
    {
        var id = IdToStringDefined.FromInt32(42);
        Assert.Equal("", FormattableString.Invariant($"{id}"));
        Assert.Equal("", FormatUtf8(id, format: null, provider: null));
        Assert.Equal("042", FormattableString.Invariant($"{id:D3}"));
    }

    [Fact]
    public void IUtf8SpanParsable_InvalidUtf8_ReturnsFalse()
    {
        Assert.False(TryParseUtf8<IdInt32>([0x34, 0xFF], out _));
        Assert.Throws<FormatException>(() => IUtf8SpanParsableParse<IdInt32>([0x34, 0xFF]));
    }

    [Fact]
    public void IUtf8SpanParsable_InvalidValue_ReturnsFalse()
    {
        Assert.False(TryParseUtf8<IdInt32>("abc"u8.ToArray(), out _));
        Assert.Throws<FormatException>(() => IUtf8SpanParsableParse<IdInt32>("abc"u8.ToArray()));
    }

    [Fact]
    public void IUtf8SpanParsable_ValidatingConstructor_ReturnsFalse()
    {
        Assert.False(TryParseUtf8<IdStringValidated>([], out _));
        Assert.False(TryParseUtf8<IdInt32Validated>("-1"u8.ToArray(), out _));
    }

    [Fact]
    public void IUtf8SpanParsable_String()
    {
        Assert.True(TryParseUtf8<IdString>("é日本🎉"u8.ToArray(), out var result));
        Assert.Equal("é日本🎉", result.Value);

        // Longer than the stack-allocated buffer
        var value = new string('a', 1000) + "é";
        Assert.True(TryParseUtf8<IdString>(Encoding.UTF8.GetBytes(value), out result));
        Assert.Equal(value, result.Value);
    }

    private static bool TryParseUtf8<T>(byte[] utf8Text, out T? result) where T : IUtf8SpanParsable<T> => T.TryParse(utf8Text, provider: null, out result);

    private static T IUtf8SpanParsableParse<T>(byte[] utf8Text) where T : IUtf8SpanParsable<T> => T.Parse(utf8Text, provider: null);

    private static string FormatUtf8<T>(T value, string? format, IFormatProvider? provider) where T : IUtf8SpanFormattable
    {
        var buffer = new byte[256];
        Assert.True(value.TryFormat(buffer, out var bytesWritten, format, provider));
        return Encoding.UTF8.GetString(buffer, 0, bytesWritten);
    }

    private static string FormatChars<T>(T value, string? format, IFormatProvider? provider) where T : ISpanFormattable
    {
        var buffer = new char[256];
        Assert.True(value.TryFormat(buffer, out var charsWritten, format, provider));
        return new string(buffer, 0, charsWritten);
    }

    private static readonly NumberFormatInfo CommaDecimalSeparatorProvider = new() { NumberDecimalSeparator = "," };

    private static CultureInfo CreateDateSeparatorProvider(string dateSeparator)
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.DateTimeFormat.DateSeparator = dateSeparator;
        return culture;
    }

    [Fact]
    public void String_Parse()
    {
        Assert.Equal("test", IdString.Parse("test").Value);
    }

    [Fact]
    public void String_Parse_ReadOnlySpan()
    {
        Assert.Equal("test", IdString.Parse("test".AsSpan()).Value);
    }

    [Fact]
    public void String_TryParse_ValidatingConstructor_ReturnsFalse()
    {
        Assert.False(IdStringValidated.TryParse("", out _));
    }

    [Fact]
    public void String_TryParse_ReadOnlySpan_ValidatingConstructor_ReturnsFalse()
    {
        Assert.False(IdStringValidated.TryParse("".AsSpan(), out _));
    }

    [Fact]
    public void String_TryParse_ValidatingConstructor_ReturnsTrueForValidValue()
    {
        Assert.True(IdStringValidated.TryParse("test", out var result));
        Assert.Equal("test", result.Value);
    }

    [Fact]
    public void Int32_TryParse_ValidatingConstructor_ReturnsFalse()
    {
        Assert.False(IdInt32Validated.TryParse("-1", out _));
    }

    [Fact]
    public void String_TryParse_ReadOnlySpan()
    {
        Assert.True(IdString.TryParse("test".AsSpan(), out var value));
        Assert.Equal("test", value.Value);
    }

    [Fact]
    public void String_TryParse_Null()
    {
        Assert.False(IdString.TryParse(null, out _));
    }

    [Fact]
    public void String_Parse_Null()
    {
        Assert.Throws<FormatException>(() => IdString.Parse(null!));
    }

    [Fact]
    public void MongoDB_NullableStringId_ParseNull()
    {
        var value = BsonClone<IdString?>(null);
        Assert.Null(value);
    }

    [Fact]
    public void SystemTextJson_NullableStringId_ParseNull()
    {
        var value = System.Text.Json.JsonSerializer.Deserialize<IdString?>("null");
        Assert.Null(value);
    }

    [Fact]
    public void NewtonsoftJson_NullableStringId_ParseNull()
    {
        var value = Newtonsoft.Json.JsonConvert.DeserializeObject<IdString?>("null");
        Assert.Null(value);
    }

    [Fact]
    public void NewtonsoftJson_Int32_ParseNull()
    {
        Assert.Throws<JsonSerializationException>(() => Newtonsoft.Json.JsonConvert.DeserializeObject<IdInt32>("null"));
    }

    [Fact]
    public void NewtonsoftJson_Int32_ParseObjectWithoutValue()
    {
        var value = Newtonsoft.Json.JsonConvert.DeserializeObject<IdInt32>("{}");
        Assert.Equal(default, value);
    }

    [Fact]
    public void NewtonsoftJson_Int32_ParseObjectWithUnknownProperties()
    {
        var value = Newtonsoft.Json.JsonConvert.DeserializeObject<IdInt32>(@"{ ""a"": {}, ""b"": false }");
        Assert.Equal(default, value);
    }

    [Fact]
    public void SystemTextJson_Int32_ParseObjectWithoutValue()
    {
        var value = System.Text.Json.JsonSerializer.Deserialize<IdInt32>("{}");
        Assert.Equal(default, value);
    }

    [Fact]
    public void NewtonsoftJson_IdRecordStructInt32_ParseNull()
    {
        Assert.Throws<JsonSerializationException>(() => Newtonsoft.Json.JsonConvert.DeserializeObject<IdRecordStructInt32>("null"));
    }

    [Fact]
    public void NewtonsoftJson_NullableInt32_ParseNull()
    {
        var value = Newtonsoft.Json.JsonConvert.DeserializeObject<IdInt32?>("null");
        Assert.Null(value);
    }

    [Fact]
    public void NewtonsoftJson_NullableInt32_ParseValue()
    {
        var value = Newtonsoft.Json.JsonConvert.DeserializeObject<IdInt32?>("42");
        Assert.Equal(42, value!.Value.Value);
    }

    [Fact]
    public void NewtonsoftJson_Int128_ParseStringValue()
    {
        var value = Newtonsoft.Json.JsonConvert.DeserializeObject<IdInt128?>("\"170141183460469231731687303715884105727\"");
        Assert.Equal(Int128.Parse("170141183460469231731687303715884105727", CultureInfo.InvariantCulture), value!.Value.Value);
    }

    [Fact]
    public void NewtonsoftJson_Int128_ParseLargeIntValue()
    {
        var value = Newtonsoft.Json.JsonConvert.DeserializeObject<IdInt128?>("170141183460469231731687303715884105727");
        Assert.Equal(Int128.Parse("170141183460469231731687303715884105727", CultureInfo.InvariantCulture), value!.Value.Value);

    }

    [Fact]
    public void NewtonsoftJson_Int128_ParseIntValue()
    {
        var value = Newtonsoft.Json.JsonConvert.DeserializeObject<IdInt128?>("42");
        Assert.Equal(Int128.Parse("42", CultureInfo.InvariantCulture), value!.Value.Value);

    }
    [Fact]
    public void NewtonsoftJson_UInt128_ParseStringValue()
    {
        var value = Newtonsoft.Json.JsonConvert.DeserializeObject<IdUInt128?>("\"340282366920938463463374607431768211455\"");
        Assert.Equal(UInt128.Parse("340282366920938463463374607431768211455", CultureInfo.InvariantCulture), value!.Value.Value);
    }

    [Fact]
    public void NewtonsoftJson_UInt128_ParseLargeIntValue()
    {
        var value = Newtonsoft.Json.JsonConvert.DeserializeObject<IdUInt128?>("340282366920938463463374607431768211455");
        Assert.Equal(UInt128.Parse("340282366920938463463374607431768211455", CultureInfo.InvariantCulture), value!.Value.Value);
    }

    [Fact]
    public void NewtonsoftJson_UInt128_ParseIntValue()
    {
        var value = Newtonsoft.Json.JsonConvert.DeserializeObject<IdUInt128?>("42");
        Assert.Equal(UInt128.Parse("42", CultureInfo.InvariantCulture), value!.Value.Value);
    }

    [Fact]
    public void SystemTextJson_Int128_ParseStringValue()
    {
        var value = System.Text.Json.JsonSerializer.Deserialize<IdInt128?>("\"170141183460469231731687303715884105727\"");
        Assert.Equal(Int128.Parse("170141183460469231731687303715884105727", CultureInfo.InvariantCulture), value!.Value.Value);
    }

    [Fact]
    public void SystemTextJson_Int128_ParseLargeIntValue()
    {
        var value = System.Text.Json.JsonSerializer.Deserialize<IdInt128?>("170141183460469231731687303715884105727");
        Assert.Equal(Int128.Parse("170141183460469231731687303715884105727", CultureInfo.InvariantCulture), value!.Value.Value);
    }

    [Fact]
    public void SystemTextJson_Int128_ParseIntValue()
    {
        var value = System.Text.Json.JsonSerializer.Deserialize<IdInt128?>("42");
        Assert.Equal(Int128.Parse("42", CultureInfo.InvariantCulture), value!.Value.Value);
    }

    [Fact]
    public void SystemTextJson_UInt128_ParseStringValue()
    {
        var value = System.Text.Json.JsonSerializer.Deserialize<IdUInt128?>("\"340282366920938463463374607431768211455\"");
        Assert.Equal(UInt128.Parse("340282366920938463463374607431768211455", CultureInfo.InvariantCulture), value!.Value.Value);
    }

    [Fact]
    public void SystemTextJson_UInt128_ParseLargeIntValue()
    {
        var value = System.Text.Json.JsonSerializer.Deserialize<IdUInt128?>("340282366920938463463374607431768211455");
        Assert.Equal(UInt128.Parse("340282366920938463463374607431768211455", CultureInfo.InvariantCulture), value!.Value.Value);
    }

    [Fact]
    public void SystemTextJson_UInt128_ParseIntValue()
    {
        var value = System.Text.Json.JsonSerializer.Deserialize<IdUInt128?>("42");
        Assert.Equal(UInt128.Parse("42", CultureInfo.InvariantCulture), value!.Value.Value);
    }

    [Fact]
    public void SystemTextJson_UInt128_AsDictionaryKey()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new Dictionary<IdUInt128, object?> { [IdUInt128.Parse("1")] = null });
        var value = System.Text.Json.JsonSerializer.Deserialize<Dictionary<IdUInt128, object?>>(json);
        Assert.Equal(UInt128.Parse("1", CultureInfo.InvariantCulture), value!.Single().Key.Value);
    }

    [Fact]
    public void NewtonsoftJson_IdClassString_ParseNull()
    {
        var value = Newtonsoft.Json.JsonConvert.DeserializeObject<IdClassString>("null");
        Assert.Null(value);
    }

    [Fact]
    public void NewtonsoftJson_IdClassString_ParseString()
    {
        var value = Newtonsoft.Json.JsonConvert.DeserializeObject<IdClassString>("\"test\"");
        Assert.Equal(IdClassString.FromString("test"), value);
    }

    [Fact]
    public void IdClassString_ToString_Null()
    {
        var value = IdClassString.FromString(null!);
        Assert.Equal("IdClassString { Value = <null> }", value.ToString());
    }

    [Fact]
    public void IdClassString_ToString_NonNull()
    {
        var value = IdClassString.FromString("test");
        Assert.Equal("IdClassString { Value = test }", value.ToString());
    }

    [Fact]
    public void IdInt32_ToString_NonNull()
    {
        var value = IdInt32.FromInt32(-1);
        Assert.Equal("IdInt32 { Value = -1 }", value.ToString());
    }

    [Fact]
    public void ImplementStronglyTypedIdInterface()
    {
        var value = IdInt32.FromInt32(1);

        // The following should compile
        Assert.IsAssignableTo<IStronglyTypedId>(value);
        Assert.IsAssignableTo<IStronglyTypedId<int>>(value);
    }

    [Fact]
    public void StronglyTypedIdAttributeExample()
    {
        #region StronglyTypedIdAttribute_Usage
        var userId = UserId.FromInt32(42);
        var json = System.Text.Json.JsonSerializer.Serialize(userId);
        Assert.Equal("42", json);
        #endregion
    }

    [Fact]
    public void StronglyTypedIdAttributeOfTExample()
    {
        #region StronglyTypedIdAttributeOfT_Usage
        var productId = ProductId.New();
        var json = System.Text.Json.JsonSerializer.Serialize(productId);
        Assert.Equal($"\"{productId.Value}\"", json);
        #endregion
    }

    [Fact]
    public void IStronglyTypedIdExample()
    {
        #region IStronglyTypedId_Usage
        var userId = UserId.FromInt32(42);
        IStronglyTypedId stronglyTypedId = userId;
        Assert.Equal("42", stronglyTypedId.ValueAsString);
        Assert.Equal(typeof(int), stronglyTypedId.UnderlyingType);
        #endregion
    }

    [Fact]
    public void IStronglyTypedIdOfTExample()
    {
#pragma warning disable CA1859 // Use concrete types when possible for improved performance
        #region IStronglyTypedIdOfT_Usage
        var guid = Guid.NewGuid();
        var orderId = OrderId.FromGuid(guid);
        IStronglyTypedId<Guid> typedId = orderId;
        Guid value = typedId.Value; // Direct access to the typed value
        Assert.Equal(guid, value);
        #endregion
#pragma warning restore CA1859
    }

    [Fact]
    public void IdInt32Comparable_ImplementsMembers()
    {
        var value = IdInt32Comparable.FromInt32(1);

        // The following should compile
        Assert.IsAssignableTo<IComparable>(value);
        Assert.IsAssignableTo<IComparable<IdInt32Comparable>>(value);
    }

    [Fact]
    public void IdInt32ComparableOfT_ImplementsMembers()
    {
        var value1 = IdInt32ComparableOfT.FromInt32(1);
        var value2 = IdInt32ComparableOfT.FromInt32(2);

        // The following should compile
        Assert.IsAssignableTo<IComparable>(value1);
        Assert.IsAssignableTo<IComparable<IdInt32ComparableOfT>>(value1);
        Assert.True(value1 < value2);
        Assert.True(value1 <= value2);
        Assert.False(value1 > value2);
        Assert.False(value1 >= value2);
    }

    [Fact]
    public void StringComparison_Equality()
    {
        Assert.Equal(IdString.FromString("test"), IdString.FromString("test"));
        Assert.Equal(IdString.FromString("test").GetHashCode(), IdString.FromString("test").GetHashCode());
        Assert.NotEqual(IdString.FromString("test"), IdString.FromString("TEST"));

        Assert.Equal(IdStringOrdinalIgnoreCase.FromString("test"), IdStringOrdinalIgnoreCase.FromString("test"));
        Assert.Equal(IdStringOrdinalIgnoreCase.FromString("test").GetHashCode(), IdStringOrdinalIgnoreCase.FromString("test").GetHashCode());
        Assert.True(IdStringOrdinalIgnoreCase.FromString("test") == IdStringOrdinalIgnoreCase.FromString("TEST"));
        Assert.Equal(IdStringOrdinalIgnoreCase.FromString("test"), IdStringOrdinalIgnoreCase.FromString("TEST"));
        Assert.Equal(IdStringOrdinalIgnoreCase.FromString("test").GetHashCode(), IdStringOrdinalIgnoreCase.FromString("TEST").GetHashCode());
    }

    [Fact]
    public void StringComparison_CompareTo()
    {
        // Ordinal: uppercase letters sort before lowercase letters, whatever the current culture
        Assert.True(IdStringComparable.FromString("B").CompareTo(IdStringComparable.FromString("a")) < 0);
        Assert.True(IdStringComparable.FromString("B") < IdStringComparable.FromString("a"));
        Assert.True(IdStringComparable.FromString("a").CompareTo(IdStringComparable.FromString("A")) > 0);
        Assert.Equal(0, IdStringComparable.FromString("a").CompareTo(IdStringComparable.FromString("a")));

        Assert.Equal(0, IdStringComparableOrdinalIgnoreCase.FromString("a").CompareTo(IdStringComparableOrdinalIgnoreCase.FromString("A")));
        Assert.True(IdStringComparableOrdinalIgnoreCase.FromString("a") < IdStringComparableOrdinalIgnoreCase.FromString("B"));
        Assert.True(IdStringComparableOrdinalIgnoreCase.FromString("a").CompareTo(null) > 0);

        // The compiler writes the equality of records, so the comparison stays ordinal
        Assert.True(IdStringComparableRecord.FromString("B").CompareTo(IdStringComparableRecord.FromString("a")) < 0);
        Assert.True(IdStringComparableRecord.FromString("a").CompareTo(IdStringComparableRecord.FromString("A")) > 0);
    }

    [Fact]
    public void ToStringRaw()
    {
        Assert.Equal("IdString { Value = test }", IdString.FromString("test").ToString());
        Assert.Equal("test", IdString_RawToString.FromString("test").ToString());
        Assert.Equal("", IdString_RawToString.FromString(null!).ToString());
    }

    [Fact]
    public void New_Guid_DefaultStrategy()
    {
        Assert.Equal(4, IdGuid.New().Value.Version);
    }

    [Fact]
    public void New_Guid_Version4()
    {
        Assert.Equal(4, IdGuidVersion4.New().Value.Version);
    }

    [Fact]
    public void New_Guid_Version7()
    {
        Assert.Equal(7, IdGuidVersion7.New().Value.Version);
    }

    [Fact]
    public void New_Guid_None()
    {
        Assert.Empty(typeof(IdGuidNoNew).GetMember("New"));
        Assert.NotEmpty(typeof(IdGuidNoNew).GetMember("FromGuid"));
    }

    [Fact]
    public void Bson_Guid_Class_Null()
    {
        IdClassGuid? instance = null;
        var clone = BsonClone(instance);
        Assert.Null(clone);
    }

    [Fact]
    public void Bson_Guid_Class_Empty()
    {
        var instance = IdClassGuid.FromGuid(Guid.Empty);
        var clone = BsonClone(instance);
        Assert.Equal(Guid.Empty, clone.Value);
    }

    [Fact]
    public void Bson_Half_Class_Null() => Assert.Null(BsonClone<IdClassHalf?>(null));

    [Fact]
    public void Bson_Int128_Class_Null() => Assert.Null(BsonClone<IdClassInt128?>(null));

    [Fact]
    public void Bson_UInt128_Class_Null() => Assert.Null(BsonClone<IdClassUInt128?>(null));

    [Fact]
    public void Bson_BigInteger_Class_Null() => Assert.Null(BsonClone<IdClassBigInteger?>(null));

    [Fact]
    public void Bson_Int128_Class_Value()
    {
        var instance = IdClassInt128.FromInt128(Int128.MaxValue);
        var clone = BsonClone(instance);
        Assert.Equal(Int128.MaxValue, clone.Value);
    }

    [return: NotNullIfNotNull(nameof(value))]
    private static T? BsonClone<T>(T value)
    {
        using var stream = new MemoryStream();
        using (var writer = new BsonBinaryWriter(stream))
        {
            BsonSerializer.Serialize(writer, new Wrapper<T> { Value = value });
        }

        return BsonSerializer.Deserialize<Wrapper<T>>(stream.ToArray()).Value;
    }

    // BsonSerializer cannot write non-dictionary-like object, such as collection, at root level. The dummy object bypass this limitation.
    private sealed class Wrapper<T>
    {
        public T? Value { get; set; }
    }

    #region StronglyTypedIdAttribute_Declaration
    [StronglyTypedId(typeof(int))]
    public partial struct UserId
    {
    }
    #endregion

    #region StronglyTypedIdAttributeOfT_Declaration
    [StronglyTypedId<Guid>]
    public partial struct ProductId
    {
    }
    #endregion

    #region IStronglyTypedIdOfT_Declaration
    [StronglyTypedId(typeof(Guid))]
    public partial struct OrderId
    {
    }
    #endregion

#nullable enable
    [StronglyTypedId(typeof(bool))]
    private partial struct IdBoolean { }

    [StronglyTypedId(typeof(byte))]
    private partial struct IdByte { }

    [StronglyTypedId(typeof(DateTime))]
    private partial struct IdDateTime { }

    [StronglyTypedId(typeof(DateTimeOffset))]
    private partial struct IdDateTimeOffset { }

    [StronglyTypedId(typeof(decimal))]
    private partial struct IdDecimal { }

    [StronglyTypedId(typeof(double))]
    private partial struct IdDouble { }

    [StronglyTypedId(typeof(Guid))]
    private partial struct IdGuid { }

    [StronglyTypedId(typeof(Guid), GuidGenerationStrategy = GuidGenerationStrategy.Version4)]
    private partial struct IdGuidVersion4 { }

    [StronglyTypedId(typeof(Guid), GuidGenerationStrategy = GuidGenerationStrategy.Version7)]
    private partial struct IdGuidVersion7 { }

    [StronglyTypedId(typeof(Guid), GuidGenerationStrategy = GuidGenerationStrategy.None)]
    private partial struct IdGuidNoNew { }

    [StronglyTypedId(typeof(short))]
    private partial struct IdInt16 { }

    [StronglyTypedId(typeof(int))]
    private partial struct IdInt32 { }

    [StronglyTypedId(typeof(long))]
    private partial struct IdInt64 { }

    [StronglyTypedId(typeof(Int128))]
    private partial struct IdInt128 { }

    [StronglyTypedId(typeof(BigInteger))]
    private partial struct IdBigInteger { }

    [StronglyTypedId(typeof(Half))]
    private partial struct IdHalf { }

    [StronglyTypedId(typeof(sbyte))]
    private partial struct IdSByte { }

    [StronglyTypedId(typeof(float))]
    private partial struct IdSingle { }

    [StronglyTypedId(typeof(string))]
    private partial struct IdString { }

    [StronglyTypedId(typeof(string), GenerateToStringAsRecord = false)]
    private partial struct IdString_RawToString { }

    [StronglyTypedId(typeof(string), StringComparison = StringComparison.OrdinalIgnoreCase)]
    private partial struct IdStringOrdinalIgnoreCase { }

    [StronglyTypedId(typeof(ushort))]
    private partial struct IdUInt16 { }

    [StronglyTypedId(typeof(uint))]
    private partial struct IdUInt32 { }

    [StronglyTypedId(typeof(ulong))]
    private partial struct IdUInt64 { }

    [StronglyTypedId(typeof(UInt128))]
    private partial struct IdUInt128 { }

    [StronglyTypedId(typeof(bool))]
    private sealed partial class IdClassBoolean { }

    [StronglyTypedId(typeof(byte))]
    private sealed partial class IdClassByte { }

    [StronglyTypedId(typeof(DateTime))]
    private sealed partial class IdClassDateTime { }

    [StronglyTypedId(typeof(DateTimeOffset))]
    private sealed partial class IdClassDateTimeOffset { }

    [StronglyTypedId(typeof(decimal))]
    private sealed partial class IdClassDecimal { }

    [StronglyTypedId(typeof(double))]
    private sealed partial class IdClassDouble { }

    [StronglyTypedId(typeof(Guid))]
    private sealed partial class IdClassGuid { }

    [StronglyTypedId(typeof(short))]
    private sealed partial class IdClassInt16 { }

    [StronglyTypedId(typeof(int))]
    private sealed partial class IdClassInt32 { }

    [StronglyTypedId(typeof(long))]
    private sealed partial class IdClassInt64 { }

    [StronglyTypedId(typeof(sbyte))]
    private sealed partial class IdClassSByte { }

    [StronglyTypedId(typeof(float))]
    private sealed partial class IdClassSingle { }

    [StronglyTypedId(typeof(string))]
    private sealed partial class IdClassString { }

    [StronglyTypedId(typeof(ushort))]
    private sealed partial class IdClassUInt16 { }

    [StronglyTypedId(typeof(uint))]
    private sealed partial class IdClassUInt32 { }

    [StronglyTypedId(typeof(ulong))]
    private sealed partial class IdClassUInt64 { }

    [StronglyTypedId(typeof(Half))]
    private sealed partial class IdClassHalf { }

    [StronglyTypedId(typeof(Int128))]
    private sealed partial class IdClassInt128 { }

    [StronglyTypedId(typeof(UInt128))]
    private sealed partial class IdClassUInt128 { }

    [StronglyTypedId(typeof(BigInteger))]
    private sealed partial class IdClassBigInteger { }

    [StronglyTypedId(typeof(int))]
    private partial struct IdCtorDefined
    {
        public IdCtorDefined(int value)
        {
            _value = value;
        }
    }

    [StronglyTypedId(typeof(string))]
    private partial struct IdStringValidated
    {
        private IdStringValidated(string value)
        {
            if (string.IsNullOrEmpty(value))
                throw new ArgumentException("The value cannot be empty", nameof(value));

            _value = value;
        }
    }

    [StronglyTypedId(typeof(int))]
    private partial struct IdInt32Validated
    {
        private IdInt32Validated(int value)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);

            _value = value;
        }
    }

    [StronglyTypedId(typeof(int))]
    private partial struct IdToStringDefined
    {
        public override readonly string ToString() => "";
    }

    [StronglyTypedId(typeof(int))]
    private sealed partial record IdRecordInt32
    {
    }

    [StronglyTypedId(typeof(int))]
    private partial record struct IdRecordStructInt32
    {
    }

    [StronglyTypedId(typeof(int), generateSystemTextJsonConverter: false)]
    private sealed partial record IdRecordInt32WithoutSystemTextJson
    {
    }

    [StronglyTypedId(typeof(int), addCodeGeneratedAttribute: true)]
    private sealed partial record IdInt32WithCodeGeneratedAttribute
    {
    }

    [StronglyTypedId(typeof(int), addCodeGeneratedAttribute: false)]
    private sealed partial record IdInt32WithoutCodeGeneratedAttribute
    {
    }

    [StronglyTypedId(typeof(string))]
    private partial struct IdStringComparable : IComparable<IdStringComparable> { }

    [StronglyTypedId(typeof(string), StringComparison = StringComparison.OrdinalIgnoreCase)]
    private sealed partial class IdStringComparableOrdinalIgnoreCase : IComparable<IdStringComparableOrdinalIgnoreCase> { }

    [StronglyTypedId(typeof(string), StringComparison = StringComparison.OrdinalIgnoreCase)]
    private partial record struct IdStringComparableRecord : IComparable<IdStringComparableRecord> { }

    [StronglyTypedId(typeof(int))]
    private sealed partial class IdInt32Comparable : IComparable
    {
    }

    [StronglyTypedId(typeof(int))]
    private sealed partial class IdInt32ComparableOfT : IComparable<IdInt32ComparableOfT>
    {
    }

    [StronglyTypedId(typeof(int))]
    private partial class IdInt32Base
    {
    }

    [StronglyTypedId(typeof(MongoDB.Bson.ObjectId))]
    private sealed partial class BsonObjectId
    {
    }

    private sealed partial class IdInt32Derived : IdInt32Base
    {
        public IdInt32Derived() : base(0)
        {
        }
    }

    private sealed partial class SampleContainer
    {
        [StronglyTypedId(typeof(int))]
        private readonly partial struct IdInt32Contained
        {
        }
    }

    #region StronglyTypedId_Declaration
    [StronglyTypedId<int>]
    public partial struct ProjectId { }
    #endregion

    #region StronglyTypedId_DeclarationTypeof
    [StronglyTypedId(typeof(int))]
    public partial struct CustomerId { }
    #endregion

    #region StronglyTypedId_Configuration
    [StronglyTypedId(idType: typeof(long),
                     generateSystemTextJsonConverter: true,
                     generateNewtonsoftJsonConverter: true,
                     generateSystemComponentModelTypeConverter: true,
                     generateMongoDBBsonSerialization: true,
                     addCodeGeneratedAttribute: true,
                     GenerateYamlConverter = true,
                     GenerateTomlConverter = true
                     )]
    public partial struct ShipmentId { }
    #endregion

    #region StronglyTypedId_GuidVersion7
    [StronglyTypedId<Guid>(GuidGenerationStrategy = GuidGenerationStrategy.Version7)]
    public partial struct InvoiceId { }
    #endregion

    #region StronglyTypedId_GuidNone
    [StronglyTypedId<Guid>(GuidGenerationStrategy = GuidGenerationStrategy.None)]
    public partial struct ExternalId { } // No New() method is generated
    #endregion

    #region StronglyTypedId_Comparable
    [StronglyTypedId<int>]
    public partial struct Priority : IComparable { }
    #endregion

    #region StronglyTypedId_DeclarationKinds
    [StronglyTypedId<string>]
    public sealed partial class Sku { }

    [StronglyTypedId<long>]
    public partial record struct TrackingNumber { }
    #endregion

    #region StronglyTypedId_Validation
    [StronglyTypedId<int>]
    public partial struct OrderNumber
    {
        // The generator uses this constructor instead of generating one
        private OrderNumber(int value)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            _value = value;
        }
    }
    #endregion

    #region StronglyTypedId_ToStringAsValue
    [StronglyTypedId<int>(GenerateToStringAsRecord = false)]
    public partial struct InvoiceNumber { }
    #endregion

    #region StronglyTypedId_StringComparison
    [StronglyTypedId<string>(StringComparison = StringComparison.OrdinalIgnoreCase)]
    public partial struct CountryCode { }
    #endregion

    #region StronglyTypedId_DisableConverters
    [StronglyTypedId<int>(generateNewtonsoftJsonConverter: false, generateMongoDBBsonSerialization: false, GenerateTomlConverter = false)]
    public partial struct TagId { }
    #endregion

    #region StronglyTypedId_JsonModel
    public sealed record OrderLine(ProductId ProductId, ProjectId ProjectId, int Quantity);
    #endregion

    #region StronglyTypedId_SystemTextJsonSourceGenerationModel
    [System.Text.Json.Serialization.JsonSourceGenerationOptions(RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
    [System.Text.Json.Serialization.JsonSerializable(typeof(OrderLine))]
    internal sealed partial class OrderJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
    #endregion

    #region StronglyTypedId_YamlSourceGenerationModel
    [Meziantou.Framework.Yaml.Serialization.YamlSerializable(typeof(OrderLine))]
    internal sealed partial class OrderYamlContext : Meziantou.Framework.Yaml.Serialization.YamlSerializerContext
    {
        public OrderYamlContext(Meziantou.Framework.Yaml.YamlSerializerOptions options)
            : base(options)
        {
        }
    }
    #endregion

    #region StronglyTypedId_TomlSourceGenerationModel
    [Meziantou.Framework.Toml.Serialization.TomlSerializable(typeof(OrderLine))]
    internal sealed partial class OrderTomlContext : Meziantou.Framework.Toml.Serialization.TomlSerializerContext;
    #endregion

    private sealed class TomlIdContainer
    {
        public IdClassInt32? ClassId { get; set; } = IdClassInt32.FromInt32(1);
        public IdString StringId { get; set; } = IdString.FromString("a");
        public IdInt16 Int16 { get; set; }
        public IdUInt64 UInt64 { get; set; }
        public IdInt128 Int128 { get; set; }
        public IdGuid Guid { get; set; }
        public IdDecimal Decimal { get; set; }
        public IdDateTime DateTime { get; set; }
        public IdDateTime LocalDateTime { get; set; }
        public IdDateTimeOffset DateTimeOffset { get; set; }
    }

    private sealed class HexInt32YamlConverter : Meziantou.Framework.Yaml.Serialization.YamlConverter<int>
    {
        public override int Read(Meziantou.Framework.Yaml.Serialization.YamlReader reader)
        {
            var value = int.Parse(reader.GetScalarValue().AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            reader.Read();
            return value;
        }

        public override void Write(Meziantou.Framework.Yaml.Serialization.YamlWriter writer, int value) => writer.WriteScalar("0x" + value.ToString("X", CultureInfo.InvariantCulture));
    }

    #region StronglyTypedId_ConverterAccessibility
    [StronglyTypedId<int>]
    public partial struct WarehouseId
    {
        // Declare the converter to choose its accessibility. The generator writes the rest of the type.
        internal sealed partial class WarehouseIdJsonConverter;
    }
    #endregion

    #region StronglyTypedId_MongoDBModel
    public sealed class ProjectDocument
    {
        public ProjectId Id { get; set; }
        public string? Name { get; set; }
    }
    #endregion

    #region StronglyTypedId_BindConfigurationModel
    public sealed class ImportOptions
    {
        public ProjectId DefaultProject { get; set; }
        public IList<ProjectId> ArchivedProjects { get; } = [];
    }
    #endregion

    #region StronglyTypedId_EntityFrameworkCoreModel
    public sealed class Project
    {
        public ProjectId Id { get; set; }
        public required string Name { get; set; }
    }

    // Stores a ProjectId as its int value
    public sealed class ProjectIdConverter() : ValueConverter<ProjectId, int>(id => id.Value, value => ProjectId.FromInt32(value));

    public sealed class ProjectsContext(DbContextOptions<ProjectsContext> options) : DbContext(options)
    {
        public DbSet<Project> Projects => Set<Project>();

        protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
        {
            // Applies the converter to every ProjectId property of the model
            configurationBuilder.Properties<ProjectId>().HaveConversion<ProjectIdConverter>();
        }
    }
    #endregion
}
