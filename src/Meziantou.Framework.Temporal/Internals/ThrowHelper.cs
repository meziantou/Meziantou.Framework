using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.Temporal.Core;

/// <summary>
/// The errors of the shared operations of Temporal (common/Temporal). The JavaScript engine throws a RangeError or a
/// TypeError; this package throws an <see cref="ArgumentException"/>: a RangeError is an <see cref="ArgumentOutOfRangeException"/>.
/// </summary>
[SuppressMessage("Design", "MA0015:Specify the parameter name in ArgumentException", Justification = "The operations of the specification do not know the name of the argument of the public method")]
internal static class ThrowHelper
{
    [DoesNotReturn]
    public static void ThrowTypeError(string message) => throw new ArgumentException(message);

    [DoesNotReturn]
    public static T ThrowTypeError<T>(string message) => throw new ArgumentException(message);

    [DoesNotReturn]
    public static void ThrowRangeError(string message) => throw new ArgumentOutOfRangeException(paramName: null, message);

    [DoesNotReturn]
    public static T ThrowRangeError<T>(string message) => throw new ArgumentOutOfRangeException(paramName: null, message);
}
