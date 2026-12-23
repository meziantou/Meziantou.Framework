namespace Meziantou.Framework.Diagnostics.ContextSnapshot.Internals;

/// <summary>
/// The names of the Arm cores. <c>/proc/cpuinfo</c> only has their identifiers on Arm64.
/// </summary>
internal static class ArmCpuNames
{
    /// <summary>Gets the name of a core, or a name made of the identifiers when the core is not known.</summary>
    internal static string GetName(string implementer, string part)
    {
        if (TryParseHexadecimal(implementer, out var implementerId) && TryParseHexadecimal(part, out var partId))
        {
            var name = GetKnownName(implementerId, partId);
            if (name is not null)
                return name;
        }

        return $"CPU implementer {implementer}, part {part}";
    }

    // The identifiers come from the MIDR_EL1 register. The names are the ones of lscpu:
    // https://github.com/util-linux/util-linux/blob/master/sys-utils/lscpu-arm.c
    private static string? GetKnownName(int implementer, int part)
    {
        return (implementer, part) switch
        {
            (0x41, 0xd02) => "Cortex-A34",
            (0x41, 0xd03) => "Cortex-A53",
            (0x41, 0xd04) => "Cortex-A35",
            (0x41, 0xd05) => "Cortex-A55",
            (0x41, 0xd06) => "Cortex-A65",
            (0x41, 0xd07) => "Cortex-A57",
            (0x41, 0xd08) => "Cortex-A72",
            (0x41, 0xd09) => "Cortex-A73",
            (0x41, 0xd0a) => "Cortex-A75",
            (0x41, 0xd0b) => "Cortex-A76",
            (0x41, 0xd0c) => "Neoverse-N1",
            (0x41, 0xd0d) => "Cortex-A77",
            (0x41, 0xd0e) => "Cortex-A76AE",
            (0x41, 0xd40) => "Neoverse-V1",
            (0x41, 0xd41) => "Cortex-A78",
            (0x41, 0xd42) => "Cortex-A78AE",
            (0x41, 0xd43) => "Cortex-A65AE",
            (0x41, 0xd44) => "Cortex-X1",
            (0x41, 0xd46) => "Cortex-A510",
            (0x41, 0xd47) => "Cortex-A710",
            (0x41, 0xd48) => "Cortex-X2",
            (0x41, 0xd49) => "Neoverse-N2",
            (0x41, 0xd4a) => "Neoverse-E1",
            (0x41, 0xd4b) => "Cortex-A78C",
            (0x41, 0xd4c) => "Cortex-X1C",
            (0x41, 0xd4d) => "Cortex-A715",
            (0x41, 0xd4e) => "Cortex-X3",
            (0x41, 0xd4f) => "Neoverse-V2",
            (0x41, 0xd80) => "Cortex-A520",
            (0x41, 0xd81) => "Cortex-A720",
            (0x41, 0xd82) => "Cortex-X4",
            (0x41, 0xd83) => "Neoverse-V3AE",
            (0x41, 0xd84) => "Neoverse-V3",
            (0x41, 0xd85) => "Cortex-X925",
            (0x41, 0xd87) => "Cortex-A725",
            (0x41, 0xd8e) => "Neoverse-N3",
            (0x41, 0xd8f) => "Cortex-A320",
            (0x6d, 0xd49) => "Azure-Cobalt-100",
            (0xc0, 0xac3) => "Ampere-1",
            (0xc0, 0xac4) => "Ampere-1a",
            _ => null,
        };
    }

    private static bool TryParseHexadecimal(string value, out int result)
    {
        result = 0;
        return value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(value.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out result);
    }
}
