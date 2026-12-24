using System.Reflection;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework;

internal readonly struct AwaitableInfo
{
    private const BindingFlags Everything = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;
    private const BindingFlags InterfaceMembers = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
    private static readonly MethodInfo INotifyCompletion_OnCompleted = typeof(INotifyCompletion).GetMethod(nameof(INotifyCompletion.OnCompleted), Everything, [typeof(Action)])!;
    private static readonly MethodInfo ICriticalNotifyCompletion_UnsafeOnCompleted = typeof(ICriticalNotifyCompletion).GetMethod(nameof(ICriticalNotifyCompletion.UnsafeOnCompleted), Everything, [typeof(Action)])!;

    public Type AwaiterType { get; }
    public PropertyInfo AwaiterIsCompletedProperty { get; }
    public MethodInfo AwaiterGetResultMethod { get; }
    public MethodInfo AwaiterOnCompletedMethod { get; }
    public MethodInfo? AwaiterUnsafeOnCompletedMethod { get; }
    public Type ResultType { get; }
    public MethodInfo GetAwaiterMethod { get; }

    public AwaitableInfo(
        Type awaiterType,
        PropertyInfo awaiterIsCompletedProperty,
        MethodInfo awaiterGetResultMethod,
        MethodInfo awaiterOnCompletedMethod,
        MethodInfo? awaiterUnsafeOnCompletedMethod,
        Type resultType,
        MethodInfo getAwaiterMethod)
    {
        AwaiterType = awaiterType;
        AwaiterIsCompletedProperty = awaiterIsCompletedProperty;
        AwaiterGetResultMethod = awaiterGetResultMethod;
        AwaiterOnCompletedMethod = awaiterOnCompletedMethod;
        AwaiterUnsafeOnCompletedMethod = awaiterUnsafeOnCompletedMethod;
        ResultType = resultType;
        GetAwaiterMethod = getAwaiterMethod;
    }

    public static bool IsTypeAwaitable(Type type, out AwaitableInfo awaitableInfo)
    {
        // Based on Roslyn code: http://source.roslyn.io/#Microsoft.CodeAnalysis.Workspaces/Shared/Extensions/ISymbolExtensions.cs,db4d48ba694b9347

        // Awaitable must have method matching "object GetAwaiter()"
        var getAwaiterMethod = GetParameterlessMethod(type, "GetAwaiter");

        if (getAwaiterMethod is null)
        {
            awaitableInfo = default;
            return false;
        }

        var awaiterType = getAwaiterMethod.ReturnType;

        // Awaiter must have property matching "bool IsCompleted { get; }"
        var isCompletedProperty = GetBooleanProperty(awaiterType, "IsCompleted");
        if (isCompletedProperty is null)
        {
            awaitableInfo = default;
            return false;
        }

        // Awaiter must implement INotifyCompletion
        var implementsINotifyCompletion = typeof(INotifyCompletion).IsAssignableFrom(awaiterType);
        if (!implementsINotifyCompletion)
        {
            awaitableInfo = default;
            return false;
        }

        // INotifyCompletion supplies a method matching "void OnCompleted(Action action)"
        var onCompletedMethod = INotifyCompletion_OnCompleted;

        // Awaiter optionally implements ICriticalNotifyCompletion
        var implementsICriticalNotifyCompletion = typeof(ICriticalNotifyCompletion).IsAssignableFrom(awaiterType);
        MethodInfo? unsafeOnCompletedMethod = null;
        if (implementsICriticalNotifyCompletion)
        {
            // ICriticalNotifyCompletion supplies a method matching "void UnsafeOnCompleted(Action action)"
            unsafeOnCompletedMethod = ICriticalNotifyCompletion_UnsafeOnCompleted;
        }

        // Awaiter must have method matching "void GetResult" or "T GetResult()"
        var getResultMethod = GetParameterlessMethod(awaiterType, "GetResult");
        if (getResultMethod is null)
        {
            awaitableInfo = default;
            return false;
        }

        awaitableInfo = new AwaitableInfo(
            awaiterType,
            isCompletedProperty,
            getResultMethod,
            onCompletedMethod,
            unsafeOnCompletedMethod,
            getResultMethod.ReturnType,
            getAwaiterMethod);
        return true;
    }

    [UnconditionalSuppressMessage("Trimmer", "IL2070", Justification = "Reflecting over the async Task types contract")]
    private static MethodInfo? GetParameterlessMethod(Type type, string name)
    {
        return type.GetMethod(name, Everything, Type.EmptyTypes)
            ?? FindInheritedInterfaceMember(type, interfaceType => interfaceType.GetMethod(name, InterfaceMembers, Type.EmptyTypes) is { IsPrivate: false } method ? method : null);
    }

    [UnconditionalSuppressMessage("Trimmer", "IL2070", Justification = "Reflecting over the async Task types contract")]
    private static PropertyInfo? GetBooleanProperty(Type type, string name)
    {
        return GetProperty(type, Everything)
            ?? FindInheritedInterfaceMember(type, interfaceType => GetProperty(interfaceType, InterfaceMembers) is { GetMethod.IsPrivate: false } property ? property : null);

        PropertyInfo? GetProperty(Type declaringType, BindingFlags bindingFlags)
            => declaringType.GetProperty(name, bindingFlags, binder: null, returnType: typeof(bool), types: Type.EmptyTypes, modifiers: null);
    }

    // Reflection does not return the members that an interface inherits from its base interfaces. As the C# compiler does,
    // ignore the members hidden by a more derived interface, and find nothing when several members remain.
    [UnconditionalSuppressMessage("Trimmer", "IL2070", Justification = "Reflecting over the async Task types contract")]
    [UnconditionalSuppressMessage("Trimmer", "IL2075", Justification = "Reflecting over the async Task types contract")]
    private static TMember? FindInheritedInterfaceMember<TMember>(Type type, Func<Type, TMember?> getMember)
        where TMember : MemberInfo
    {
        if (!type.IsInterface)
            return null;

        var members = new List<TMember>();
        foreach (var interfaceType in type.GetInterfaces())
        {
            if (getMember(interfaceType) is { } member)
            {
                members.Add(member);
            }
        }

        var visibleMembers = members.Where(member => !members.Exists(other => other.DeclaringType!.GetInterfaces().Contains(member.DeclaringType))).ToArray();
        return visibleMembers is [var visibleMember] ? visibleMember : null;
    }
}
