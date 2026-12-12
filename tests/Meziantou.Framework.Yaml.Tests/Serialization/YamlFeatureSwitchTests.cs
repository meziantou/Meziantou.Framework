using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using TestUtilities;

namespace Meziantou.Framework.Yaml.Tests.Serialization;
public sealed class YamlFeatureSwitchTests
{
    [Fact]
    public void Assembly_DefinesReflectionFeatureSwitch()
    {
        var featureSwitchName = GetReflectionFeatureSwitchName(typeof(YamlSerializer).Assembly);
        Assert.Equal("Meziantou.Framework.Yaml.YamlSerializer.IsReflectionEnabledByDefault", featureSwitchName);
    }

    // The trimmer substitutes the property marked with FeatureSwitchDefinitionAttribute when the switch is set
    internal static string? GetReflectionFeatureSwitchName(Assembly assembly)
    {
        var type = assembly.GetType("Meziantou.Framework.Yaml.YamlSerializer", throwOnError: true)!;
        var property = type.GetProperty(nameof(YamlSerializer.IsReflectionEnabledByDefault), BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(property);

        return property.GetCustomAttribute<FeatureSwitchDefinitionAttribute>()?.SwitchName;
    }

    [Fact]
    public void ReflectionSwitch_DisablesReflectionButKeepsUntypedContainersWorking()
    {
        var smokeDll = OutputPathHelper.GetOutputDirectory("Meziantou.Framework.Yaml.FeatureSwitchSmoke");
        //var smokeDll = Path.Combine(root, "artifacts", "bin", "Meziantou.Framework.Yaml.FeatureSwitchSmoke", "debug_net10.0", "Meziantou.Framework.Yaml.FeatureSwitchSmoke.dll");

        Assert.True(File.Exists(smokeDll), $"Missing smoke executable at {smokeDll}.");

        var startInfo = new ProcessStartInfo("dotnet", $"\"{smokeDll}\"")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        startInfo.Environment["DOTNET_NOLOGO"] = "1";

        using var process = Process.Start(startInfo);
        Assert.NotNull(process);
        process.WaitForExit(30_000);

        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();

        if (process.ExitCode != 0)
        {
            Assert.Fail($"Smoke executable failed with exit code {process.ExitCode}.{Environment.NewLine}stdout:{Environment.NewLine}{output}{Environment.NewLine}stderr:{Environment.NewLine}{error}");
        }
    }
}
