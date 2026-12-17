using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Layout;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the coordinates of the areas of the image maps (the rules for parsing a list of floating-point numbers): the
/// numbers are finite, there is at most one number per character, and the list of the numbers serialized again is parsed to the
/// same numbers.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int ImageMapCoordsMaxLength = 4096;

    private static string[] ImageMapCoordsTokens => [",", ";", " ", "\t", "-", "+", ".", "e", "E", "e-", "1e400", "0", "9", "x"];

    [FuzzTarget("webplatform-image-map-coords", MaxLength = ImageMapCoordsMaxLength)]
    [FuzzSeedSource(nameof(GetImageMapCoordsSeeds))]
    [FuzzDictionary(nameof(ImageMapCoordsTokens))]
    internal static void WebplatformImageMapCoords(string text)
    {
        var numbers = ImageMaps.ParseListOfFloatingPointNumbers(text);
        FuzzAssert.True(numbers.Count <= text.Length, $"{numbers.Count} numbers in {text.Length} characters");
        var serialized = new StringBuilder();
        foreach (var number in numbers)
        {
            FuzzAssert.True(double.IsFinite(number), $"The number {number} is not finite");
            serialized.Append(number.ToString("R", CultureInfo.InvariantCulture)).Append(',');
        }

        var again = ImageMaps.ParseListOfFloatingPointNumbers(serialized.ToString());
        FuzzAssert.Equal(numbers.Count, again.Count, $"The serialization of the numbers of '{text}' has another count");
        for (var i = 0; i < numbers.Count; i++)
        {
            FuzzAssert.True(numbers[i].Equals(again[i]), $"The number {numbers[i]} is parsed again as {again[i]}");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetImageMapCoordsSeeds()
    {
        string[] values = ["0,0,10,10", "0;0 10,10", "+0,-.5e1x,1e1,10.9", "0,0,1e400,10", "a,0,10,10", "0,0,10", "1e-400,-0,1.5E+3"];
        for (var i = 0; i < values.Length; i++)
        {
            yield return ("image-map-coords-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(values[i]));
        }
    }
}
