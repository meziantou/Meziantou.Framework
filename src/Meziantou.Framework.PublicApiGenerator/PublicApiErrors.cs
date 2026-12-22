namespace Meziantou.Framework.PublicApiGenerator;

/// <summary>Tells the errors caused by the inputs from the defects of the generator. It is shared by the MSBuild task and the command-line tool.</summary>
[SuppressMessage("Design", "MA0182:Avoid unused internal types", Justification = "Used by the MSBuild task and the command-line tool")]
internal static class PublicApiErrors
{
    /// <summary>Gets the message to show for an exception caused by an input, such as a missing file, a file that is not an assembly or an unsupported target framework.</summary>
    public static bool TryGetMessage(Exception exception, [NotNullWhen(true)] out string? message)
    {
        message = exception switch
        {
            // The name of the parameter is meaningless for the user
            ArgumentException { ParamName: { Length: > 0 } parameterName } => exception.Message.Replace(" (Parameter '" + parameterName + "')", "", StringComparison.Ordinal),
            ArgumentException or InvalidOperationException and not ObjectDisposedException or BadImageFormatException or IOException or UnauthorizedAccessException or NotSupportedException => exception.Message,
            _ => null,
        };
        return message is not null;
    }
}
