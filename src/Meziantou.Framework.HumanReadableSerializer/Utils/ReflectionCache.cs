using System.Reflection;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.HumanReadable.Utils;

// Reading custom attributes is slow, and most types and members have none of the attributes the serializer looks for.
// The answers do not depend on the options, so they are shared by all instances. Each serialization with new options
// (e.g. a snapshot test with its own settings) would otherwise read them again.
// The weak tables do not keep the types alive, so collectible assemblies can still be unloaded.
internal static class ReflectionCache
{
    private static readonly object True = true;
    private static readonly object False = false;
    private static readonly ConditionalWeakTable<MemberInfo, object> MembersWithHumanReadableAttribute = [];

    // Returns false when neither the type nor its interfaces declare the attribute. Interfaces are included because
    // the serializer reads the attributes they declare, even though they are not inherited.
    public static bool MayHaveAttribute<T>(Type type)
        where T : Attribute
    {
        return TypeCache<T>.MayHaveAttribute(type);
    }

    // Returns false when the member has no attribute derived from HumanReadableAttribute.
    // Attribute.IsDefined also reads the properties a property overrides (PropertyInfo.IsDefined ignores inherit),
    // as the serializer reads their attributes too.
    public static bool MayHaveHumanReadableAttribute(MemberInfo member)
    {
        return (bool)MembersWithHumanReadableAttribute.GetValue(member, static member => Attribute.IsDefined(member, typeof(HumanReadableAttribute), inherit: true) ? True : False);
    }

    private static class TypeCache<T>
        where T : Attribute
    {
        private static readonly ConditionalWeakTable<Type, object> Cache = [];

        public static bool MayHaveAttribute(Type type)
        {
            return (bool)Cache.GetValue(type, static type => HasAttribute(type) ? True : False);

            static bool HasAttribute(Type type)
            {
                if (type.IsDefined(typeof(T), inherit: true))
                    return true;

                foreach (var iface in type.GetInterfaces())
                {
                    if (iface.IsDefined(typeof(T), inherit: false))
                        return true;
                }

                return false;
            }
        }
    }
}
