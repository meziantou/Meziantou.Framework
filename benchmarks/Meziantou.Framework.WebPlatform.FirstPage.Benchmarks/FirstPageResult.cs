using System.Globalization;

namespace Meziantou.Framework.WebPlatform.FirstPage.Benchmarks;

/// <summary>What a process measured. The times are in milliseconds.</summary>
/// <param name="FirstPage">The time of the first page.</param>
/// <param name="JitTime">The time that the JIT compiler spent for the first page, on all the threads.</param>
/// <param name="CompiledMethods">The methods that the JIT compiler compiled for the first page.</param>
/// <param name="AllocatedBytes">The bytes allocated by the first page, on all the threads.</param>
/// <param name="SecondPage">The time of the same page, rendered again.</param>
/// <param name="WholeProcess">The time from the start of the process to its end.</param>
internal sealed record FirstPageResult(double FirstPage, double JitTime, double CompiledMethods, double AllocatedBytes, double SecondPage, double WholeProcess = 0)
{
    public string Format() => string.Create(CultureInfo.InvariantCulture, $"{FirstPage};{JitTime};{CompiledMethods};{AllocatedBytes};{SecondPage}");

    public static FirstPageResult Parse(string text)
    {
        var values = text.Split(';').Select(value => double.Parse(value, CultureInfo.InvariantCulture)).ToArray();
        return new FirstPageResult(values[0], values[1], values[2], values[3], values[4]);
    }
}
