#pragma warning disable MA0048 // File name must match type name
using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.FeatureSwitchSmoke;

internal sealed class SmokeSettings
{
    public string Name { get; set; } = "default";

    public bool Enabled { get; set; }
}

internal sealed class SmokeHolder
{
    [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
    public SmokeSettings Settings { get; } = new();

    [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
    public List<SmokeSettings> Items { get; } = [new() { Name = "a" }];
}

[YamlSerializable(typeof(SmokeHolder))]
internal sealed partial class SmokeContext : YamlSerializerContext
{
}
