namespace Meziantou.Framework.JavaScriptEngine.Compiler;

/// <summary>
/// A try region of the bytecode: an exception thrown between <see cref="Start"/> and <see cref="End"/> jumps to <see cref="Target"/>.
/// <see cref="Rethrows"/> marks a handler of the compiler that rethrows the exception after cleaning up (it closes the iterator
/// of a for-of loop or of a destructuring): the exception keeps the location where it was thrown.
/// </summary>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
internal readonly record struct ExceptionHandler(int Start, int End, int Target, int StackDepth, int EnvironmentRegister, bool Rethrows = false)
{
    private const int ExclusionStackDepth = -1;

    /// <summary>
    /// Gets whether the entry is not a handler, but code emitted inline in a try region that runs outside of it: a jump out
    /// of a for-of loop closes the iterator once it left the try blocks of the body. An exception thrown there ignores the
    /// handlers before <see cref="Target"/> (an index in the table: the first handler outside the loop).
    /// </summary>
    public bool IsExclusion => StackDepth == ExclusionStackDepth;

    /// <summary>Creates an exclusion (<see cref="IsExclusion"/>), whose target is set once the handlers it excludes are known.</summary>
    public static ExceptionHandler CreateExclusion(int start, int end) => new(start, end, Target: -1, ExclusionStackDepth, EnvironmentRegister: -1);

    /// <summary>
    /// Finds the handler of an exception thrown at a position, -1 when there is none: the first one whose range has the
    /// position (the innermost regions are first), except the handlers an exclusion skips (it precedes them).
    /// </summary>
    public static int Find(ExceptionHandler[] handlers, int pc)
    {
        for (var i = 0; i < handlers.Length; i++)
        {
            ref readonly var handler = ref handlers[i];
            if (pc < handler.Start || pc >= handler.End)
                continue;

            if (!handler.IsExclusion)
                return i;

            i = handler.Target - 1;
        }

        return -1;
    }
}
