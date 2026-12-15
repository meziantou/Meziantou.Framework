namespace Meziantou.Framework.Globalization.Cldr;

internal static class CldrLazy
{
    /// <summary>Sets a field once: the first value stored wins, and every thread gets it.</summary>
    public static T InitializeOnce<T>(ref T? field, T value)
        where T : class
    {
        return Interlocked.CompareExchange(ref field, value, comparand: null) ?? value;
    }
}
