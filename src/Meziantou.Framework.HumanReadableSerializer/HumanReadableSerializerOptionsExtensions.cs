using System.Linq.Expressions;
using System.Reflection;
using Meziantou.Framework.HumanReadable.Converters;

namespace Meziantou.Framework.HumanReadable;

/// <summary>Provides extension methods for <see cref="HumanReadableSerializerOptions"/>.</summary>
public static class HumanReadableSerializerOptionsExtensions
{
    /// <summary>Configures the options to ignore members that throw any exception when accessed.</summary>
    /// <param name="options">The serialization options.</param>
    public static void IgnoreMembersThatThrow(this HumanReadableSerializerOptions options)
    {
        IgnoreMembersThatThrow(options, typeof(Exception));
    }

    /// <summary>Configures the options to ignore members that throw an exception of the specified type when accessed.</summary>
    /// <typeparam name="T">The type of exception to ignore.</typeparam>
    /// <param name="options">The serialization options.</param>
    public static void IgnoreMembersThatThrow<T>(this HumanReadableSerializerOptions options)
    {
        IgnoreMembersThatThrow(options, typeof(T));
    }

    /// <summary>Configures the options to ignore members that throw an exception of the specified type when accessed.</summary>
    /// <param name="options">The serialization options.</param>
    /// <param name="exceptionType">The type of exception to ignore.</param>
    public static void IgnoreMembersThatThrow(this HumanReadableSerializerOptions options, Type exceptionType)
    {
        options.AddPropertyAttribute(type => true, new HumanReadableIgnoreAttribute()
        {
            Condition = HumanReadableIgnoreCondition.Custom,
            CustomCondition = data =>
            {
                if (data.Exception is null)
                    return false;

                return exceptionType.IsAssignableFrom(data.Exception.GetType());
            },
        });
    }

    /// <summary>Configures the options to ignore the specified member.</summary>
    /// <typeparam name="T">The type containing the member.</typeparam>
    /// <param name="options">The serialization options.</param>
    /// <param name="member">An expression identifying the member to ignore, such as <c>x =&gt; x.Name</c>, or several members, such as <c>x =&gt; new { x.Name, x.Age }</c>.</param>
    /// <remarks>See <see cref="HumanReadableSerializerOptions.AddAttribute{T}(Expression{Func{T, object}}, HumanReadableAttribute)"/> for the types the member is ignored on.</remarks>
    public static void IgnoreMember<T>(this HumanReadableSerializerOptions options, Expression<Func<T, object>> member)
    {
        options.AddAttribute(member, new HumanReadableIgnoreAttribute());
    }

    /// <summary>Configures the options to ignore the specified member by name.</summary>
    /// <typeparam name="T">The type containing the member.</typeparam>
    /// <param name="options">The serialization options.</param>
    /// <param name="memberName">The name of the member to ignore.</param>
    public static void IgnoreMember<T>(this HumanReadableSerializerOptions options, string memberName)
    {
        IgnoreMember(options, typeof(T), memberName);
    }

    /// <summary>Configures the options to ignore the specified member by name.</summary>
    /// <param name="options">The serialization options.</param>
    /// <param name="type">The type containing the member.</param>
    /// <param name="memberName">The name of the member to ignore.</param>
    public static void IgnoreMember(this HumanReadableSerializerOptions options, Type type, string memberName)
    {
        options.AddAttribute(type, memberName, new HumanReadableIgnoreAttribute());
    }

    /// <summary>Configures the options to ignore the specified property.</summary>
    /// <param name="options">The serialization options.</param>
    /// <param name="propertyInfo">The property to ignore.</param>
    public static void IgnoreMember(this HumanReadableSerializerOptions options, PropertyInfo propertyInfo)
    {
        options.AddAttribute(propertyInfo, new HumanReadableIgnoreAttribute());
    }

    /// <summary>Configures the options to ignore the specified field.</summary>
    /// <param name="options">The serialization options.</param>
    /// <param name="fieldInfo">The field to ignore.</param>
    public static void IgnoreMember(this HumanReadableSerializerOptions options, FieldInfo fieldInfo)
    {
        options.AddAttribute(fieldInfo, new HumanReadableIgnoreAttribute());
    }

    /// <summary>Configures the options to ignore multiple members by name.</summary>
    /// <typeparam name="T">The type containing the members.</typeparam>
    /// <param name="options">The serialization options.</param>
    /// <param name="memberNames">The names of the members to ignore.</param>
    public static void IgnoreMember<T>(this HumanReadableSerializerOptions options, params string[] memberNames)
    {
        IgnoreMember(options, typeof(T), memberNames);
    }

    /// <summary>Configures the options to ignore multiple members by name.</summary>
    /// <param name="options">The serialization options.</param>
    /// <param name="type">The type containing the members.</param>
    /// <param name="memberNames">The names of the members to ignore.</param>
    public static void IgnoreMember(this HumanReadableSerializerOptions options, Type type, params string[] memberNames)
    {
        foreach (var memberName in memberNames)
        {
            options.AddAttribute(type, memberName, new HumanReadableIgnoreAttribute());
        }
    }

    /// <summary>Configures the options to ignore all members with the specified type.</summary>
    /// <typeparam name="T">The type of members to ignore.</typeparam>
    /// <param name="options">The serialization options.</param>
    public static void IgnoreMembersWithType<T>(this HumanReadableSerializerOptions options)
    {
        IgnoreMembersWithType(options, typeof(T));
    }

    /// <summary>Configures the options to ignore all members with the specified type.</summary>
    /// <param name="options">The serialization options.</param>
    /// <param name="type">The type of members to ignore.</param>
    public static void IgnoreMembersWithType(this HumanReadableSerializerOptions options, Type type)
    {
        options.AddPropertyAttribute(property => type.IsAssignableFrom(property.PropertyType), new HumanReadableIgnoreAttribute());
        options.AddFieldAttribute(field => type.IsAssignableFrom(field.FieldType), new HumanReadableIgnoreAttribute());
    }

    /// <summary>Configures the options to write exceptions without the members that depend on the machine.</summary>
    /// <param name="options">The serialization options.</param>
    /// <returns>The serialization options.</returns>
    /// <remarks>
    /// <para>
    /// An exception is written as its <c>Type</c>, its <see cref="Exception.Message"/>, the members declared by the derived types (for example <see cref="ArgumentException.ParamName"/>
    /// or <see cref="AggregateException.InnerExceptions"/>), its <see cref="Exception.Data"/> when it is not empty, and its <see cref="Exception.InnerException"/>.
    /// </para>
    /// <para>
    /// The stack trace is not written: its frames change with the build configuration, as the JIT inlines methods in Release builds, and with the runtime version.
    /// Use <see cref="AddExceptionConverter(HumanReadableSerializerOptions, bool)"/> to write it. <see cref="Exception.TargetSite"/>, <see cref="Exception.Source"/>,
    /// <see cref="Exception.HResult"/> and <see cref="Exception.HelpLink"/> are not written.
    /// </para>
    /// <para>A later call replaces the configuration of the previous calls.</para>
    /// </remarks>
    public static HumanReadableSerializerOptions AddExceptionConverter(this HumanReadableSerializerOptions options) => AddExceptionConverter(options, includeStackTrace: false);

    /// <summary>Configures the options to write exceptions without the members that depend on the machine.</summary>
    /// <param name="options">The serialization options.</param>
    /// <param name="includeStackTrace">Whether to write the stack trace, without the file paths and line numbers of its frames.</param>
    /// <returns>The serialization options.</returns>
    /// <remarks>
    /// <para>
    /// The frames of the stack trace are written without their file path and line number, so the output does not depend on the machine.
    /// They still depend on the build configuration, as the JIT inlines methods in Release builds, and on the runtime version.
    /// </para>
    /// <para>A later call replaces the configuration of the previous calls.</para>
    /// </remarks>
    public static HumanReadableSerializerOptions AddExceptionConverter(this HumanReadableSerializerOptions options, bool includeStackTrace)
    {
        ArgumentNullException.ThrowIfNull(options);

        options.VerifyMutable();
        for (var i = options.Converters.Count - 1; i >= 0; i--)
        {
            if (options.Converters[i] is ExceptionConverter)
            {
                options.Converters.RemoveAt(i);
            }
        }

        options.Converters.Add(new ExceptionConverter(includeStackTrace));
        return options;
    }
}
