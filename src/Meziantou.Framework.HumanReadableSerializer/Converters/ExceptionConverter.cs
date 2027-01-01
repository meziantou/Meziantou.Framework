using System.Diagnostics;
using System.Reflection;
using Meziantou.Framework.HumanReadable.Utils;

namespace Meziantou.Framework.HumanReadable.Converters;

// Writes an exception without the members that depend on the machine or the build: TargetSite, Source, HResult and HelpLink.
// The stack trace is optional, and written without the file paths and line numbers of its frames.
internal sealed class ExceptionConverter(bool includeStackTrace) : HumanReadableConverter
{
    public bool IncludeStackTrace { get; } = includeStackTrace;

    private static readonly HashSet<string> ExceptionMemberNames = new(StringComparer.Ordinal)
    {
        nameof(Exception.Data),
        nameof(Exception.HelpLink),
        nameof(Exception.HResult),
        nameof(Exception.InnerException),
        nameof(Exception.Message),
        nameof(Exception.Source),
        nameof(Exception.StackTrace),
        nameof(Exception.TargetSite),
    };

    // TargetInvocationException is unwrapped by the default TargetInvocationExceptionConverter
    public override bool CanConvert(Type type) => typeof(Exception).IsAssignableFrom(type) && !typeof(TargetInvocationException).IsAssignableFrom(type);

    public override void WriteValue(HumanReadableTextWriter writer, object? value, Type valueType, HumanReadableSerializerOptions options)
    {
        Debug.Assert(value is Exception);
        var exception = (Exception)value;

        writer.StartObject();
        writer.WritePropertyName("Type");
        writer.WriteValue(TypeUtils.GetHumanDisplayName(exception.GetType()));

        var members = options.GetMembers(exception.GetType());
        WriteMember(writer, exception, members, nameof(Exception.Message), options);
        foreach (var member in members)
        {
            if (GetExceptionMemberName(member) is not null)
                continue;

            WriteMember(writer, exception, member, options);
        }

        if (exception.Data is { Count: > 0 })
        {
            WriteMember(writer, exception, members, nameof(Exception.Data), options);
        }

        // The InnerExceptions property of an AggregateException already contains the first inner exception
        if (exception.InnerException is not null && exception is not AggregateException)
        {
            WriteMember(writer, exception, members, nameof(Exception.InnerException), options);
        }

        if (IncludeStackTrace)
        {
            WriteStackTrace(writer, exception, members, options);
        }

        writer.EndObject();
    }

    // Returns the name of the member of Exception that a member stands for, or null for a custom member. The declared name is used, as the output name can be changed.
    // A member of a derived type that hides one of Exception with `new` stands for it too, unless it has its own output name.
    private static string? GetExceptionMemberName(HumanReadableMemberInfo member)
    {
        var name = member.Member.Name;
        if (!ExceptionMemberNames.Contains(name))
            return null;

        return member.Name == name || IsDeclaredByException(member.Member) ? name : null;
    }

    private static bool IsDeclaredByException(MemberInfo member)
        => member is PropertyInfo { GetMethod: { } getMethod } && getMethod.GetBaseDefinition().DeclaringType == typeof(Exception);

    // The frames are written without their file path and line number, which depend on the machine and change with every edit of the source file
    private static void WriteStackTrace(HumanReadableTextWriter writer, Exception exception, HumanReadableMemberInfo[] members, HumanReadableSerializerOptions options)
    {
        var member = Array.Find(members, member => GetExceptionMemberName(member) is nameof(Exception.StackTrace));
        if (member is null || !member.TryGetValue(exception, options, out var value) || value is null)
            return;

        var stackTrace = new StackTrace(exception, fNeedFileInfo: false).ToString();
        var lines = stackTrace.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length is 0)
            return;

        writer.WritePropertyName(member.Name);
        writer.WriteValue(string.Join('\n', lines));
    }

    private static void WriteMember(HumanReadableTextWriter writer, Exception exception, HumanReadableMemberInfo[] members, string name, HumanReadableSerializerOptions options)
    {
        foreach (var member in members)
        {
            if (GetExceptionMemberName(member) == name)
            {
                WriteMember(writer, exception, member, options);
                return;
            }
        }
    }

    private static void WriteMember(HumanReadableTextWriter writer, Exception exception, HumanReadableMemberInfo member, HumanReadableSerializerOptions options)
    {
        if (!member.TryGetValue(exception, options, out var memberValue))
            return;

        writer.WritePropertyName(member.Name);
        member.WriteValue(writer, memberValue, options);
    }
}
