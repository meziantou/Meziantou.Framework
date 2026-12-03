using System.Diagnostics;
using System.Reflection;
using Meziantou.Framework.HumanReadable.Utils;

namespace Meziantou.Framework.HumanReadable.Converters;

// Writes an exception without the members that depend on the machine, the build or the runtime: the stack trace
// (file paths, line numbers, and frames that change with inlining and compiler-generated names), TargetSite, Source, HResult and HelpLink.
internal sealed class ExceptionConverter : HumanReadableConverter
{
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
            if (ExceptionMemberNames.Contains(member.Name))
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

        writer.EndObject();
    }

    private static void WriteMember(HumanReadableTextWriter writer, Exception exception, HumanReadableMemberInfo[] members, string name, HumanReadableSerializerOptions options)
    {
        foreach (var member in members)
        {
            if (member.Name == name)
            {
                WriteMember(writer, exception, member, options);
                return;
            }
        }
    }

    private static void WriteMember(HumanReadableTextWriter writer, Exception exception, HumanReadableMemberInfo member, HumanReadableSerializerOptions options)
    {
        if (!member.TryGetValue(exception, out var memberValue))
            return;

        writer.WritePropertyName(member.Name);
        member.WriteValue(writer, memberValue, options);
    }
}
