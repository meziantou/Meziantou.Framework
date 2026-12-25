using System.Buffers.Binary;
using System.Numerics;
using Meziantou.Framework.WebPlatform.Glsl;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Scripting;
using static Meziantou.Framework.WebPlatform.Dom.WebGLConstants;

namespace Meziantou.Framework.WebPlatform.Dom;

// The draws: the validation, the vertex fetch, and the software rasterizer.
// The vertices and the fragments of a draw are streamed: a draw allocates a few objects, whatever its number of vertices, so
// that it does not use the memory limit of the script that is checked while it runs.
public abstract partial class WebGLRenderingContextBase
{
    /// <summary>The work of the rasterizer for a primitive, besides its vertices and its pixels, in units of the budget of the draw.</summary>
    private const int PrimitiveWork = 4;

    /// <summary>A vertex in window coordinates.</summary>
    private readonly record struct WindowVertex(float X, float Y, float Z, float InvW, float[] Varyings);

    /// <summary>The state of a draw, and the buffers that its primitives reuse.</summary>
    private sealed class DrawState
    {
        private readonly List<WebGLVertex> _clippedVertices = [];
        private int _clippedVertexCount;

        public required WebGLRenderTarget Target { get; init; }

        public required GlslProgram Program { get; init; }

        public required IGlslEnvironment Environment { get; init; }

        public required WebGLVertexCache Vertices { get; init; }

        public required WorkBudget Budget { get; init; }

        public required WebGLTransformFeedbackCapture? Capture { get; init; }

        public required (int X0, int Y0, int X1, int Y1) Bounds { get; init; }

        public required bool Rasterize { get; init; }

        public required bool CullFace { get; init; }

        public required bool PolygonOffset { get; init; }

        public required bool StencilTest { get; init; }

        public required bool DepthTest { get; init; }

        public required bool Blend { get; init; }

        /// <summary>The interpolated varyings of the current fragment.</summary>
        public required float[] Varyings { get; init; }

        public List<WebGLVertex> Polygon { get; private set; } = new(12);

        public List<WebGLVertex> OtherPolygon { get; private set; } = new(12);

        public List<WindowVertex> Window { get; } = new(12);

        public bool Drawn { get; set; }

        public void SwapPolygons() => (Polygon, OtherPolygon) = (OtherPolygon, Polygon);

        /// <summary>Starts a primitive: the vertices created to clip the previous one are reused.</summary>
        public void BeginPrimitive()
        {
            Budget.Charge(PrimitiveWork);
            _clippedVertexCount = 0;
        }

        /// <summary>Creates the vertex between two vertices of the current primitive.</summary>
        public WebGLVertex Interpolate(WebGLVertex a, WebGLVertex b, float t)
        {
            if (_clippedVertexCount == _clippedVertices.Count)
            {
                _clippedVertices.Add(new WebGLVertex(Program.VaryingComponentCount));
            }

            var vertex = _clippedVertices[_clippedVertexCount++];
            vertex.Position = Vector4.Lerp(a.Position, b.Position, t);
            var varyings = vertex.Varyings;
            for (var i = 0; i < varyings.Length; i++)
            {
                varyings[i] = a.Varyings[i] + ((b.Varyings[i] - a.Varyings[i]) * t);
            }

            return vertex;
        }
    }

    private static bool IsDrawMode(uint mode) => mode is POINTS or LINE_STRIP or LINE_LOOP or LINES or TRIANGLE_STRIP or TRIANGLE_FAN or TRIANGLES;

    /// <summary>Draws primitives from the attribute arrays (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.11).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.11"/>
    [IdlMember("drawArrays", WebGLSpecs.WebGL1 + "#5.14.11")]
    public void DrawArrays(uint mode, int first, int count) => DrawArraysCore(mode, first, count, 1, instanced: false);

    /// <summary>Draws primitives from the indices of the element array buffer (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.11).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.11"/>
    [IdlMember("drawElements", WebGLSpecs.WebGL1 + "#5.14.11")]
    public void DrawElements(uint mode, int count, uint type, long offset) => DrawElementsCore(mode, count, type, offset, 1, instanced: false, rangeEnd: null);

    private protected void DrawArraysCore(uint mode, int first, int count, int instanceCount, bool instanced)
    {
        if (!Begin())
            return;

        if (!IsDrawMode(mode))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (first < 0 || count < 0 || instanceCount < 0)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (ValidateDraw(instanced) is not { } program)
            return;

        if ((long)first + count > int.MaxValue)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        var maxIndex = count == 0 ? -1 : first + count - 1;
        if (!TryBeginCapture(mode, count, instanceCount, indexed: false, out var capture) || !ValidateAttributeRanges(program, maxIndex, instanceCount))
            return;

        if (GetDrawTarget() is not { } target)
            return;

        if (!ValidateDrawTarget(program, target) || count == 0 || instanceCount == 0)
            return;

        Execute(mode, new WebGLIndexStream(first, count), maxIndex, instanceCount, program, target, capture);
    }

    private protected void DrawElementsCore(uint mode, int count, uint type, long offset, int instanceCount, bool instanced, (int Start, int End)? rangeEnd)
    {
        if (!Begin())
            return;

        if (!IsDrawMode(mode) || type is not (UNSIGNED_BYTE or UNSIGNED_SHORT) && !(type == UNSIGNED_INT && (IsWebGL2 || _extensions.ElementIndexUint)))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (count < 0 || offset < 0 || instanceCount < 0)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (rangeEnd is { } range && range.End < range.Start)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (ValidateDraw(instanced) is not { } program)
            return;

        var size = WebGLFormats.GetTypeSize(type);
        if (offset % size != 0)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        if (BoundVertexArray.ElementArrayBuffer is not { } elementBuffer)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        if (offset + ((long)count * size) > elementBuffer.Data.Length)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        var indices = new WebGLIndexStream(elementBuffer.Data, (int)offset, type, count, primitiveRestart: IsWebGL2);
        var maxIndex = indices.GetMaxIndex(RunningScript.InterruptCheck);
        if (maxIndex > int.MaxValue)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        if (!TryBeginCapture(mode, count, instanceCount, indexed: true, out var capture) || !ValidateAttributeRanges(program, (int)maxIndex, instanceCount))
            return;

        if (GetDrawTarget() is not { } target)
            return;

        if (!ValidateDrawTarget(program, target) || count == 0 || instanceCount == 0)
            return;

        Execute(mode, indices, (int)maxIndex, instanceCount, program, target, capture);
    }

    /// <summary>Validates the current program of a draw; returns its executable.</summary>
    private GlslProgram? ValidateDraw(bool instanced)
    {
        if (CurrentProgram?.Linked is not { Success: true } program)
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        // ANGLE_instanced_arrays: an instanced draw needs an attribute without divisor
        if (instanced && !IsWebGL2)
        {
            var hasDivisorZero = false;
            foreach (var attribute in program.ActiveAttributes)
            {
                if (attribute.Location >= 0 && BoundVertexArray.Attributes[attribute.Location] is { Enabled: true, Divisor: 0 })
                {
                    hasDivisorZero = true;
                }
            }

            if (!hasDivisorZero && program.ActiveAttributes.Count > 0)
            {
                SynthesizeError(INVALID_OPERATION);
                return null;
            }
        }

        if (!ValidateDrawState(program))
            return null;

        return program;
    }

    /// <summary>The validation of WebGL 2 (uniform buffers, transform feedback).</summary>
    private protected virtual bool ValidateDrawState(GlslProgram program) => true;

    /// <summary>Checks that the attribute arrays of the active attributes hold the vertices of the draw.</summary>
    private bool ValidateAttributeRanges(GlslProgram program, int maxIndex, int instanceCount)
    {
        foreach (var active in program.ActiveAttributes)
        {
            if (active.Location < 0)
                continue;

            var glType = (uint)active.GLType;
            var components = GetUniformComponentCount(glType);
            var columns = components switch { 4 when glType == FLOAT_MAT2 => 2, 9 => 3, 16 => 4, 6 => glType == FLOAT_MAT2x3 ? 2 : 3, 8 => glType == FLOAT_MAT2x4 ? 2 : 4, 12 => glType == FLOAT_MAT3x4 ? 3 : 4, _ => 1 };
            for (var column = 0; column < columns; column++)
            {
                var location = active.Location + column;
                if (location >= WebGLLimits.MaxVertexAttribs)
                    break;

                var attribute = BoundVertexArray.Attributes[location];
                if (!attribute.Enabled)
                    continue;

                if (attribute.Buffer is not { } buffer || buffer.IsDeleted)
                {
                    SynthesizeError(INVALID_OPERATION);
                    return false;
                }

                // WebGL 2: the type of the array matches the type of the attribute
                if (IsWebGL2)
                {
                    var isIntegerAttribute = glType is INT or INT_VEC2 or INT_VEC3 or INT_VEC4 or UNSIGNED_INT or UNSIGNED_INT_VEC2 or UNSIGNED_INT_VEC3 or UNSIGNED_INT_VEC4;
                    if (isIntegerAttribute != attribute.Integer)
                    {
                        SynthesizeError(INVALID_OPERATION);
                        return false;
                    }
                }

                // A draw without vertices or without instances reads nothing
                if (maxIndex < 0 || instanceCount == 0)
                    continue;

                var last = attribute.Divisor == 0 ? maxIndex : (instanceCount - 1) / attribute.Divisor;
                var end = attribute.Offset + ((long)attribute.EffectiveStride * last) + attribute.ElementSize;
                if (end > buffer.Data.Length)
                {
                    SynthesizeError(INVALID_OPERATION);
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Checks the draw framebuffer: a texture that is sampled cannot be attached to it (a feedback loop), and the types of the
    /// outputs of the fragment shader match the types of the draw buffers.
    /// </summary>
    private bool ValidateDrawTarget(GlslProgram program, WebGLRenderTarget target)
    {
        if (DrawFramebufferBinding is { } framebuffer)
        {
            foreach (var uniform in program.ActiveUniforms)
            {
                if (!IsSamplerType((uint)uniform.GLType) || program.GetUniformLocation(uniform.Name) is not { } location || program.GetUniformValue(location) is not int[] units)
                    continue;

                foreach (var unit in units)
                {
                    if (unit < 0 || unit >= WebGLLimits.MaxCombinedTextureImageUnits)
                        continue;

                    var texture = TextureUnits[unit][GetTargetIndex(GetSamplerTarget((uint)uniform.GLType))];
                    if (texture is null)
                        continue;

                    foreach (var attachment in framebuffer.Attachments.Values)
                    {
                        if (attachment.Texture == texture)
                        {
                            SynthesizeError(INVALID_OPERATION);
                            return false;
                        }
                    }
                }
            }
        }

        if (IsWebGL2)
        {
            foreach (var output in program.FragmentOutputs)
            {
                for (var i = 0; i < Math.Max(1, output.ArraySize); i++)
                {
                    var location = output.Location + i;
                    if (location < 0 || location >= target.Colors.Length || target.Colors[location] is not var (image, _))
                        continue;

                    var outputKind = (uint)output.GLType switch
                    {
                        INT or INT_VEC2 or INT_VEC3 or INT_VEC4 => WebGLComponentKind.Int,
                        UNSIGNED_INT or UNSIGNED_INT_VEC2 or UNSIGNED_INT_VEC3 or UNSIGNED_INT_VEC4 => WebGLComponentKind.UnsignedInt,
                        _ => WebGLComponentKind.Float,
                    };
                    var bufferKind = image.Format.Kind is WebGLComponentKind.Int or WebGLComponentKind.UnsignedInt ? image.Format.Kind : WebGLComponentKind.Float;
                    if (outputKind != bufferKind)
                    {
                        SynthesizeError(INVALID_OPERATION);
                        return false;
                    }
                }
            }
        }

        return true;
    }

    /// <summary>The work that a draw call may do before the context is lost (see <see cref="GlslProgram.DefaultDrawBudget"/>).</summary>
    internal long DrawBudget { get; set; } = GlslProgram.DefaultDrawBudget;

    /// <summary>
    /// Validates a draw against the active transform feedback of WebGL 2, and returns the object that captures its vertices
    /// (null when they are not captured). Returns false, with an error, when the draw is not valid.
    /// </summary>
    private protected virtual bool TryBeginCapture(uint mode, int count, int instanceCount, bool indexed, out WebGLTransformFeedbackCapture? capture)
    {
        capture = null;
        return true;
    }

    /// <summary>The primitives of a draw were captured.</summary>
    private protected virtual void OnPrimitivesCaptured(long count)
    {
    }

    /// <summary>Runs a validated draw.</summary>
    private void Execute(uint mode, WebGLIndexStream indices, int maxIndex, int instanceCount, GlslProgram program, WebGLRenderTarget target, WebGLTransformFeedbackCapture? capture)
    {
        var rasterize = !IsCapabilityEnabled(RASTERIZER_DISCARD);

        // Each index is work of the draw: a draw with more indices than its budget loses the context at once
        if ((rasterize || capture is not null ? (long)indices.Count * instanceCount : instanceCount) > DrawBudget)
        {
            LoseContext(restorable: false);
            return;
        }

        program.SetDepthRange(DepthRangeValue.Near, DepthRangeValue.Far);
        var environment = new WebGLShaderEnvironment(this);
        var (x0, y0, x1, y1) = (0, 0, target.Width, target.Height);
        if (IsCapabilityEnabled(SCISSOR_TEST))
        {
            x0 = Math.Max(x0, Scissor.X);
            y0 = Math.Max(y0, Scissor.Y);
            x1 = (int)Math.Min(x1, (long)Scissor.X + Scissor.Width);
            y1 = (int)Math.Min(y1, (long)Scissor.Y + Scissor.Height);
        }

        var budget = new WorkBudget(DrawBudget, RunningScript.InterruptCheck);
        var state = new DrawState
        {
            Target = target,
            Program = program,
            Environment = environment,
            Vertices = new WebGLVertexCache(this, program, environment, indices.IsSequential ? WebGLVertexCache.SequentialSize : maxIndex + 1L),
            Budget = budget,
            Capture = capture,
            Bounds = (x0, y0, x1, y1),
            Rasterize = rasterize,
            CullFace = IsCapabilityEnabled(CULL_FACE),
            PolygonOffset = IsCapabilityEnabled(POLYGON_OFFSET_FILL),
            StencilTest = IsCapabilityEnabled(STENCIL_TEST) && target.Stencil is not null,
            DepthTest = IsCapabilityEnabled(DEPTH_TEST) && target.Depth is not null,
            Blend = IsCapabilityEnabled(BLEND),
            Varyings = new float[program.VaryingComponentCount],
        };

        program.BeginDraw(budget);
        try
        {
            for (var instance = 0; instance < instanceCount; instance++)
            {
                // Each instance is work of the draw, even when its vertices are not processed (the primitives are discarded)
                budget.Charge(1);
                if (rasterize || capture is not null)
                {
                    AssemblePrimitives(mode, indices, instance, state);
                }
            }
        }
        catch (WorkBudgetExceededException)
        {
            // A GPU stops a draw call that runs too long and the context is lost (the watchdog of the GPU process of
            // Chromium, the timeout detection of the drivers)
            LoseContext(restorable: false);
        }
        finally
        {
            if (capture is not null)
            {
                OnPrimitivesCaptured(capture.PrimitiveCount);
            }

            // The pixels of a draw that the script engine interrupts are presented
            if (state.Drawn && !_contextLost)
            {
                OnDrawingBufferChanged(target.IsDefault);
            }
        }
    }

    /// <summary>Reads the attributes of a vertex: the attribute arrays, or the generic values.</summary>
    internal void FetchAttributes(GlslAttributeValue[] attributes, int index, int instance)
    {
        var arrays = BoundVertexArray.Attributes;
        for (var location = 0; location < attributes.Length; location++)
        {
            var attribute = arrays[location];
            if (!attribute.Enabled || attribute.Buffer is not { } buffer)
            {
                attributes[location] = GenericAttributes[location];
                continue;
            }

            var element = attribute.Divisor == 0 ? index : instance / attribute.Divisor;
            var offset = attribute.Offset + ((long)attribute.EffectiveStride * element);
            if (offset < 0 || offset + attribute.ElementSize > buffer.Data.Length)
            {
                attributes[location] = new GlslAttributeValue(GlslScalarKind.Float, 0, 0, 0, 1, 0, 0, 0, 1);
                continue;
            }

            attributes[location] = ReadAttribute(buffer.Data.AsSpan((int)offset), attribute);
        }
    }

    private static GlslAttributeValue ReadAttribute(ReadOnlySpan<byte> data, WebGLVertexAttribute attribute)
    {
        if (attribute.Integer)
        {
            Span<int> ints = [0, 0, 0, 1];
            for (var i = 0; i < attribute.Size; i++)
            {
                ints[i] = attribute.Type switch
                {
                    BYTE => (sbyte)data[i],
                    UNSIGNED_BYTE => data[i],
                    SHORT => BinaryPrimitives.ReadInt16LittleEndian(data[(i * 2)..]),
                    UNSIGNED_SHORT => BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 2)..]),
                    _ => BinaryPrimitives.ReadInt32LittleEndian(data[(i * 4)..]),
                };
            }

            var kind = attribute.Type is UNSIGNED_BYTE or UNSIGNED_SHORT or UNSIGNED_INT ? GlslScalarKind.UInt : GlslScalarKind.Int;
            return new GlslAttributeValue(kind, 0, 0, 0, 0, ints[0], ints[1], ints[2], ints[3]);
        }

        Span<float> values = [0, 0, 0, 1];
        if (attribute.Type is INT_2_10_10_10_REV or UNSIGNED_INT_2_10_10_10_REV)
        {
            var packed = BinaryPrimitives.ReadUInt32LittleEndian(data);
            for (var i = 0; i < 4; i++)
            {
                var bits = i == 3 ? 2 : 10;
                var raw = (packed >> (i * 10)) & ((1u << bits) - 1);
                if (attribute.Type == INT_2_10_10_10_REV)
                {
                    var signed = (int)(raw << (32 - bits)) >> (32 - bits);
                    values[i] = attribute.Normalized ? Math.Max(signed / (float)((1 << (bits - 1)) - 1), -1) : signed;
                }
                else
                {
                    values[i] = attribute.Normalized ? raw / (float)((1u << bits) - 1) : raw;
                }
            }

            return new GlslAttributeValue(GlslScalarKind.Float, values[0], values[1], values[2], values[3], 0, 0, 0, 0);
        }

        for (var i = 0; i < attribute.Size; i++)
        {
            values[i] = attribute.Type switch
            {
                BYTE => attribute.Normalized ? Math.Max((sbyte)data[i] / 127f, -1) : (sbyte)data[i],
                UNSIGNED_BYTE => attribute.Normalized ? data[i] / 255f : data[i],
                SHORT => attribute.Normalized ? Math.Max(BinaryPrimitives.ReadInt16LittleEndian(data[(i * 2)..]) / 32767f, -1) : BinaryPrimitives.ReadInt16LittleEndian(data[(i * 2)..]),
                UNSIGNED_SHORT => attribute.Normalized ? BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 2)..]) / 65535f : BinaryPrimitives.ReadUInt16LittleEndian(data[(i * 2)..]),
                INT => attribute.Normalized ? (float)Math.Max(BinaryPrimitives.ReadInt32LittleEndian(data[(i * 4)..]) / 2147483647.0, -1) : BinaryPrimitives.ReadInt32LittleEndian(data[(i * 4)..]),
                UNSIGNED_INT => attribute.Normalized ? (float)(BinaryPrimitives.ReadUInt32LittleEndian(data[(i * 4)..]) / 4294967295.0) : BinaryPrimitives.ReadUInt32LittleEndian(data[(i * 4)..]),
                HALF_FLOAT or HALF_FLOAT_OES => (float)BinaryPrimitives.ReadHalfLittleEndian(data[(i * 2)..]),
                _ => BinaryPrimitives.ReadSingleLittleEndian(data[(i * 4)..]),
            };
        }

        return new GlslAttributeValue(GlslScalarKind.Float, values[0], values[1], values[2], values[3], 0, 0, 0, 0);
    }

    // ---- Primitive assembly

    private void AssemblePrimitives(uint mode, WebGLIndexStream indices, int instance, DrawState state)
    {
        if (!indices.HasRestart)
        {
            AssembleRun(mode, indices, 0, indices.Count, instance, state);
            return;
        }

        // The primitive restart index splits the indices into runs
        var start = 0;
        for (var i = 0; i <= indices.Count; i++)
        {
            state.Budget.Charge(1);
            if (i < indices.Count && indices[i] >= 0)
                continue;

            if (i > start)
            {
                AssembleRun(mode, indices, start, i - start, instance, state);
            }

            start = i + 1;
        }
    }

    private void AssembleRun(uint mode, WebGLIndexStream indices, int start, int count, int instance, DrawState state)
    {
        WebGLVertex V(int i)
        {
            state.Budget.Charge(1);
            return state.Vertices.Get(indices[start + i], instance);
        }

        switch (mode)
        {
            case POINTS:
                for (var i = 0; i < count; i++)
                {
                    DrawPoint(V(i), state);
                }

                break;
            case LINES:
                for (var i = 0; i + 1 < count; i += 2)
                {
                    DrawLine(V(i), V(i + 1), state);
                }

                break;
            case LINE_STRIP:
            case LINE_LOOP:
                if (count < 2)
                    break;

                var first = V(0);
                if (mode == LINE_LOOP)
                {
                    first = state.Vertices.Keep(first);
                }

                for (var i = 0; i + 1 < count; i++)
                {
                    DrawLine(V(i), V(i + 1), state);
                }

                if (mode == LINE_LOOP)
                {
                    DrawLine(V(count - 1), first, state);
                }

                break;
            case TRIANGLES:
                for (var i = 0; i + 2 < count; i += 3)
                {
                    DrawTriangle(V(i), V(i + 1), V(i + 2), state);
                }

                break;
            case TRIANGLE_STRIP:
                for (var i = 0; i + 2 < count; i++)
                {
                    if (i % 2 == 0)
                    {
                        DrawTriangle(V(i), V(i + 1), V(i + 2), state);
                    }
                    else
                    {
                        DrawTriangle(V(i + 1), V(i), V(i + 2), state);
                    }
                }

                break;
            case TRIANGLE_FAN:
                if (count < 3)
                    break;

                var center = state.Vertices.Keep(V(0));
                for (var i = 1; i + 1 < count; i++)
                {
                    DrawTriangle(center, V(i), V(i + 1), state);
                }

                break;
        }
    }

    // ---- Clipping

    private static float PlaneDistance(Vector4 p, int plane) => plane switch
    {
        0 => p.W + p.X,
        1 => p.W - p.X,
        2 => p.W + p.Y,
        3 => p.W - p.Y,
        4 => p.W + p.Z,
        5 => p.W - p.Z,
        _ => p.W - 1e-6f,
    };

    private static bool IsInClipVolume(Vector4 position)
    {
        for (var plane = 0; plane < 7; plane++)
        {
            if (!(PlaneDistance(position, plane) >= 0))
                return false;
        }

        return true;
    }

    /// <summary>Clips the polygon of the state against the clip volume (Sutherland-Hodgman).</summary>
    private static void ClipPolygon(DrawState state)
    {
        for (var plane = 0; plane < 7 && state.Polygon.Count > 0; plane++)
        {
            var polygon = state.Polygon;
            var output = state.OtherPolygon;
            output.Clear();
            for (var i = 0; i < polygon.Count; i++)
            {
                var current = polygon[i];
                var next = polygon[(i + 1) % polygon.Count];
                var dc = PlaneDistance(current.Position, plane);
                var dn = PlaneDistance(next.Position, plane);
                if (dc >= 0)
                {
                    output.Add(current);
                }

                if ((dc >= 0) != (dn >= 0))
                {
                    output.Add(state.Interpolate(current, next, dc / (dc - dn)));
                }
            }

            state.SwapPolygons();
        }
    }

    private WindowVertex ToWindow(WebGLVertex vertex)
    {
        var invW = 1 / vertex.Position.W;
        var ndc = new Vector3(vertex.Position.X, vertex.Position.Y, vertex.Position.Z) * invW;
        var (near, far) = DepthRangeValue;
        var x = ((ndc.X + 1) * Viewport.Width / 2) + Viewport.X;
        var y = ((ndc.Y + 1) * Viewport.Height / 2) + Viewport.Y;
        var z = (((far - near) / 2) * ndc.Z) + ((near + far) / 2);
        return new WindowVertex(x, y, z, invW, vertex.Varyings);
    }

    // ---- Triangles

    /// <summary>Draws a triangle. The flat varyings come from the provoking vertex, which is the last one.</summary>
    private void DrawTriangle(WebGLVertex a, WebGLVertex b, WebGLVertex c, DrawState state)
    {
        state.BeginPrimitive();
        if (state.Capture is { } capture)
        {
            capture.Write(a);
            capture.Write(b);
            capture.Write(c);
            capture.EndPrimitive();
        }

        if (!state.Rasterize)
            return;

        state.Polygon.Clear();
        state.Polygon.Add(a);
        state.Polygon.Add(b);
        state.Polygon.Add(c);
        if (!IsInClipVolume(a.Position) || !IsInClipVolume(b.Position) || !IsInClipVolume(c.Position))
        {
            ClipPolygon(state);
        }

        if (state.Polygon.Count < 3)
            return;

        var window = state.Window;
        window.Clear();
        foreach (var vertex in state.Polygon)
        {
            window.Add(ToWindow(vertex));
        }

        // The orientation in window coordinates (https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf, 3.6.1)
        var area = 0f;
        for (var i = 0; i < window.Count; i++)
        {
            var p = window[i];
            var q = window[(i + 1) % window.Count];
            area += (p.X * q.Y) - (q.X * p.Y);
        }

        if (area == 0 || float.IsNaN(area))
            return;

        var frontFacing = (area > 0) == (FrontFaceMode == CCW);
        if (state.CullFace && (CullFaceMode == FRONT_AND_BACK || (CullFaceMode == FRONT) == frontFacing))
            return;

        for (var i = 1; i + 1 < window.Count; i++)
        {
            RasterizeTriangle(window[0], window[i], window[i + 1], c.Varyings, frontFacing, state);
        }
    }

    private static float Edge(in WindowVertex a, in WindowVertex b, float x, float y) => ((b.X - a.X) * (y - a.Y)) - ((b.Y - a.Y) * (x - a.X));

    /// <summary>Whether an edge is a top or a left edge (the pixels on such edges belong to the triangle).</summary>
    private static bool IsTopLeft(in WindowVertex a, in WindowVertex b, bool counterClockwise)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        if (!counterClockwise)
        {
            dx = -dx;
            dy = -dy;
        }

        return dy < 0 || (dy == 0 && dx > 0);
    }

    /// <summary>
    /// Reduces the range of the pixels of a row to the ones that can be on the inner side of an edge. <see cref="Edge"/>
    /// decides for each pixel: the range is computed with the rounding error of its single-precision operations, so that it
    /// contains all the pixels that <see cref="Edge"/> accepts.
    /// </summary>
    private static void ClipRow(in WindowVertex a, in WindowVertex b, bool counterClockwise, float py, ref int minX, ref int maxX)
    {
        double sign = counterClockwise ? 1 : -1;
        var constant = sign * ((double)b.X - a.X) * ((double)py - a.Y);
        var slope = -sign * ((double)b.Y - a.Y);

        // The value of the edge at the center of the pixel x is constant + slope * (x + 0.5 - a.X)
        var distance = Math.Max(Math.Abs(minX + 0.5 - a.X), Math.Abs(maxX + 0.5 - a.X));
        var error = ((Math.Abs(constant) + (Math.Abs(slope) * distance)) * (1.0 / (1 << 20))) + 1e-30;
        constant += error;
        if (slope == 0)
        {
            if (constant < 0)
            {
                maxX = minX - 1;
            }

            return;
        }

        var limit = a.X - 0.5 - (constant / slope);
        if (slope > 0)
        {
            if (limit - 1 > minX)
            {
                minX = limit - 1 > maxX ? maxX + 1 : (int)(limit - 1);
            }
        }
        else if (limit + 1 < maxX)
        {
            maxX = limit + 1 < minX ? minX - 1 : (int)Math.Ceiling(limit + 1);
        }
    }

    private void RasterizeTriangle(in WindowVertex v0, in WindowVertex v1, in WindowVertex v2, float[] flatVaryings, bool frontFacing, DrawState state)
    {
        var area = Edge(v0, v1, v2.X, v2.Y);
        if (area == 0 || !float.IsFinite(area))
            return;

        var ccw = area > 0;
        var (bx0, by0, bx1, by1) = state.Bounds;
        var minX = Math.Max(bx0, (int)MathF.Floor(MathF.Min(v0.X, MathF.Min(v1.X, v2.X))));
        var maxX = Math.Min(bx1 - 1, (int)MathF.Ceiling(MathF.Max(v0.X, MathF.Max(v1.X, v2.X))));
        var minY = Math.Max(by0, (int)MathF.Floor(MathF.Min(v0.Y, MathF.Min(v1.Y, v2.Y))));
        var maxY = Math.Min(by1 - 1, (int)MathF.Ceiling(MathF.Max(v0.Y, MathF.Max(v1.Y, v2.Y))));
        if (minX > maxX || minY > maxY)
            return;

        var topLeft0 = IsTopLeft(v1, v2, ccw);
        var topLeft1 = IsTopLeft(v2, v0, ccw);
        var topLeft2 = IsTopLeft(v0, v1, ccw);

        // The polygon offset (https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf, 3.6.2)
        var depthOffset = 0f;
        if (state.PolygonOffset)
        {
            var dzdx = (((v1.Z - v0.Z) * (v2.Y - v0.Y)) - ((v2.Z - v0.Z) * (v1.Y - v0.Y))) / area;
            var dzdy = (((v2.Z - v0.Z) * (v1.X - v0.X)) - ((v1.Z - v0.Z) * (v2.X - v0.X))) / area;
            var maxZ = MathF.Max(MathF.Abs(v0.Z), MathF.Max(MathF.Abs(v1.Z), MathF.Abs(v2.Z)));
            var depthFormat = state.Target.Depth is var (depthImage, _) ? depthImage.Format : null;
            depthOffset = (MathF.Max(MathF.Abs(dzdx), MathF.Abs(dzdy)) * PolygonOffsetValue.Factor) + (PolygonOffsetValue.Units * GetDepthResolution(depthFormat, maxZ));
        }

        var varyings = state.Varyings;
        var isFlat = state.Program.VaryingIsFlat;
        for (var y = minY; y <= maxY; y++)
        {
            var py = y + 0.5f;
            var rowMinX = minX;
            var rowMaxX = maxX;
            ClipRow(v1, v2, ccw, py, ref rowMinX, ref rowMaxX);
            ClipRow(v2, v0, ccw, py, ref rowMinX, ref rowMaxX);
            ClipRow(v0, v1, ccw, py, ref rowMinX, ref rowMaxX);
            state.Budget.Charge(1 + (Math.Max(0, rowMaxX - rowMinX + 1) / 8));
            for (var x = rowMinX; x <= rowMaxX; x++)
            {
                var px = x + 0.5f;
                var w0 = Edge(v1, v2, px, py);
                var w1 = Edge(v2, v0, px, py);
                var w2 = Edge(v0, v1, px, py);
                if (!ccw)
                {
                    (w0, w1, w2) = (-w0, -w1, -w2);
                }

                if (w0 < 0 || w1 < 0 || w2 < 0 || (w0 == 0 && !topLeft0) || (w1 == 0 && !topLeft1) || (w2 == 0 && !topLeft2))
                    continue;

                var sum = w0 + w1 + w2;
                var l0 = w0 / sum;
                var l1 = w1 / sum;
                var l2 = w2 / sum;
                var z = Math.Clamp((l0 * v0.Z) + (l1 * v1.Z) + (l2 * v2.Z) + depthOffset, 0, 1);
                var b0 = l0 * v0.InvW;
                var b1 = l1 * v1.InvW;
                var b2 = l2 * v2.InvW;
                var invW = b0 + b1 + b2;
                for (var i = 0; i < varyings.Length; i++)
                {
                    varyings[i] = isFlat[i] ? flatVaryings[i] : ((b0 * v0.Varyings[i]) + (b1 * v1.Varyings[i]) + (b2 * v2.Varyings[i])) / invW;
                }

                ShadeFragment(x, y, z, invW, frontFacing, default, varyings, state);
            }
        }
    }

    /// <summary>The smallest difference between two depths that the depth buffer distinguishes (the depths of a float buffer depend on the largest depth of the triangle).</summary>
    private static float GetDepthResolution(WebGLFormat? format, float maxDepth)
    {
        if (format is null or { HasFixedPointDepth: true })
            return MathF.ScaleB(1, -(format?.DepthBits ?? 24));

        return MathF.ScaleB(1, (maxDepth > 0 ? Math.Max(MathF.ILogB(maxDepth), -126) : -126) - 23);
    }

    // ---- Lines

    /// <summary>Draws a line. The flat varyings come from the provoking vertex, which is the last one.</summary>
    private void DrawLine(WebGLVertex a, WebGLVertex b, DrawState state)
    {
        state.BeginPrimitive();
        if (state.Capture is { } capture)
        {
            capture.Write(a);
            capture.Write(b);
            capture.EndPrimitive();
        }

        if (!state.Rasterize)
            return;

        // Clip the segment against the clip volume
        var t0 = 0f;
        var t1 = 1f;
        for (var plane = 0; plane < 7; plane++)
        {
            var da = PlaneDistance(a.Position, plane);
            var db = PlaneDistance(b.Position, plane);
            if (da < 0 && db < 0)
                return;

            if (da < 0)
            {
                t0 = MathF.Max(t0, da / (da - db));
            }
            else if (db < 0)
            {
                t1 = MathF.Min(t1, da / (da - db));
            }
        }

        if (t0 > t1)
            return;

        var start = ToWindow(t0 == 0 ? a : state.Interpolate(a, b, t0));
        var end = ToWindow(t1 == 1 ? b : state.Interpolate(a, b, t1));
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var xMajor = MathF.Abs(dx) >= MathF.Abs(dy);
        var length = xMajor ? dx : dy;
        if (length == 0 || !float.IsFinite(length))
            return;

        // The pixels whose centers are on the major axis between the end points (the last one excluded, the diamond-exit rule)
        var from = xMajor ? start.X : start.Y;
        var to = xMajor ? end.X : end.Y;
        var step = length > 0 ? 1 : -1;
        var first = (int)MathF.Round(from, MidpointRounding.ToEven);
        var last = (int)MathF.Round(to, MidpointRounding.ToEven);

        // The pixels outside of the bounds are not drawn. With large coordinates, the precision of a float can move the clipped
        // vertices far from the viewport
        var (min, max) = xMajor ? (state.Bounds.X0, state.Bounds.X1 - 1) : (state.Bounds.Y0, state.Bounds.Y1 - 1);
        (first, last) = step > 0 ? (Math.Max(first, min), Math.Min(last, max + 1)) : (Math.Min(first, max), Math.Max(last, min - 1));
        var count = ((long)last - first) * step;
        if (count <= 0)
            return;

        var varyings = state.Varyings;
        var isFlat = state.Program.VaryingIsFlat;
        state.Budget.Charge(count / 8);
        for (var major = first; major != last; major += step)
        {
            var center = major + 0.5f;
            var t = Math.Clamp((center - from) / length, 0, 1);
            var minor = (xMajor ? start.Y + (dy * t) : start.X + (dx * t));
            var minorPixel = (int)MathF.Floor(minor);
            var x = xMajor ? major : minorPixel;
            var y = xMajor ? minorPixel : major;
            if (x < state.Bounds.X0 || y < state.Bounds.Y0 || x >= state.Bounds.X1 || y >= state.Bounds.Y1)
                continue;

            var z = start.Z + ((end.Z - start.Z) * t);
            var b0 = (1 - t) * start.InvW;
            var b1 = t * end.InvW;
            var invW = b0 + b1;
            for (var i = 0; i < varyings.Length; i++)
            {
                varyings[i] = isFlat[i] ? b.Varyings[i] : ((b0 * start.Varyings[i]) + (b1 * end.Varyings[i])) / invW;
            }

            ShadeFragment(x, y, z, invW, frontFacing: true, default, varyings, state);
        }
    }

    // ---- Points

    private void DrawPoint(WebGLVertex vertex, DrawState state)
    {
        state.BeginPrimitive();
        if (state.Capture is { } capture)
        {
            capture.Write(vertex);
            capture.EndPrimitive();
        }

        if (!state.Rasterize)
            return;

        var p = vertex.Position;
        if (p.W <= 0 || p.Z < -p.W || p.Z > p.W || !float.IsFinite(p.X) || !float.IsFinite(p.Y))
            return;

        var window = ToWindow(vertex);
        var size = Math.Clamp(float.IsFinite(vertex.PointSize) ? vertex.PointSize : 1, 1, WebGLLimits.MaxPointSize);
        var half = size / 2;
        var minX = Math.Max(state.Bounds.X0, (int)MathF.Ceiling(window.X - half - 0.5f));
        var maxX = Math.Min(state.Bounds.X1 - 1, (int)MathF.Ceiling(window.X + half - 0.5f) - 1);
        var minY = Math.Max(state.Bounds.Y0, (int)MathF.Ceiling(window.Y - half - 0.5f));
        var maxY = Math.Min(state.Bounds.Y1 - 1, (int)MathF.Ceiling(window.Y + half - 0.5f) - 1);
        for (var y = minY; y <= maxY; y++)
        {
            for (var x = minX; x <= maxX; x++)
            {
                var pointCoord = new Vector2(((x + 0.5f - window.X) / size) + 0.5f, 0.5f - ((y + 0.5f - window.Y) / size));
                ShadeFragment(x, y, window.Z, window.InvW, frontFacing: true, pointCoord, window.Varyings, state);
            }
        }
    }

    // ---- Fragments

    private void ShadeFragment(int x, int y, float z, float invW, bool frontFacing, Vector2 pointCoord, float[] varyings, DrawState state)
    {
        var target = state.Target;

        // A fragment whose depth is known before its shader runs, and that fails the depth test, changes nothing when there is
        // no stencil test: its shader has no other effect than its outputs
        if (state.DepthTest && !state.StencilTest && !state.Program.WritesFragDepth && target.Depth is var (earlyDepthImage, earlyDepthZ)
            && !Compare(DepthFuncValue, earlyDepthImage.QuantizeDepth(z), earlyDepthImage.GetDepth(x, y, earlyDepthZ)))
        {
            state.Budget.Charge(1);
            return;
        }

        var output = state.Program.RunFragment(varyings, new GlslFragmentInput(new Vector4(x + 0.5f, y + 0.5f, z, invW), frontFacing, pointCoord), state.Environment);
        if (output.Discarded)
            return;

        if (output.FragDepth is { } fragDepth)
        {
            z = Math.Clamp(fragDepth, 0, 1);
        }

        // The stencil and the depth tests (https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf, 4.1.4, 4.1.5)
        var stencilTest = state.StencilTest;
        var (stencilFunc, stencilRef, stencilMask) = frontFacing ? StencilFuncFront : StencilFuncBack;
        var (stencilFail, depthFail, depthPass) = frontFacing ? StencilOpFront : StencilOpBack;
        var stencilWriteMask = (byte)(frontFacing ? StencilWriteMaskFront : StencilWriteMaskBack);
        if (stencilTest)
        {
            var (stencilImage, stencilZ) = target.Stencil!.Value;
            var current = stencilImage.GetStencil(x, y, stencilZ);
            var reference = Math.Clamp(stencilRef, 0, 255);
            if (!Compare(stencilFunc, reference & (int)(stencilMask & 0xFF), current & (int)(stencilMask & 0xFF)))
            {
                UpdateStencil(stencilImage, x, y, stencilZ, stencilFail, reference, stencilWriteMask);
                return;
            }
        }

        if (state.DepthTest && target.Depth is var (depthImage, depthZ))
        {
            var current = depthImage.GetDepth(x, y, depthZ);
            if (!Compare(DepthFuncValue, depthImage.QuantizeDepth(z), current))
            {
                if (stencilTest)
                {
                    UpdateStencil(target.Stencil!.Value.Image, x, y, target.Stencil.Value.Z, depthFail, Math.Clamp(stencilRef, 0, 255), stencilWriteMask);
                }

                return;
            }

            if (DepthWriteMask)
            {
                depthImage.SetDepth(x, y, depthZ, z);
            }
        }

        if (stencilTest)
        {
            UpdateStencil(target.Stencil!.Value.Image, x, y, target.Stencil.Value.Z, depthPass, Math.Clamp(stencilRef, 0, 255), stencilWriteMask);
        }

        // The colors (https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf, 4.1.7)
        for (var i = 0; i < target.Colors.Length; i++)
        {
            if (target.Colors[i] is not var (image, layer))
                continue;

            int source;
            if (state.Program.BroadcastsFragColor)
            {
                source = 0;
            }
            else if (i < output.Written.Length && output.Written[i])
            {
                source = i;
            }
            else
            {
                continue;
            }

            WriteColor(image, x, y, layer, output.Colors[source], state.Blend);
        }

        state.Drawn = true;
        SamplesPassed++;
    }

    /// <summary>The number of the fragments that passed the tests (<c>ANY_SAMPLES_PASSED</c>).</summary>
    internal long SamplesPassed { get; set; }

    private static bool Compare(uint func, float value, float reference) => func switch
    {
        NEVER => false,
        LESS => value < reference,
        EQUAL => value == reference,
        LEQUAL => value <= reference,
        GREATER => value > reference,
        NOTEQUAL => value != reference,
        GEQUAL => value >= reference,
        _ => true,
    };

    private static void UpdateStencil(WebGLImage image, int x, int y, int z, uint operation, int reference, byte writeMask)
    {
        var current = image.GetStencil(x, y, z);
        var value = operation switch
        {
            ZERO => 0,
            REPLACE => reference,
            INCR => Math.Min(current + 1, 255),
            DECR => Math.Max(current - 1, 0),
            INVERT => ~current & 0xFF,
            INCR_WRAP => (current + 1) & 0xFF,
            DECR_WRAP => (current - 1) & 0xFF,
            _ => current,
        };

        image.SetStencil(x, y, z, (byte)((current & ~writeMask) | (value & writeMask)));
    }

    private void WriteColor(WebGLImage image, int x, int y, int z, Vector4 color, bool blend)
    {
        var mask = ColorWriteMask;
        if (image.Format.IsInteger)
        {
            var current = image.GetInteger(x, y, z);
            var r = BitConverter.SingleToInt32Bits(color.X);
            var g = BitConverter.SingleToInt32Bits(color.Y);
            var b = BitConverter.SingleToInt32Bits(color.Z);
            var a = BitConverter.SingleToInt32Bits(color.W);
            image.SetInteger(x, y, z, mask[0] ? r : current.R, mask[1] ? g : current.G, mask[2] ? b : current.B, mask[3] ? a : current.A);
            return;
        }

        // The fixed-point buffers clamp the colors and the blend constant
        var blendConstant = BlendColorValue;
        if (image.Format.Kind != WebGLComponentKind.Float)
        {
            var min = image.Format.Kind == WebGLComponentKind.SignedNormalized ? -Vector4.One : Vector4.Zero;
            color = Vector4.Clamp(color, min, Vector4.One);
            blendConstant = Vector4.Clamp(blendConstant, min, Vector4.One);
        }

        // The blending of an sRGB buffer is linear: its colors are decoded before it, and the result is encoded
        // (https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf, 4.1.7 and 4.1.8). The masked components do not change
        if (blend)
        {
            color = Blend(color, image.GetLinearColor(x, y, z), blendConstant);
        }

        color = image.Encode(color);
        var destination = image.GetColor(x, y, z);
        image.SetColor(x, y, z, new Vector4(mask[0] ? color.X : destination.X, mask[1] ? color.Y : destination.Y, mask[2] ? color.Z : destination.Z, mask[3] ? color.W : destination.W));
    }

    /// <summary>Blends a color with the color of the buffer (https://registry.khronos.org/OpenGL/specs/es/3.0/es_spec_3.0.pdf, 4.1.7).</summary>
    private Vector4 Blend(Vector4 source, Vector4 destination, Vector4 constant)
    {
        var (srcRgb, dstRgb, srcAlpha, dstAlpha) = BlendFuncValue;
        var (equationRgb, equationAlpha) = BlendEquationValue;
        var sf = new Vector4(GetBlendFactor(srcRgb, source, destination, constant, alpha: false), GetBlendFactor(srcAlpha, source, destination, constant, alpha: true).X);
        var df = new Vector4(GetBlendFactor(dstRgb, source, destination, constant, alpha: false), GetBlendFactor(dstAlpha, source, destination, constant, alpha: true).X);
        var rgb = Apply(equationRgb, new Vector3(source.X, source.Y, source.Z), new Vector3(destination.X, destination.Y, destination.Z), new Vector3(sf.X, sf.Y, sf.Z), new Vector3(df.X, df.Y, df.Z));
        var a = Apply(equationAlpha, new Vector3(source.W), new Vector3(destination.W), new Vector3(sf.W), new Vector3(df.W)).X;
        return new Vector4(rgb, a);

        static Vector3 Apply(uint equation, Vector3 s, Vector3 d, Vector3 sf, Vector3 df) => equation switch
        {
            FUNC_SUBTRACT => (s * sf) - (d * df),
            FUNC_REVERSE_SUBTRACT => (d * df) - (s * sf),
            MIN => Vector3.Min(s, d),
            MAX => Vector3.Max(s, d),
            _ => (s * sf) + (d * df),
        };
    }

    private static Vector3 GetBlendFactor(uint factor, Vector4 source, Vector4 destination, Vector4 constant, bool alpha)
    {
        var value = factor switch
        {
            ZERO => Vector4.Zero,
            ONE => Vector4.One,
            SRC_COLOR => source,
            ONE_MINUS_SRC_COLOR => Vector4.One - source,
            DST_COLOR => destination,
            ONE_MINUS_DST_COLOR => Vector4.One - destination,
            SRC_ALPHA => new Vector4(source.W),
            ONE_MINUS_SRC_ALPHA => new Vector4(1 - source.W),
            DST_ALPHA => new Vector4(destination.W),
            ONE_MINUS_DST_ALPHA => new Vector4(1 - destination.W),
            CONSTANT_COLOR => constant,
            ONE_MINUS_CONSTANT_COLOR => Vector4.One - constant,
            CONSTANT_ALPHA => new Vector4(constant.W),
            ONE_MINUS_CONSTANT_ALPHA => new Vector4(1 - constant.W),
            SRC_ALPHA_SATURATE => alpha ? Vector4.One : new Vector4(MathF.Min(source.W, 1 - destination.W)),
            _ => Vector4.Zero,
        };

        return alpha ? new Vector3(value.W) : new Vector3(value.X, value.Y, value.Z);
    }
}
