using System.Diagnostics;

namespace Meziantou.Framework.Compression.Internals.IO;

internal static class ValueTaskExtensions
{
    /// <summary>Gets the exception of a method that has a synchronous mode, called in this mode: the task is completed.</summary>
    public static void GetCompletedResult(this ValueTask task)
    {
        Debug.Assert(task.IsCompleted, "The method did not complete synchronously");
        task.GetAwaiter().GetResult();
    }

    /// <summary>Gets the result of a method that has a synchronous mode, called in this mode: the task is completed.</summary>
    public static T GetCompletedResult<T>(this ValueTask<T> task)
    {
        Debug.Assert(task.IsCompleted, "The method did not complete synchronously");
        return task.GetAwaiter().GetResult();
    }
}
