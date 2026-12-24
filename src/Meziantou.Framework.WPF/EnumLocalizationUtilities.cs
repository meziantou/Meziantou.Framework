using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Reflection;

namespace Meziantou.Framework.WPF;

internal static class EnumLocalizationUtilities
{
    private static readonly ConcurrentDictionary<Type, LocalizedEnumValueCollection> EnumsCache = new();

    public static LocalizedEnumValueCollection GetEnumLocalization(Type type)
    {
        return EnumsCache.GetOrAdd(type, CreateEnumLocalization);
    }

    /// <summary>Returns the values of an enum, without the duplicates that <see cref="Enum.GetValues(Type)"/> returns when multiple members have the same value.</summary>
    /// <returns>An array whose element type is the enum type.</returns>
    public static Array GetDistinctValues(Type type)
    {
        var values = Enum.GetValues(type).Cast<object>().Distinct().ToArray();
        var result = Array.CreateInstance(type, values.Length);
        Array.Copy(values, result, values.Length);
        return result;
    }

    private static LocalizedEnumValueCollection CreateEnumLocalization(Type type)
    {
        // Enum.ToString() does not specify which name it returns when multiple members have the same value.
        // GetFields returns the members in the order of their declaration, so the first declared member with a display name
        // is used, or the first declared member when none of them has a display name.
        var members = new Dictionary<object, (string Name, DisplayAttribute? DisplayAttribute)>();
        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            var value = field.GetValue(obj: null)!;
            var displayAttribute = field.GetCustomAttribute<DisplayAttribute>();
            if (!members.TryGetValue(value, out var member) || (member.DisplayAttribute?.Name is null && displayAttribute?.Name is not null))
            {
                members[value] = (field.Name, displayAttribute);
            }
        }

        var result = new List<LocalizedEnumValue>(members.Count);
        foreach (Enum enumValue in GetDistinctValues(type))
        {
            var (memberName, displayAttribute) = members[enumValue];
            result.Add(new LocalizedEnumValue(enumValue, memberName, displayAttribute));
        }

        return new LocalizedEnumValueCollection(result);
    }
}
