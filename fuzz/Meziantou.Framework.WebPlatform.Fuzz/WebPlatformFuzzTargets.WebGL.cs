using System.Buffers.Binary;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;
using static Meziantou.Framework.WebPlatform.Dom.WebGLConstants;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the vertices of WebGL: the input is the layout and the content of the attribute arrays, the indices, the bindings of
/// the transform feedback and the arguments of the draws. The transform feedback writes the vertices that the target reads from the
/// attribute arrays, at the expected place of its buffers and nowhere else, or the draw has an error and writes nothing. The primitives of
/// the strips, of the fans, of the loops and of the primitive restart have the same pixels as the list of their primitives, and so do
/// the consecutive vertices and their indices.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int WebGLCanvasSize = 12;
    private const int WebGLAttributeCount = 3;
    private const uint WebGLSentinel = 0xDEADBEEF;

    private static readonly uint[] WebGLModes = [POINTS, LINES, TRIANGLES, LINE_STRIP, LINE_LOOP, TRIANGLE_STRIP, TRIANGLE_FAN];

    /// <summary>The types of the arrays of the float attributes; the first six ones are the types of the integer attributes.</summary>
    private static readonly uint[] WebGLAttributeTypes = [BYTE, UNSIGNED_BYTE, SHORT, UNSIGNED_SHORT, INT, UNSIGNED_INT, HALF_FLOAT, FLOAT, INT_2_10_10_10_REV, UNSIGNED_INT_2_10_10_10_REV];

    private const string WebGLVertexShader = """
        #version 300 es
        layout(location = 0) in vec4 a;
        layout(location = 1) in vec4 b;
        layout(location = 2) in ivec4 c;
        out vec4 va;
        out vec2 vb[2];
        flat out ivec4 vc;
        flat out ivec2 id;
        void main() {
            va = a;
            vb[0] = b.xy;
            vb[1] = b.zw;
            vc = c;
            id = ivec2(gl_VertexID, gl_InstanceID);
            gl_PointSize = b.w;
            gl_Position = a;
        }
        """;

    private const string WebGLFragmentShader = """
        #version 300 es
        precision highp float;
        precision highp int;
        in vec4 va;
        in vec2 vb[2];
        flat in ivec4 vc;
        flat in ivec2 id;
        out vec4 o;
        void main() { o = 0.2 * fract(abs(va) * 0.37 + vec4(vb[0], vb[1]) * 0.11 + vec4(vc % 16 + id.xyxy) * 0.07) + 0.05; }
        """;

    /// <summary>The varyings that the transform feedback captures, with their numbers of components: a buffer for each one, or one buffer for all of them and the position.</summary>
    private static readonly (string Name, int Components)[] WebGLVaryings = [("va", 4), ("vb", 4), ("vc", 4), ("id", 2), ("gl_Position", 4)];

    /// <summary>
    /// The first 10 bytes are the arguments of the draws and the bindings, the next ones the arrays of the attributes (4 bytes each: type,
    /// size and options, stride and offset, divisor), the next ones the indices and the content of the arrays.
    /// </summary>
    [FuzzTarget("webplatform-webgl-vertices", MaxLength = 400)]
    [FuzzSeedSource(nameof(GetWebGLVerticesSeeds))]
    internal static void WebGLVertices(ReadOnlySpan<byte> data)
    {
        const int HeaderLength = 10 + (4 * WebGLAttributeCount);
        if (data.Length <= HeaderLength)
            return;

        var mode = WebGLModes[data[0] % WebGLModes.Length];
        var first = data[1] % 16;
        var count = data[2] % 48;
        var instanceCount = data[3] % 4;
        var isSeparate = (data[4] & 1) != 0;
        var isRange = (data[4] & 2) != 0;
        var captureCount = (data[4] & 4) != 0 ? 2 : 1;
        var discardsFragments = (data[4] & 8) != 0;
        var indexSize = (data[4] >> 4) switch { 0 or 1 or 2 or 3 or 4 => 1, 5 or 6 or 7 or 8 or 9 => 2, _ => 4 };
        var capturedLength = data[5] * 16;
        var capturedOffset = data[6] % 64 * 4;
        var capturedSize = (data[7] + 1) * 8;

        // The content of the arrays is repeated in the buffer of the vertices
        var content = data[HeaderLength..];
        var vertices = new byte[data[8] * 16];
        for (var i = 0; i < vertices.Length; i++)
        {
            vertices[i] = (byte)(content[i % content.Length] + (i / content.Length));
        }

        var indices = new uint?[data[9] % 48];
        for (var i = 0; i < indices.Length; i++)
        {
            var value = content[i % content.Length];
            indices[i] = value >= 0xF0 ? null : value % 24u;
        }

        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            TimeProvider = FrozenTimeProvider.Instance,
            RenderingBackend = ViewportPaintingBackend,
        });
        var document = context.Navigate("https://example.com/", _ => $"<canvas width={WebGLCanvasSize} height={WebGLCanvasSize}></canvas>");
        var gl = (WebGL2RenderingContext)((HtmlCanvasElement)document.QuerySelector("canvas")!).GetContext("webgl2")!;
        var program = CreateWebGLProgram(gl, isSeparate);
        gl.UseProgram(program);
        var buffer = gl.CreateBuffer();
        gl.BindBuffer(ARRAY_BUFFER, buffer);
        gl.BufferData(ARRAY_BUFFER, vertices, STATIC_DRAW);
        gl.VertexAttrib4f(0, 0.25f, -0.5f, 0.125f, 1);
        gl.VertexAttribI4i(2, -5, 6, int.MinValue, int.MaxValue);
        var attributes = new WebGLFuzzAttribute[WebGLAttributeCount];
        for (var i = 0; i < attributes.Length; i++)
        {
            var attribute = attributes[i] = WebGLFuzzAttribute.Decode(data.Slice(10 + (4 * i), 4), isInteger: i == 2);
            if (!attribute.IsEnabled)
                continue;

            gl.EnableVertexAttribArray((uint)i);
            gl.VertexAttribDivisor((uint)i, (uint)attribute.Divisor);
            if (attribute.IsInteger)
            {
                gl.VertexAttribIPointer((uint)i, attribute.Size, attribute.Type, attribute.Stride, attribute.Offset);
            }
            else
            {
                gl.VertexAttribPointer((uint)i, attribute.Size, attribute.Type, attribute.Normalized, attribute.Stride, attribute.Offset);
            }
        }

        FuzzAssert.Equal(NO_ERROR, gl.GetError(), "The state of the draws is not valid");
        gl.Enable(BLEND);
        gl.BlendFunc(ONE, ONE);
        if (mode is POINTS or LINES or TRIANGLES)
        {
            CheckTransformFeedback();
        }

        // The strips, the fans and the restart index, against the list of the primitives
        var pixels = DrawElements(mode, indices, indexSize);
        if (pixels is not null)
        {
            var listMode = mode switch { POINTS => POINTS, LINES or LINE_STRIP or LINE_LOOP => LINES, _ => TRIANGLES };
            CheckPixels(pixels, DrawElements(listMode, GetWebGLPrimitives(mode, indices), 4), "the list of the primitives");
        }

        // The consecutive vertices, against their indices
        var consecutive = Draw(() => gl.DrawArraysInstanced(mode, first, count, instanceCount));
        var expectedIndices = new uint?[count];
        for (var i = 0; i < count; i++)
        {
            expectedIndices[i] = (uint)(first + i);
        }

        var indexed = DrawElements(mode, expectedIndices, 2);
        FuzzAssert.Equal(consecutive is null, indexed is null, "The consecutive vertices and their indices do not have the same error");
        if (consecutive is not null)
        {
            CheckPixels(consecutive, indexed, "the indices of consecutive vertices");
        }

        void CheckTransformFeedback()
        {
            var verticesPerPrimitive = mode switch { POINTS => 1, LINES => 2, _ => 3 };
            var bufferCount = isSeparate ? 4 : 1;
            var buffers = new WebGLBuffer?[bufferCount];
            var expected = new byte[bufferCount][];
            for (var i = 0; i < bufferCount; i++)
            {
                expected[i] = new byte[capturedLength];
                for (var j = 0; j < capturedLength; j += 4)
                {
                    BinaryPrimitives.WriteUInt32LittleEndian(expected[i].AsSpan(j), WebGLSentinel);
                }

                buffers[i] = gl.CreateBuffer();
                gl.BindBuffer(TRANSFORM_FEEDBACK_BUFFER, buffers[i]);
                gl.BufferData(TRANSFORM_FEEDBACK_BUFFER, expected[i], DYNAMIC_READ);
                if (isRange)
                {
                    gl.BindBufferRange(TRANSFORM_FEEDBACK_BUFFER, (uint)i, buffers[i], capturedOffset, capturedSize);
                }
                else
                {
                    gl.BindBufferBase(TRANSFORM_FEEDBACK_BUFFER, (uint)i, buffers[i]);
                }
            }

            FuzzAssert.Equal(NO_ERROR, gl.GetError(), "The bindings of the transform feedback are not valid");
            if (discardsFragments)
            {
                gl.Enable(RASTERIZER_DISCARD);
            }

            gl.BeginTransformFeedback(mode);
            var start = isRange ? capturedOffset : 0;
            var end = isRange ? Math.Min(capturedLength, capturedOffset + capturedSize) : capturedLength;
            var written = new int[bufferCount];
            var capturedVertices = count - (count % verticesPerPrimitive);
            var primitiveCount = gl.PrimitivesWritten;
            for (var draw = 0; draw < captureCount; draw++)
            {
                gl.DrawArraysInstanced(mode, first, count, instanceCount);
                var isValid = count == 0 || instanceCount == 0 || Array.TrueForAll(attributes, attribute => attribute.Contains(vertices, first + count - 1, instanceCount));
                for (var i = 0; i < bufferCount; i++)
                {
                    var stride = isSeparate ? 4 * WebGLVaryings[i].Components : 4 * WebGLVaryings.Sum(varying => varying.Components);
                    isValid &= (long)capturedVertices * instanceCount * stride <= Math.Max(0, end - start - written[i]);
                }

                FuzzAssert.Equal(isValid ? NO_ERROR : INVALID_OPERATION, gl.GetError(), $"The capture of {capturedVertices} x {instanceCount} vertices in {end - start} bytes does not have the expected error");
                if (!isValid)
                    continue;

                primitiveCount += (long)capturedVertices / verticesPerPrimitive * instanceCount;
                for (var instance = 0; instance < instanceCount; instance++)
                {
                    for (var vertex = 0; vertex < capturedVertices; vertex++)
                    {
                        Capture(first + vertex, instance);
                    }
                }
            }

            FuzzAssert.Equal(primitiveCount, gl.PrimitivesWritten, "The number of captured primitives is wrong");
            gl.EndTransformFeedback();
            gl.Disable(RASTERIZER_DISCARD);
            for (var i = 0; i < bufferCount; i++)
            {
                gl.BindBufferBase(TRANSFORM_FEEDBACK_BUFFER, (uint)i, buffer: null);
            }

            for (var i = 0; i < bufferCount; i++)
            {
                var actual = new byte[capturedLength];
                gl.BindBuffer(COPY_READ_BUFFER, buffers[i]);
                gl.GetBufferSubData(COPY_READ_BUFFER, 0, actual);
                for (var j = 0; j < capturedLength; j += 4)
                {
                    var expectedBits = BinaryPrimitives.ReadUInt32LittleEndian(expected[i].AsSpan(j));
                    var actualBits = BinaryPrimitives.ReadUInt32LittleEndian(actual.AsSpan(j));
                    if (expectedBits == actualBits)
                        continue;

                    // The components of the attributes are read with the precision of a float
                    var isInRange = j >= start && j < start + written[i];
                    var (expectedValue, actualValue) = (BitConverter.UInt32BitsToSingle(expectedBits), BitConverter.UInt32BitsToSingle(actualBits));
                    var isFloat = isInRange && IsFloat(i, (j - start) / 4);
                    FuzzAssert.True(isFloat && (expectedValue.Equals(actualValue) || Math.Abs(expectedValue - actualValue) <= 1e-6 * Math.Abs(expectedValue)), $"The buffer {i} has {actualBits:X8} at {j}, expected {expectedBits:X8} ({written[i]} bytes are captured from {start})");
                }
            }

            FuzzAssert.Equal(NO_ERROR, gl.GetError(), "The captured buffers are not readable");

            void Capture(int index, int instance)
            {
                Span<uint> values = stackalloc uint[18];
                attributes[0].Read(vertices, index, instance, [0.25f, -0.5f, 0.125f, 1], values);
                attributes[1].Read(vertices, index, instance, [0, 0, 0, 1], values[4..]);
                attributes[2].Read(vertices, index, instance, [], values[8..]);
                if (!attributes[2].IsEnabled)
                {
                    ReadOnlySpan<int> generic = [-5, 6, int.MinValue, int.MaxValue];
                    for (var i = 0; i < 4; i++)
                    {
                        values[8 + i] = (uint)generic[i];
                    }
                }

                values[12] = (uint)index;
                values[13] = (uint)instance;
                values[..4].CopyTo(values[14..]);
                for (var i = 0; i < (isSeparate ? 14 : 18); i++)
                {
                    var target = isSeparate ? i / 4 : 0;
                    BinaryPrimitives.WriteUInt32LittleEndian(expected[target].AsSpan(start + written[target]), values[i]);
                    written[target] += 4;
                }
            }

            bool IsFloat(int target, int component) => isSeparate ? target < 2 : component % 18 is < 8 or >= 14;
        }

        byte[]? DrawElements(uint elementMode, uint?[] elements, int size)
        {
            var elementData = new byte[elements.Length * size];
            for (var i = 0; i < elements.Length; i++)
            {
                var value = elements[i] ?? uint.MaxValue;
                switch (size)
                {
                    case 1:
                        elementData[i] = (byte)value;
                        break;
                    case 2:
                        BinaryPrimitives.WriteUInt16LittleEndian(elementData.AsSpan(i * 2), (ushort)value);
                        break;
                    default:
                        BinaryPrimitives.WriteUInt32LittleEndian(elementData.AsSpan(i * 4), value);
                        break;
                }
            }

            gl.BindBuffer(ELEMENT_ARRAY_BUFFER, gl.CreateBuffer());
            gl.BufferData(ELEMENT_ARRAY_BUFFER, elementData, STATIC_DRAW);
            return Draw(() => gl.DrawElementsInstanced(elementMode, elements.Length, size switch { 1 => UNSIGNED_BYTE, 2 => UNSIGNED_SHORT, _ => UNSIGNED_INT }, 0, instanceCount));
        }

        // Returns the pixels of a draw, or null when it has an error: it draws nothing
        byte[]? Draw(Action draw)
        {
            gl.ClearColor(0, 0, 0, 0);
            gl.Clear(COLOR_BUFFER_BIT);
            draw();
            var error = gl.GetError();
            FuzzAssert.True(error is NO_ERROR or INVALID_OPERATION, $"Unexpected error {error}");
            var result = new byte[WebGLCanvasSize * WebGLCanvasSize * 4];
            gl.ReadPixels(0, 0, WebGLCanvasSize, WebGLCanvasSize, RGBA, UNSIGNED_BYTE, result);
            FuzzAssert.Equal(NO_ERROR, gl.GetError(), "The pixels are not readable");
            if (error == NO_ERROR)
                return result;

            FuzzAssert.False(result.AsSpan().ContainsAnyExcept((byte)0), "A draw with an error draws pixels");
            return null;
        }

        void CheckPixels(byte[] expected, byte[]? actual, string name)
        {
            FuzzAssert.True(actual is not null, $"The draw of {name} has an error");
            var index = expected.AsSpan().CommonPrefixLength(actual);
            FuzzAssert.True(index == expected.Length, $"The pixel {index / 4} of the mode {mode} differs with {name}");
        }
    }

    private static WebGLProgram CreateWebGLProgram(WebGL2RenderingContext gl, bool isSeparate)
    {
        var program = gl.CreateProgram()!;
        foreach (var (type, source) in ((uint, string)[])[(VERTEX_SHADER, WebGLVertexShader), (FRAGMENT_SHADER, WebGLFragmentShader)])
        {
            var shader = gl.CreateShader(type)!;
            gl.ShaderSource(shader, source);
            gl.CompileShader(shader);
            FuzzAssert.True(gl.GetShaderParameter(shader, COMPILE_STATUS) is true, gl.GetShaderInfoLog(shader) ?? "The shader is not compiled");
            gl.AttachShader(program, shader);
        }

        gl.TransformFeedbackVaryings(program, [.. WebGLVaryings.Take(isSeparate ? 4 : WebGLVaryings.Length).Select(varying => varying.Name)], isSeparate ? SEPARATE_ATTRIBS : INTERLEAVED_ATTRIBS);
        gl.LinkProgram(program);
        FuzzAssert.True(gl.GetProgramParameter(program, LINK_STATUS) is true, gl.GetProgramInfoLog(program) ?? "The program is not linked");
        return program;
    }

    /// <summary>Returns the vertices of the primitives of a mode, whose indices are split by the restart index (null), in the order of a list.</summary>
    private static uint?[] GetWebGLPrimitives(uint mode, uint?[] indices)
    {
        var result = new List<uint?>();
        var run = new List<uint?>();
        foreach (var index in indices)
        {
            if (index is not null)
            {
                run.Add(index);
                continue;
            }

            AddRun();
        }

        AddRun();
        return [.. result];

        void AddRun()
        {
            switch (mode)
            {
                case POINTS:
                    result.AddRange(run);
                    break;
                case LINES:
                    result.AddRange(run.Take(run.Count / 2 * 2));
                    break;
                case TRIANGLES:
                    result.AddRange(run.Take(run.Count / 3 * 3));
                    break;
                case LINE_STRIP or LINE_LOOP:
                    for (var i = 1; i < run.Count; i++)
                    {
                        result.AddRange([run[i - 1], run[i]]);
                    }

                    if (mode == LINE_LOOP && run.Count > 1)
                    {
                        result.AddRange([run[^1], run[0]]);
                    }

                    break;
                case TRIANGLE_STRIP:
                    for (var i = 2; i < run.Count; i++)
                    {
                        result.AddRange(i % 2 == 0 ? [run[i - 2], run[i - 1], run[i]] : [run[i - 1], run[i - 2], run[i]]);
                    }

                    break;
                case TRIANGLE_FAN:
                    for (var i = 2; i < run.Count; i++)
                    {
                        result.AddRange([run[0], run[i - 1], run[i]]);
                    }

                    break;
            }

            run.Clear();
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetWebGLVerticesSeeds()
    {
        // Positions around the clip volume, and small integers
        var floats = new byte[24 * 16];
        for (var i = 0; i < 24; i++)
        {
            ReadOnlySpan<float> position = [MathF.Sin(i * 2.4f) * 1.2f, MathF.Cos(i * 2.4f) * 1.2f, (i % 5 / 2f) - 1, 1 + (i % 3)];
            for (var j = 0; j < 4; j++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(floats.AsSpan((i * 16) + (j * 4)), position[j]);
            }
        }

        byte[] bytes = [.. Enumerable.Range(0, 96).Select(i => (byte)(i % 17 == 16 ? 0xFF : i * 37 % 0xF0))];
        for (var mode = 0; mode < WebGLModes.Length; mode++)
        {
            // (type, size and options, stride and offset, divisor) of each attribute
            byte[] floatArrays = [7, 0x83, 0, 0, 7, 0x83, 0, 0, 0, 0x81, 1, 0];
            yield return ($"mode-{mode}-floats", [(byte)mode, 0, 23, 1, 0, 255, 0, 0, 255, 23, .. floatArrays, .. floats.AsSpan(0, 370)]);
            yield return ($"mode-{mode}-bytes", [(byte)mode, 3, 17, 3, 5, 255, 2, 255, 200, 40, 0, 0xC3, 0x10, 0, 1, 0x82, 0x21, 2, 2, 0x83, 0x31, 1, .. bytes]);
            yield return ($"mode-{mode}-separate", [(byte)mode, 1, 12, 2, 0x67, 100, 4, 255, 255, 30, 3, 0xC2, 0x20, 1, 6, 0x81, 0, 0, 5, 0x83, 0, 3, .. bytes]);
        }

        for (var type = 0; type < WebGLAttributeTypes.Length; type++)
        {
            yield return ($"type-{type}", [0, 2, 9, 2, 0xB2, 255, 1, 254, 255, 20, (byte)type, 0xC3, 0x12, 0, (byte)type, 0x83, 0x21, 1, (byte)type, 0x82, 0, 0, .. bytes]);
        }

        // The buffers are too small for the vertices, or for the captured varyings; the draws are empty; the attributes are constant
        yield return ("short-vertices", [2, 9, 30, 1, 0, 255, 0, 0, 10, 40, 7, 0x83, 0, 0, 7, 0x83, 0, 0, 4, 0x83, 0, 0, .. bytes]);
        yield return ("short-capture", [1, 0, 13, 3, 6, 60, 3, 100, 255, 12, 0, 0x83, 0, 0, 0, 0x83, 0, 0, 0, 0x83, 0, 0, .. bytes]);
        yield return ("empty-instances", [0, 0, 12, 0, 0, 255, 0, 0, 0, 12, 0, 0x83, 0, 2, 0, 0x83, 0, 1, 0, 0x83, 0, 2, .. bytes]);
        yield return ("empty-vertices", [0, 0, 0, 2, 0, 255, 0, 0, 0, 0, 0, 0x83, 0, 2, 0, 0x83, 0, 1, 0, 0x83, 0, 2, .. bytes]);
        yield return ("generic-values", [2, 0, 12, 1, 9, 255, 0, 0, 0, 12, 0, 3, 0, 0, 0, 3, 0, 0, 0, 3, 0, 0, .. bytes]);
    }

    /// <summary>The array of an attribute, decoded without the code of the library.</summary>
    private sealed record WebGLFuzzAttribute(uint Type, int Size, bool Normalized, bool IsInteger, bool IsEnabled, int Stride, int Offset, int Divisor)
    {
        private bool IsPacked => Type is INT_2_10_10_10_REV or UNSIGNED_INT_2_10_10_10_REV;

        private int TypeSize => Type switch { BYTE or UNSIGNED_BYTE => 1, SHORT or UNSIGNED_SHORT or HALF_FLOAT => 2, _ => 4 };

        private int ElementSize => IsPacked ? 4 : TypeSize * Size;

        public static WebGLFuzzAttribute Decode(ReadOnlySpan<byte> data, bool isInteger)
        {
            var type = WebGLAttributeTypes[data[0] % (isInteger ? 6 : WebGLAttributeTypes.Length)];
            var isPacked = type is INT_2_10_10_10_REV or UNSIGNED_INT_2_10_10_10_REV;
            var result = new WebGLFuzzAttribute(type, isPacked ? 4 : 1 + (data[1] % 4), (data[1] & 0x40) != 0, isInteger, (data[1] & 0x80) != 0, 0, 0, data[3] % 4);
            return result with { Stride = data[2] / 16 * result.TypeSize, Offset = data[2] % 16 * result.TypeSize };
        }

        private long GetPosition(int index, int instance) => Offset + ((long)(Stride == 0 ? ElementSize : Stride) * (Divisor == 0 ? index : instance / Divisor));

        /// <summary>Whether the buffer has all the vertices of a draw.</summary>
        public bool Contains(byte[] buffer, int maxIndex, int instanceCount) => !IsEnabled || GetPosition(maxIndex, instanceCount - 1) + ElementSize <= buffer.Length;

        /// <summary>Reads the bits of the components of the attribute of a vertex: floats, or integers.</summary>
        public void Read(byte[] buffer, int index, int instance, ReadOnlySpan<float> genericValue, Span<uint> result)
        {
            if (!IsEnabled)
            {
                for (var i = 0; i < genericValue.Length; i++)
                {
                    result[i] = BitConverter.SingleToUInt32Bits(genericValue[i]);
                }

                return;
            }

            var element = buffer.AsSpan((int)GetPosition(index, instance), ElementSize);
            for (var i = 0; i < 4; i++)
            {
                if (IsInteger)
                {
                    result[i] = i < Size ? (uint)(int)ReadInteger(element, i).Value : i == 3 ? 1u : 0;
                    continue;
                }

                result[i] = BitConverter.SingleToUInt32Bits(i < Size ? ReadFloat(element, i) : i == 3 ? 1 : 0);
            }
        }

        private float ReadFloat(ReadOnlySpan<byte> element, int component)
        {
            if (Type == FLOAT)
                return BitConverter.ToSingle(element[(component * 4)..]);

            if (Type == HALF_FLOAT)
                return (float)BitConverter.ToHalf(element[(component * 2)..]);

            // https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf, 2.1.6.1: the normalized integers are fractions of the
            // largest value, and at least -1
            var (value, bits, isSigned) = ReadInteger(element, component);
            return Normalized ? (float)Math.Max(-1, value / (Math.Pow(2, isSigned ? bits - 1 : bits) - 1)) : value;
        }

        private (long Value, int Bits, bool IsSigned) ReadInteger(ReadOnlySpan<byte> element, int component)
        {
            var isSigned = Type is BYTE or SHORT or INT or INT_2_10_10_10_REV;
            var bits = !IsPacked ? TypeSize * 8 : component == 3 ? 2 : 10;
            var shift = IsPacked ? component * 10 : 0;
            var start = IsPacked ? 0 : component * TypeSize;
            ulong value = 0;
            for (var i = 0; i < TypeSize; i++)
            {
                value |= (ulong)element[start + i] << (8 * i);
            }

            value = (value >> shift) & ((1UL << bits) - 1);
            return (isSigned && (value >> (bits - 1)) != 0 ? (long)value - (1L << bits) : (long)value, bits, isSigned);
        }
    }
}
