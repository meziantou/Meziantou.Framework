using System.Runtime.Intrinsics.X86;
using ArmCrc32 = System.Runtime.Intrinsics.Arm.Crc32;

namespace Meziantou.Framework.Hashing;

/// <summary>The polynomial of CRC-32C (Castagnoli): Arm64 and x64 processors have instructions for it.</summary>
internal readonly struct Crc32CPolynomial : ICrc32Polynomial
{
    public static uint Polynomial => 0x1EDC6F41;

    public static bool IsSupported => ArmCrc32.Arm64.IsSupported || Sse42.X64.IsSupported;

    public static uint Compute(uint crc, ulong value) => ArmCrc32.Arm64.IsSupported ? ArmCrc32.Arm64.ComputeCrc32C(crc, value) : (uint)Sse42.X64.Crc32(crc, value);

    public static uint Compute(uint crc, byte value) => ArmCrc32.IsSupported ? ArmCrc32.ComputeCrc32C(crc, value) : Sse42.Crc32(crc, value);
}
