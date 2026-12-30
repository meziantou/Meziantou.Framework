using System.Runtime.CompilerServices;
using Meziantou.Framework.Pdf;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.PdfRendering;

/// <summary>
/// The PDF functions of the gradients of a document, created once for the shapes that share them. The shaders of the shapes painted
/// with the same gradient have the same array of stops in a page; each page has its own arrays, whose stops are compared once.
/// </summary>
internal sealed partial class GradientFunctionCache
{
    private readonly Dictionary<(GradientStop[] Stops, bool IsPremultiplied), GradientFunctions> _functionsByArray = new(new KeyComparer(byReference: true));
    private readonly Dictionary<(GradientStop[] Stops, bool IsPremultiplied), GradientFunctions> _functionsByStops = new(new KeyComparer(byReference: false));

    /// <summary>Returns the functions of the stops of a gradient, which has at least one stop.</summary>
    public GradientFunctions Get(GradientShader gradient)
    {
        var key = (gradient.Stops, gradient.InterpolatesPremultiplied);
        if (!_functionsByArray.TryGetValue(key, out var functions))
        {
            if (!_functionsByStops.TryGetValue(key, out functions))
            {
                functions = GradientFunctions.Create(ConvertStops(gradient));
                _functionsByStops.Add(key, functions);
            }

            _functionsByArray.Add(key, functions);
        }

        return functions;
    }

    /// <summary>Compares the stops, which never change, by the reference of their array or by their values.</summary>
    private sealed class KeyComparer(bool byReference) : IEqualityComparer<(GradientStop[] Stops, bool IsPremultiplied)>
    {
        public bool Equals((GradientStop[] Stops, bool IsPremultiplied) x, (GradientStop[] Stops, bool IsPremultiplied) y)
            => x.IsPremultiplied == y.IsPremultiplied && (ReferenceEquals(x.Stops, y.Stops) || (!byReference && x.Stops.AsSpan().SequenceEqual(y.Stops)));

        public int GetHashCode((GradientStop[] Stops, bool IsPremultiplied) obj)
        {
            if (byReference)
                return HashCode.Combine(RuntimeHelpers.GetHashCode(obj.Stops), obj.IsPremultiplied);

            var hash = new HashCode();
            hash.Add(obj.IsPremultiplied);
            foreach (var stop in obj.Stops)
            {
                hash.Add(stop);
            }

            return hash.ToHashCode();
        }
    }
}
