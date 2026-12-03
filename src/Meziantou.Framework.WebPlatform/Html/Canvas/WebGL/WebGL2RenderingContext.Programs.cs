using System.Buffers.Binary;
using Meziantou.Framework.WebPlatform.Glsl;
using static Meziantou.Framework.WebPlatform.Dom.WebGLConstants;

namespace Meziantou.Framework.WebPlatform.Dom;

// The transform feedback, the uniform buffers and the parameters of WebGL 2
public sealed partial class WebGL2RenderingContext
{
    // ---- Transform feedback

    /// <summary>Creates a transform feedback object (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.15).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.15"/>
    [IdlMember("createTransformFeedback", WebGLSpecs.WebGL2 + "#3.7.15")]
    public WebGLTransformFeedback CreateTransformFeedback() => new(this) { IsDeleted = IsContextLost() };

    /// <summary>Deletes a transform feedback object (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.15).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.15"/>
    [IdlMember("deleteTransformFeedback", WebGLSpecs.WebGL2 + "#3.7.15")]
    public void DeleteTransformFeedback(WebGLTransformFeedback? tf)
    {
        if (!Begin() || !ValidateObject(tf, allowDeleted: true) || tf is null || tf.IsDeleted)
            return;

        if (tf.Active)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        tf.IsDeleted = true;
        if (TransformFeedback == tf)
        {
            TransformFeedback = _defaultTransformFeedback;
        }
    }

    /// <summary>Returns whether a value is a live transform feedback object of the context (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.15).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.15"/>
    [IdlMember("isTransformFeedback", WebGLSpecs.WebGL2 + "#3.7.15")]
    public bool IsTransformFeedback(WebGLTransformFeedback? tf) => IsLive(tf);

    /// <summary>Binds a transform feedback object; null binds the default one (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.15).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.15"/>
    [IdlMember("bindTransformFeedback", WebGLSpecs.WebGL2 + "#3.7.15")]
    public void BindTransformFeedback(uint target, WebGLTransformFeedback? tf)
    {
        if (!Begin() || !ValidateObject(tf))
            return;

        if (target != TRANSFORM_FEEDBACK)
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (TransformFeedback.Active && !TransformFeedback.Paused)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        if (tf is not null)
        {
            tf.WasBound = true;
        }

        TransformFeedback = tf ?? _defaultTransformFeedback;
    }

    private uint _transformFeedbackPrimitiveMode;

    /// <summary>Starts capturing the varyings of the vertices (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.15).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.15"/>
    [IdlMember("beginTransformFeedback", WebGLSpecs.WebGL2 + "#3.7.15")]
    public void BeginTransformFeedback(uint primitiveMode)
    {
        if (!Begin())
            return;

        if (primitiveMode is not (POINTS or LINES or TRIANGLES))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        var tf = TransformFeedback;
        if (tf.Active || CurrentProgram?.Linked is not { Success: true } || CurrentProgram.TransformFeedbackVaryings.Varyings.Length == 0)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        var (varyings, mode) = CurrentProgram.TransformFeedbackVaryings;
        var needed = mode == SEPARATE_ATTRIBS ? varyings.Length : 1;
        for (var i = 0; i < needed; i++)
        {
            if (tf.Buffers[i].Buffer is null)
            {
                SynthesizeError(INVALID_OPERATION);
                return;
            }
        }

        tf.Active = true;
        tf.Paused = false;
        tf.Program = CurrentProgram;
        CurrentProgram.ActiveTransformFeedbacks++;
        _transformFeedbackPrimitiveMode = primitiveMode;
        _transformFeedbackOffsets = new long[WebGLLimits.MaxTransformFeedbackSeparateAttribs];
    }

    private long[] _transformFeedbackOffsets = new long[WebGLLimits.MaxTransformFeedbackSeparateAttribs];

    /// <summary>Stops capturing the varyings (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.15).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.15"/>
    [IdlMember("endTransformFeedback", WebGLSpecs.WebGL2 + "#3.7.15")]
    public void EndTransformFeedback()
    {
        if (!Begin())
            return;

        var tf = TransformFeedback;
        if (!tf.Active)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        tf.Active = false;
        tf.Paused = false;
        if (tf.Program is { } program)
        {
            program.ActiveTransformFeedbacks--;
        }

        tf.Program = null;
    }

    /// <summary>Pauses the capture (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.15).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.15"/>
    [IdlMember("pauseTransformFeedback", WebGLSpecs.WebGL2 + "#3.7.15")]
    public void PauseTransformFeedback()
    {
        if (!Begin())
            return;

        if (!TransformFeedback.Active || TransformFeedback.Paused)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        TransformFeedback.Paused = true;
    }

    /// <summary>Resumes the capture (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.15).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.15"/>
    [IdlMember("resumeTransformFeedback", WebGLSpecs.WebGL2 + "#3.7.15")]
    public void ResumeTransformFeedback()
    {
        if (!Begin())
            return;

        if (!TransformFeedback.Active || !TransformFeedback.Paused || TransformFeedback.Program != CurrentProgram)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        TransformFeedback.Paused = false;
    }

    /// <summary>Selects the varyings captured by the next link of a program (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.15).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.15"/>
    [IdlMember("transformFeedbackVaryings", WebGLSpecs.WebGL2 + "#3.7.15")]
    public void TransformFeedbackVaryings(WebGLProgram program, IReadOnlyList<string> varyings, uint bufferMode)
    {
        ArgumentNullException.ThrowIfNull(varyings);
        if (!Begin() || !ValidateObject(program))
            return;

        if (bufferMode is not (SEPARATE_ATTRIBS or INTERLEAVED_ATTRIBS))
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        if (bufferMode == SEPARATE_ATTRIBS && varyings.Count > WebGLLimits.MaxTransformFeedbackSeparateAttribs)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        program.TransformFeedbackVaryings = ([.. varyings], bufferMode);
    }

    /// <summary>Returns the information on a captured varying of a program (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.15).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.15"/>
    [IdlMember("getTransformFeedbackVarying", WebGLSpecs.WebGL2 + "#3.7.15")]
    public WebGLActiveInfo? GetTransformFeedbackVarying(WebGLProgram program, uint index)
    {
        if (IsContextLost() || !ValidateObject(program))
            return null;

        if (program.Linked is not { Success: true } linked || index >= program.TransformFeedbackVaryings.Varyings.Length)
        {
            SynthesizeError(INVALID_VALUE);
            return null;
        }

        var name = program.TransformFeedbackVaryings.Varyings[index];
        var varying = linked.TransformFeedbackVaryingCandidates.First(v => v.Name == name);
        return new WebGLActiveInfo(varying.Name, (uint)varying.GLType, varying.Size);
    }

    private protected override bool IsTransformFeedbackActiveAndNotPaused() => TransformFeedback.Active && !TransformFeedback.Paused;

    /// <summary>The number of the primitives captured by the transform feedback (<c>TRANSFORM_FEEDBACK_PRIMITIVES_WRITTEN</c>).</summary>
    internal long PrimitivesWritten { get; set; }

    private protected override bool ValidateDrawState(GlslProgram program)
    {
        // The uniform blocks need buffers large enough
        for (var i = 0; i < program.UniformBlocks.Count; i++)
        {
            var binding = program.UniformBlockBindings[i];
            if (binding < 0 || binding >= UniformBufferBindings.Length || UniformBufferBindings[binding] is not { Buffer: { } buffer } range)
            {
                SynthesizeError(INVALID_OPERATION);
                return false;
            }

            var available = range.Size == 0 ? buffer.Data.Length - range.Offset : Math.Min(range.Size, buffer.Data.Length - range.Offset);
            if (available < program.UniformBlocks[i].DataSize)
            {
                SynthesizeError(INVALID_OPERATION);
                return false;
            }

            // A buffer cannot be bound for the uniforms and for the transform feedback at the same time
            if (TransformFeedback.Active && !TransformFeedback.Paused && Array.Exists(TransformFeedback.Buffers, b => b.Buffer == buffer))
            {
                SynthesizeError(INVALID_OPERATION);
                return false;
            }
        }

        return true;
    }

    private protected override void OnVerticesProcessing(GlslProgram program, int[] indices, int instance, Func<int, object?> getVertex)
    {
        var tf = TransformFeedback;
        if (!tf.Active || tf.Paused || CurrentProgram is not { } current)
            return;

        // The vertices of the independent primitives
        var vertices = new List<int>();
        var mode = _transformFeedbackPrimitiveMode;
        var perPrimitive = mode switch { POINTS => 1, LINES => 2, _ => 3 };
        for (var i = 0; i + perPrimitive <= indices.Length; i += perPrimitive)
        {
            for (var j = 0; j < perPrimitive; j++)
            {
                vertices.Add(indices[i + j]);
            }
        }

        var (names, bufferMode) = current.TransformFeedbackVaryings;
        var varyings = names.Select(n => program.TransformFeedbackVaryingCandidates.First(v => v.Name == n)).ToArray();

        // The capture stops when a buffer is full (the draw is an INVALID_OPERATION, checked by the caller)
        var primitives = vertices.Count / perPrimitive;
        var written = 0;
        for (var p = 0; p < primitives; p++)
        {
            var fits = true;
            var offsets = (long[])_transformFeedbackOffsets.Clone();
            var outputs = new List<(int Buffer, byte[] Data)>();
            for (var v = 0; v < perPrimitive; v++)
            {
                var vertex = getVertex(vertices[(p * perPrimitive) + v]);
                if (vertex is null)
                    continue;

                for (var k = 0; k < varyings.Length; k++)
                {
                    var data = GetVaryingBytes(varyings[k], vertex);
                    outputs.Add((bufferMode == SEPARATE_ATTRIBS ? k : 0, data));
                }
            }

            foreach (var (bufferIndex, data) in outputs)
            {
                var binding = tf.Buffers[bufferIndex];
                var limit = binding.Size == 0 ? binding.Buffer!.Data.Length - binding.Offset : binding.Size;
                if (offsets[bufferIndex] + data.Length > limit)
                {
                    fits = false;
                    break;
                }

                data.CopyTo(binding.Buffer!.Data.AsSpan((int)(binding.Offset + offsets[bufferIndex])));
                offsets[bufferIndex] += data.Length;
            }

            if (!fits)
                break;

            _transformFeedbackOffsets = offsets;
            written++;
        }

        PrimitivesWritten += written;
    }

    /// <summary>Returns the bytes of a captured varying of a vertex.</summary>
    private static byte[] GetVaryingBytes(GlslActiveVariable varying, object vertex)
    {
        var components = GetUniformComponentCount((uint)varying.GLType) * varying.Size;
        var bytes = new byte[components * 4];
        if (varying.Name == "gl_Position")
        {
            var position = GetVertexPosition(vertex);
            ReadOnlySpan<float> values = [position.X, position.Y, position.Z, position.W];
            for (var i = 0; i < 4; i++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4), values[i]);
            }

            return bytes;
        }

        var all = GetVertexVaryings(vertex);
        for (var i = 0; i < components && varying.Location + i < all.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4), all[varying.Location + i]);
        }

        return bytes;
    }

    // ---- Uniform buffers and indexed bindings

    /// <summary>Binds a buffer to an indexed binding point (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.16).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.16"/>
    [IdlMember("bindBufferBase", WebGLSpecs.WebGL2 + "#3.7.16")]
    public void BindBufferBase(uint target, uint index, WebGLBuffer? buffer) => BindBufferIndexed(target, index, buffer, 0, 0, isRange: false);

    /// <summary>Binds a range of a buffer to an indexed binding point (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.16).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.16"/>
    [IdlMember("bindBufferRange", WebGLSpecs.WebGL2 + "#3.7.16")]
    public void BindBufferRange(uint target, uint index, WebGLBuffer? buffer, long offset, long size) => BindBufferIndexed(target, index, buffer, offset, size, isRange: true);

    private void BindBufferIndexed(uint target, uint index, WebGLBuffer? buffer, long offset, long size, bool isRange)
    {
        if (!Begin() || !ValidateObject(buffer, allowDeleted: false))
            return;

        WebGLIndexedBinding[] bindings;
        switch (target)
        {
            case UNIFORM_BUFFER:
                bindings = UniformBufferBindings;
                break;
            case TRANSFORM_FEEDBACK_BUFFER:
                if (TransformFeedback.Active)
                {
                    SynthesizeError(INVALID_OPERATION);
                    return;
                }

                bindings = TransformFeedback.Buffers;
                break;
            default:
                SynthesizeError(INVALID_ENUM);
                return;
        }

        if (index >= bindings.Length)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (isRange && buffer is not null)
        {
            var alignment = target == UNIFORM_BUFFER ? WebGLLimits.UniformBufferOffsetAlignment : 4;
            if (size <= 0 || offset < 0 || offset % alignment != 0 || (target == TRANSFORM_FEEDBACK_BUFFER && size % 4 != 0))
            {
                SynthesizeError(INVALID_VALUE);
                return;
            }
        }

        if (buffer is not null && !ValidateBufferTarget(buffer, target))
            return;

        bindings[index] = new WebGLIndexedBinding(buffer, buffer is null ? 0 : offset, buffer is null ? 0 : size);
        if (target == UNIFORM_BUFFER)
        {
            UniformBufferBinding = buffer;
        }
        else
        {
            TransformFeedbackBufferBinding = buffer;
        }
    }

    /// <summary>Returns the value of an indexed binding point (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.16).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.16"/>
    [IdlMember("getIndexedParameter", WebGLSpecs.WebGL2 + "#3.7.16")]
    public object? GetIndexedParameter(uint target, uint index)
    {
        if (IsContextLost())
            return null;

        WebGLIndexedBinding[] bindings;
        switch (target)
        {
            case UNIFORM_BUFFER_BINDING or UNIFORM_BUFFER_START or UNIFORM_BUFFER_SIZE:
                bindings = UniformBufferBindings;
                break;
            case TRANSFORM_FEEDBACK_BUFFER_BINDING or TRANSFORM_FEEDBACK_BUFFER_START or TRANSFORM_FEEDBACK_BUFFER_SIZE:
                bindings = TransformFeedback.Buffers;
                break;
            default:
                SynthesizeError(INVALID_ENUM);
                return null;
        }

        if (index >= bindings.Length)
        {
            SynthesizeError(INVALID_VALUE);
            return null;
        }

        var binding = bindings[index];
        return target switch
        {
            UNIFORM_BUFFER_BINDING or TRANSFORM_FEEDBACK_BUFFER_BINDING => binding.Buffer,
            UNIFORM_BUFFER_START or TRANSFORM_FEEDBACK_BUFFER_START => binding.Offset,
            _ => binding.Size,
        };
    }

    /// <summary>Returns the indices of active uniforms, or <c>GL_INVALID_INDEX</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.16).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.16"/>
    [IdlMember("getUniformIndices", WebGLSpecs.WebGL2 + "#3.7.16")]
    public IReadOnlyList<uint>? GetUniformIndices(WebGLProgram program, IReadOnlyList<string> uniformNames)
    {
        ArgumentNullException.ThrowIfNull(uniformNames);
        if (IsContextLost() || !ValidateObject(program))
            return null;

        if (program.Linked is not { Success: true } linked)
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        var result = new uint[uniformNames.Count];
        for (var i = 0; i < result.Length; i++)
        {
            var name = uniformNames[i];
            var index = -1;
            for (var j = 0; j < linked.ActiveUniforms.Count; j++)
            {
                var uniformName = linked.ActiveUniforms[j].Name;
                if (uniformName == name || (uniformName.EndsWith("[0]", StringComparison.Ordinal) && uniformName.AsSpan(0, uniformName.Length - 3).SequenceEqual(name)))
                {
                    index = j;
                    break;
                }
            }

            result[i] = index < 0 ? INVALID_INDEX : (uint)index;
        }

        return result;
    }

    /// <summary>Returns a parameter of active uniforms (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.16).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.16"/>
    [IdlMember("getActiveUniforms", WebGLSpecs.WebGL2 + "#3.7.16")]
    public object? GetActiveUniforms(WebGLProgram program, IReadOnlyList<uint> uniformIndices, uint pname)
    {
        ArgumentNullException.ThrowIfNull(uniformIndices);
        if (IsContextLost() || !ValidateObject(program))
            return null;

        if (pname is not (UNIFORM_TYPE or UNIFORM_SIZE or UNIFORM_BLOCK_INDEX or UNIFORM_OFFSET or UNIFORM_ARRAY_STRIDE or UNIFORM_MATRIX_STRIDE or UNIFORM_IS_ROW_MAJOR))
        {
            SynthesizeError(INVALID_ENUM);
            return null;
        }

        if (program.Linked is not { Success: true } linked)
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        foreach (var index in uniformIndices)
        {
            if (index >= linked.ActiveUniforms.Count)
            {
                SynthesizeError(INVALID_VALUE);
                return null;
            }
        }

        var uniforms = uniformIndices.Select(i => linked.ActiveUniforms[(int)i]).ToArray();
        return pname switch
        {
            UNIFORM_TYPE => uniforms.Select(u => (object?)(uint)u.GLType).ToArray(),
            UNIFORM_SIZE => uniforms.Select(u => (object?)(uint)u.Size).ToArray(),
            UNIFORM_BLOCK_INDEX => uniforms.Select(u => (object?)u.BlockIndex).ToArray(),
            UNIFORM_OFFSET => uniforms.Select(u => (object?)u.Offset).ToArray(),
            UNIFORM_ARRAY_STRIDE => uniforms.Select(u => (object?)u.ArrayStride).ToArray(),
            UNIFORM_MATRIX_STRIDE => uniforms.Select(u => (object?)u.MatrixStride).ToArray(),
            _ => uniforms.Select(u => (object?)u.IsRowMajor).ToArray(),
        };
    }

    /// <summary>Returns the index of a uniform block, or <c>GL_INVALID_INDEX</c> (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.16).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.16"/>
    [IdlMember("getUniformBlockIndex", WebGLSpecs.WebGL2 + "#3.7.16")]
    public uint GetUniformBlockIndex(WebGLProgram program, string uniformBlockName)
    {
        ArgumentNullException.ThrowIfNull(uniformBlockName);
        if (IsContextLost() || !ValidateObject(program) || !ValidateName(uniformBlockName))
            return INVALID_INDEX;

        if (program.Linked is not { Success: true } linked)
        {
            SynthesizeError(INVALID_OPERATION);
            return INVALID_INDEX;
        }

        var index = linked.GetUniformBlockIndex(uniformBlockName);
        return index < 0 ? INVALID_INDEX : (uint)index;
    }

    private GlslUniformBlock? GetUniformBlock(WebGLProgram program, uint index, out GlslProgram? linked)
    {
        linked = null;
        if (IsContextLost() || !ValidateObject(program))
            return null;

        if (program.Linked is not { Success: true } result)
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        if (index >= result.UniformBlocks.Count)
        {
            SynthesizeError(INVALID_VALUE);
            return null;
        }

        linked = result;
        return result.UniformBlocks[(int)index];
    }

    /// <summary>Returns a parameter of a uniform block (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.16).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.16"/>
    [IdlMember("getActiveUniformBlockParameter", WebGLSpecs.WebGL2 + "#3.7.16")]
    public object? GetActiveUniformBlockParameter(WebGLProgram program, uint uniformBlockIndex, uint pname)
    {
        if (pname is not (UNIFORM_BLOCK_BINDING or UNIFORM_BLOCK_DATA_SIZE or UNIFORM_BLOCK_ACTIVE_UNIFORMS or UNIFORM_BLOCK_ACTIVE_UNIFORM_INDICES or UNIFORM_BLOCK_REFERENCED_BY_VERTEX_SHADER or UNIFORM_BLOCK_REFERENCED_BY_FRAGMENT_SHADER))
        {
            if (!IsContextLost())
            {
                SynthesizeError(INVALID_ENUM);
            }

            return null;
        }

        if (GetUniformBlock(program, uniformBlockIndex, out var linked) is not { } block)
            return null;

        return pname switch
        {
            UNIFORM_BLOCK_BINDING => (uint)linked!.UniformBlockBindings[(int)uniformBlockIndex],
            UNIFORM_BLOCK_DATA_SIZE => (uint)block.DataSize,
            UNIFORM_BLOCK_ACTIVE_UNIFORMS => (uint)block.ActiveUniformIndices.Count,
            UNIFORM_BLOCK_ACTIVE_UNIFORM_INDICES => WebGLData.ToTypedArray(block.ActiveUniformIndices.Select(i => (uint)i).ToArray()),
            UNIFORM_BLOCK_REFERENCED_BY_VERTEX_SHADER => block.ReferencedByVertexShader,
            _ => block.ReferencedByFragmentShader,
        };
    }

    /// <summary>Returns the name of a uniform block (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.16).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.16"/>
    [IdlMember("getActiveUniformBlockName", WebGLSpecs.WebGL2 + "#3.7.16")]
    public string? GetActiveUniformBlockName(WebGLProgram program, uint uniformBlockIndex) => GetUniformBlock(program, uniformBlockIndex, out _)?.Name;

    /// <summary>Assigns a binding point to a uniform block (https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.16).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/2.0/#3.7.16"/>
    [IdlMember("uniformBlockBinding", WebGLSpecs.WebGL2 + "#3.7.16")]
    public void UniformBlockBinding(WebGLProgram program, uint uniformBlockIndex, uint uniformBlockBinding)
    {
        if (!Begin() || GetUniformBlock(program, uniformBlockIndex, out var linked) is null)
            return;

        if (uniformBlockBinding >= WebGLLimits.MaxUniformBufferBindings)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        linked!.UniformBlockBindings[(int)uniformBlockIndex] = (int)uniformBlockBinding;
    }

    // ---- Parameters

    private protected override bool TryGetParameter(uint pname, out object? value)
    {
        value = pname switch
        {
            COPY_READ_BUFFER_BINDING => CopyReadBufferBinding,
            COPY_WRITE_BUFFER_BINDING => CopyWriteBufferBinding,
            DRAW_FRAMEBUFFER_BINDING => DrawFramebufferBinding,
            MAX_3D_TEXTURE_SIZE => WebGLLimits.Max3DTextureSize,
            MAX_ARRAY_TEXTURE_LAYERS => WebGLLimits.MaxArrayTextureLayers,
            MAX_CLIENT_WAIT_TIMEOUT_WEBGL => 0L,
            MAX_COLOR_ATTACHMENTS => WebGLLimits.MaxColorAttachments,
            MAX_COMBINED_FRAGMENT_UNIFORM_COMPONENTS => (long)(WebGLLimits.MaxFragmentUniformVectors * 4) + (12L * WebGLLimits.MaxUniformBlockSize / 4),
            MAX_COMBINED_UNIFORM_BLOCKS => 24,
            MAX_COMBINED_VERTEX_UNIFORM_COMPONENTS => (long)(WebGLLimits.MaxVertexUniformVectors * 4) + (12L * WebGLLimits.MaxUniformBlockSize / 4),
            MAX_DRAW_BUFFERS => WebGLLimits.MaxDrawBuffers,
            MAX_ELEMENT_INDEX => (long)WebGLLimits.MaxElementIndex,
            MAX_ELEMENTS_INDICES => int.MaxValue,
            MAX_ELEMENTS_VERTICES => int.MaxValue,
            MAX_FRAGMENT_INPUT_COMPONENTS => WebGLLimits.MaxVaryingVectors * 4,
            MAX_FRAGMENT_UNIFORM_BLOCKS => 12,
            MAX_FRAGMENT_UNIFORM_COMPONENTS => WebGLLimits.MaxFragmentUniformVectors * 4,
            MAX_PROGRAM_TEXEL_OFFSET => 7,
            MAX_SAMPLES => WebGLLimits.MaxSamples,
            MAX_SERVER_WAIT_TIMEOUT => 0L,
            MAX_TEXTURE_LOD_BIAS => 2.0,
            MAX_TRANSFORM_FEEDBACK_INTERLEAVED_COMPONENTS => 64,
            MAX_TRANSFORM_FEEDBACK_SEPARATE_ATTRIBS => WebGLLimits.MaxTransformFeedbackSeparateAttribs,
            MAX_TRANSFORM_FEEDBACK_SEPARATE_COMPONENTS => 4,
            MAX_UNIFORM_BLOCK_SIZE => (long)WebGLLimits.MaxUniformBlockSize,
            MAX_UNIFORM_BUFFER_BINDINGS => WebGLLimits.MaxUniformBufferBindings,
            MAX_VARYING_COMPONENTS => WebGLLimits.MaxVaryingVectors * 4,
            MAX_VERTEX_OUTPUT_COMPONENTS => (WebGLLimits.MaxVaryingVectors + 1) * 4,
            MAX_VERTEX_UNIFORM_BLOCKS => 12,
            MAX_VERTEX_UNIFORM_COMPONENTS => WebGLLimits.MaxVertexUniformVectors * 4,
            MIN_PROGRAM_TEXEL_OFFSET => -8,
            PACK_ROW_LENGTH => PackRowLength,
            PACK_SKIP_PIXELS => PackSkipPixels,
            PACK_SKIP_ROWS => PackSkipRows,
            PIXEL_PACK_BUFFER_BINDING => PixelPackBufferBinding,
            PIXEL_UNPACK_BUFFER_BINDING => PixelUnpackBufferBinding,
            RASTERIZER_DISCARD => IsCapabilityEnabled(RASTERIZER_DISCARD),
            READ_BUFFER => ReadFramebufferBinding is { } framebuffer ? framebuffer.ReadBuffer : DefaultReadBuffer,
            READ_FRAMEBUFFER_BINDING => ReadFramebufferBinding,
            SAMPLER_BINDING => SamplerUnits[ActiveTextureUnit],
            TEXTURE_BINDING_2D_ARRAY => TextureUnits[ActiveTextureUnit][GetTargetIndex(TEXTURE_2D_ARRAY)],
            TEXTURE_BINDING_3D => TextureUnits[ActiveTextureUnit][GetTargetIndex(TEXTURE_3D)],
            TRANSFORM_FEEDBACK_ACTIVE => TransformFeedback.Active,
            TRANSFORM_FEEDBACK_BINDING => TransformFeedback == _defaultTransformFeedback ? null : TransformFeedback,
            TRANSFORM_FEEDBACK_BUFFER_BINDING => TransformFeedbackBufferBinding,
            TRANSFORM_FEEDBACK_PAUSED => TransformFeedback.Paused,
            UNIFORM_BUFFER_BINDING => UniformBufferBinding,
            UNIFORM_BUFFER_OFFSET_ALIGNMENT => WebGLLimits.UniformBufferOffsetAlignment,
            UNPACK_IMAGE_HEIGHT => UnpackImageHeight,
            UNPACK_ROW_LENGTH => UnpackRowLength,
            UNPACK_SKIP_IMAGES => UnpackSkipImages,
            UNPACK_SKIP_PIXELS => UnpackSkipPixels,
            UNPACK_SKIP_ROWS => UnpackSkipRows,
            VERTEX_ARRAY_BINDING => BoundVertexArrayObject,
            _ => NotFound,
        };

        if (!ReferenceEquals(value, NotFound))
            return true;

        return base.TryGetParameter(pname, out value);
    }
}
