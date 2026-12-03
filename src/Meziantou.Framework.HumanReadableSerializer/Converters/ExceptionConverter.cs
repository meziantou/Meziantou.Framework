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

        if (IncludeStackTrace)
        {
            WriteStackTrace(writer, exception, members);
        }

        writer.EndObject();
    }

    // The frames are written without their file path and line number, which depend on the machine and change with every edit of the source file
    private static void WriteStackTrace(HumanReadableTextWriter writer, Exception exception, HumanReadableMemberInfo[] members)
    {
        var member = Array.Find(members, member => member.Name == nameof(Exception.StackTrace));
        if (member is null || !member.TryGetValue(exception, out var value) || value is null)
            return;

        var stackTrace = new StackTrace(exception, fNeedFileInfo: false).ToString();
        var lines = stackTrace.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length is 0)
            return;

        writer.WritePropertyName(nameof(Exception.StackTrace));
        writer.WriteValue(string.Join('\n', lines));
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
