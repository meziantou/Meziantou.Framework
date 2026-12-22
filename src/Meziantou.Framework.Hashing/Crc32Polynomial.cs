using ArmCrc32 = System.Runtime.Intrinsics.Arm.Crc32;

namespace Meziantou.Framework.Hashing;

/// <summary>The polynomial of CRC-32 (ISO 3309): only Arm64 processors have instructions for it.</summary>
internal readonly struct Crc32Polynomial : ICrc32Polynomial
{
    public static uint Polynomial => 0x04C11DB7;

    public static bool IsSupported => ArmCrc32.Arm64.IsSupported;

    public static uint Compute(uint crc, ulong value) => ArmCrc32.Arm64.ComputeCrc32(crc, value);

    public static uint Compute(uint crc, byte value) => ArmCrc32.ComputeCrc32(crc, value);
}
