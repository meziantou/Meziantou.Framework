namespace Meziantou.Framework.Yaml.Serialization;

internal static class YamlSerializerFeatureSwitches
{
    internal const string ReflectionSwitchName = "Meziantou.Framework.Yaml.YamlSerializer.IsReflectionEnabledByDefault";

    // The guards read YamlSerializer.IsReflectionEnabledByDefault, which is the feature switch the trimmer substitutes
    public static bool IsReflectionEnabledByDefault
        => !AppContext.TryGetSwitch(ReflectionSwitchName, out var enabled) || enabled;
}
