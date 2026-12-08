using System.Runtime.CompilerServices;

namespace Meziantou.Framework.JavaScriptEngine.Interpreter;

/// <summary>
/// The buffers of the registers and the operand stack of the code compiled by <see cref="JitCompiler"/>: a local of the
/// compiled method, so the values written by the compiled code are written to the .NET stack, without the write barrier
/// of the GC. The compiled code uses the smallest buffer that holds the registers and the stack of the function.
/// </summary>
internal static class JitFrameBuffers
{
    /// <summary>Gets the number of values of the largest buffer: the functions that need more keep their values in the frame.</summary>
    public const int MaxLength = 256;

    /// <summary>Gets the type of the smallest buffer of at least <paramref name="length"/> values; null when there is none.</summary>
    public static Type? GetBufferType(int length) => length switch
    {
        <= 8 => typeof(Buffer8),
        <= 16 => typeof(Buffer16),
        <= 32 => typeof(Buffer32),
        <= 64 => typeof(Buffer64),
        <= 128 => typeof(Buffer128),
        <= MaxLength => typeof(Buffer256),
        _ => null,
    };

    [InlineArray(8)]
    internal struct Buffer8
    {
        private JsValue _value;
    }

    [InlineArray(16)]
    internal struct Buffer16
    {
        private JsValue _value;
    }

    [InlineArray(32)]
    internal struct Buffer32
    {
        private JsValue _value;
    }

    [InlineArray(64)]
    internal struct Buffer64
    {
        private JsValue _value;
    }

    [InlineArray(128)]
    internal struct Buffer128
    {
        private JsValue _value;
    }

    [InlineArray(MaxLength)]
    internal struct Buffer256
    {
        private JsValue _value;
    }
}
