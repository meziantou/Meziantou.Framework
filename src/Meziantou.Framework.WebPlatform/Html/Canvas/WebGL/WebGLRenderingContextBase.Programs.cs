using Meziantou.Framework.WebPlatform.Glsl;
using Meziantou.Framework.WebPlatform.Scripting;
using static Meziantou.Framework.WebPlatform.Dom.WebGLConstants;

namespace Meziantou.Framework.WebPlatform.Dom;

// The shaders, the programs, the uniforms and the generic vertex attributes
public abstract partial class WebGLRenderingContextBase
{
    /// <summary>The program of <c>useProgram</c>.</summary>
    internal WebGLProgram? CurrentProgram { get; private protected set; }

    /// <summary>The values of the generic vertex attributes (<c>vertexAttrib*</c>), used when an attribute array is disabled.</summary>
    internal GlslAttributeValue[] GenericAttributes { get; private set; }

    /// <summary>The options of the compilation of the shaders: the version, the enabled extensions and the limits.</summary>
    private GlslCompileOptions GetCompileOptions() => new()
    {
        IsWebGL2 = IsWebGL2,
        EnabledExtensions = new HashSet<string>(_extensions.Enabled, StringComparer.Ordinal),
        MaxDrawBuffers = IsWebGL2 || _extensions.Enabled.Contains("WEBGL_draw_buffers") ? WebGLLimits.MaxDrawBuffers : 1,
        MaxVertexAttribs = WebGLLimits.MaxVertexAttribs,
    };

    // ---- Shaders

    /// <summary>Creates a shader (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9"/>
    [IdlMember("createShader", WebGLSpecs.WebGL1 + "#5.14.9")]
    public WebGLShader? CreateShader(uint type)
    {
        if (!Begin())
            return null;

        if (type is not (VERTEX_SHADER or FRAGMENT_SHADER))
        {
            SynthesizeError(INVALID_ENUM);
            return null;
        }

        return new WebGLShader(this, type) { WasBound = true };
    }

    /// <summary>Returns whether a value is a live shader of the context (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9"/>
    [IdlMember("isShader", WebGLSpecs.WebGL1 + "#5.14.9")]
    public bool IsShader(WebGLShader? shader) => IsLive(shader);

    /// <summary>Deletes a shader: it stays alive while a program uses it (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9"/>
    [IdlMember("deleteShader", WebGLSpecs.WebGL1 + "#5.14.9")]
    public void DeleteShader(WebGLShader? shader)
    {
        if (!Begin() || !ValidateObject(shader, allowDeleted: true) || shader is null)
            return;

        shader.IsDeleted = true;
    }

    /// <summary>Sets the source of a shader (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9"/>
    [IdlMember("shaderSource", WebGLSpecs.WebGL1 + "#5.14.9")]
    public void ShaderSource(WebGLShader shader, string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!Begin() || !ValidateObject(shader))
            return;

        shader.Source = source;
    }

    /// <summary>Returns the source of a shader (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9"/>
    [IdlMember("getShaderSource", WebGLSpecs.WebGL1 + "#5.14.9")]
    public string? GetShaderSource(WebGLShader shader)
    {
        if (_contextLost || !ValidateObject(shader))
            return null;

        return shader.Source;
    }

    /// <summary>Compiles a shader (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9"/>
    [IdlMember("compileShader", WebGLSpecs.WebGL1 + "#5.14.9")]
    public void CompileShader(WebGLShader shader)
    {
        if (!Begin() || !ValidateObject(shader))
            return;

        shader.Compiled = GlslCompiler.Compile(shader.Source, shader.Type == VERTEX_SHADER ? GlslShaderStage.Vertex : GlslShaderStage.Fragment, GetCompileOptions());
    }

    /// <summary>Returns a parameter of a shader (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9"/>
    [IdlMember("getShaderParameter", WebGLSpecs.WebGL1 + "#5.14.9")]
    public object? GetShaderParameter(WebGLShader shader, uint pname)
    {
        if (_contextLost || !ValidateObject(shader, allowDeleted: true))
            return null;

        switch (pname)
        {
            case SHADER_TYPE:
                return shader.Type;
            case DELETE_STATUS:
                return shader.IsDeleted;
            case COMPILE_STATUS:
                return shader.Compiled?.Success ?? false;
            default:
                SynthesizeError(INVALID_ENUM);
                return null;
        }
    }

    /// <summary>Returns the info log of the last compilation of a shader (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9"/>
    [IdlMember("getShaderInfoLog", WebGLSpecs.WebGL1 + "#5.14.9")]
    public string? GetShaderInfoLog(WebGLShader shader)
    {
        if (_contextLost || !ValidateObject(shader))
            return null;

        return shader.Compiled?.InfoLog ?? "";
    }

    /// <summary>Returns the range and the precision of a precision of a shader type (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9"/>
    [IdlMember("getShaderPrecisionFormat", WebGLSpecs.WebGL1 + "#5.14.9")]
    public WebGLShaderPrecisionFormat? GetShaderPrecisionFormat(uint shadertype, uint precisiontype)
    {
        if (_contextLost)
            return null;

        if (shadertype is not (VERTEX_SHADER or FRAGMENT_SHADER))
        {
            SynthesizeError(INVALID_ENUM);
            return null;
        }

        return precisiontype switch
        {
            LOW_FLOAT or MEDIUM_FLOAT or HIGH_FLOAT => new WebGLShaderPrecisionFormat(127, 127, 23),
            LOW_INT or MEDIUM_INT or HIGH_INT => new WebGLShaderPrecisionFormat(31, 30, 0),
            _ => Error(INVALID_ENUM),
        };

        WebGLShaderPrecisionFormat? Error(uint error)
        {
            SynthesizeError(error);
            return null;
        }
    }

    // ---- Programs

    /// <summary>Creates a program (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9"/>
    [IdlMember("createProgram", WebGLSpecs.WebGL1 + "#5.14.9")]
    public WebGLProgram CreateProgram() => new(this) { IsDeleted = _contextLost, WasBound = true };

    /// <summary>Returns whether a value is a live program of the context (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9"/>
    [IdlMember("isProgram", WebGLSpecs.WebGL1 + "#5.14.9")]
    public bool IsProgram(WebGLProgram? program) => IsLive(program);

    /// <summary>Deletes a program: it stays alive while it is the current program (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9"/>
    [IdlMember("deleteProgram", WebGLSpecs.WebGL1 + "#5.14.9")]
    public void DeleteProgram(WebGLProgram? program)
    {
        if (!Begin() || !ValidateObject(program, allowDeleted: true) || program is null || program.IsDeleted)
            return;

        program.IsDeleted = true;
        if (CurrentProgram != program)
        {
            ReleaseProgram(program);
        }
    }

    /// <summary>Detaches the shaders of a deleted program that is no longer used.</summary>
    private static void ReleaseProgram(WebGLProgram program)
    {
        if (program.VertexShader is { } vertex)
        {
            vertex.AttachCount--;
        }

        if (program.FragmentShader is { } fragment)
        {
            fragment.AttachCount--;
        }

        program.VertexShader = null;
        program.FragmentShader = null;
    }

    /// <summary>Attaches a shader to a program (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9"/>
    [IdlMember("attachShader", WebGLSpecs.WebGL1 + "#5.14.9")]
    public void AttachShader(WebGLProgram program, WebGLShader shader)
    {
        if (!Begin() || !ValidateObject(program) || !ValidateObject(shader))
            return;

        var existing = shader.Type == VERTEX_SHADER ? program.VertexShader : program.FragmentShader;
        if (existing is not null)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        if (shader.Type == VERTEX_SHADER)
        {
            program.VertexShader = shader;
        }
        else
        {
            program.FragmentShader = shader;
        }

        shader.AttachCount++;
    }

    /// <summary>Detaches a shader from a program (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9"/>
    [IdlMember("detachShader", WebGLSpecs.WebGL1 + "#5.14.9")]
    public void DetachShader(WebGLProgram program, WebGLShader shader)
    {
        if (!Begin() || !ValidateObject(program) || !ValidateObject(shader, allowDeleted: true))
            return;

        if (program.VertexShader == shader)
        {
            program.VertexShader = null;
        }
        else if (program.FragmentShader == shader)
        {
            program.FragmentShader = null;
        }
        else
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        shader.AttachCount--;
    }

    /// <summary>Returns the shaders attached to a program (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9"/>
    [IdlMember("getAttachedShaders", WebGLSpecs.WebGL1 + "#5.14.9")]
    public IReadOnlyList<WebGLShader>? GetAttachedShaders(WebGLProgram program)
    {
        if (_contextLost || !ValidateObject(program))
            return null;

        var shaders = new List<WebGLShader>(2);
        if (program.VertexShader is { } vertex)
        {
            shaders.Add(vertex);
        }

        if (program.FragmentShader is { } fragment)
        {
            shaders.Add(fragment);
        }

        return shaders;
    }

    /// <summary>Binds a name of an attribute to a location for the next link (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("bindAttribLocation", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void BindAttribLocation(WebGLProgram program, uint index, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!Begin() || !ValidateObject(program))
            return;

        if (!ValidateName(name))
            return;

        if (name.StartsWith("gl_", StringComparison.Ordinal))
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        if (index >= WebGLLimits.MaxVertexAttribs)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        program.BoundAttributeLocations[name] = (int)index;
    }

    /// <summary>
    /// Validates a name given to the API (https://registry.khronos.org/webgl/specs/latest/1.0/#6.20): the names longer than 256
    /// (WebGL 1) or 1024 (WebGL 2) characters, and the characters outside the GLSL character set are an <c>INVALID_VALUE</c>.
    /// </summary>
    private protected bool ValidateName(string name)
    {
        if (name.Length > (IsWebGL2 ? 1024 : 256))
        {
            SynthesizeError(INVALID_VALUE);
            return false;
        }

        foreach (var c in name)
        {
            if (c > 0x7E || (c < 0x20 && c is not ('\t' or '\n' or '\v' or '\f' or '\r')) || c is '"' or '$' or '`' or '@' or '\\' or '\'')
            {
                SynthesizeError(INVALID_VALUE);
                return false;
            }
        }

        return true;
    }

    /// <summary>Links a program (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9"/>
    [IdlMember("linkProgram", WebGLSpecs.WebGL1 + "#5.14.9")]
    public void LinkProgram(WebGLProgram program)
    {
        if (!Begin() || !ValidateObject(program))
            return;

        // A program cannot be relinked while a transform feedback that uses it is active
        if (program.ActiveTransformFeedbacks > 0)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        program.LinkCount++;
        program.LinkedTransformFeedbackVaryings = ([], program.TransformFeedbackVaryings.BufferMode);
        if (program.VertexShader?.Compiled is not { Success: true } vertex || program.FragmentShader?.Compiled is not { Success: true } fragment)
        {
            program.Linked = null;
            program.InfoLog = "The program has no compiled vertex shader or fragment shader";
            OnProgramLinked(program);
            return;
        }

        var linked = GlslLinker.Link(vertex, fragment, program.BoundAttributeLocations, WebGLLimits.MaxVertexAttribs);
        if (linked.Success && IsWebGL2 && program.TransformFeedbackVaryings.Varyings.Length > 0)
        {
            if (!TryGetTransformFeedbackVaryings(program, linked, out var varyings, out var error))
            {
                program.Linked = null;
                program.InfoLog = error;
                OnProgramLinked(program);
                return;
            }

            program.LinkedTransformFeedbackVaryings = (varyings, program.TransformFeedbackVaryings.BufferMode);
        }

        program.Linked = linked;
        program.InfoLog = linked.InfoLog;
        OnProgramLinked(program);
    }

    /// <summary>Finds the varyings given by <c>transformFeedbackVaryings</c> in the outputs of the vertex shader.</summary>
    private static bool TryGetTransformFeedbackVaryings(WebGLProgram program, GlslProgram linked, out GlslActiveVariable[] variables, out string error)
    {
        var (varyings, mode) = program.TransformFeedbackVaryings;
        variables = new GlslActiveVariable[varyings.Length];
        var components = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < varyings.Length; i++)
        {
            var name = varyings[i];
            if (!seen.Add(name))
            {
                error = $"The varying '{name}' is captured twice";
                return false;
            }

            var candidate = linked.TransformFeedbackVaryingCandidates.FirstOrDefault(v => v.Name == name);
            if (candidate is null)
            {
                error = $"The varying '{name}' is not an output of the vertex shader";
                return false;
            }

            var count = GetUniformComponentCount((uint)candidate.GLType) * candidate.Size;
            if (mode == SEPARATE_ATTRIBS && count > 4)
            {
                error = $"The varying '{name}' has too many components";
                return false;
            }

            components += count;
            variables[i] = candidate;
        }

        if (mode == SEPARATE_ATTRIBS ? varyings.Length > WebGLLimits.MaxTransformFeedbackSeparateAttribs : components > 64)
        {
            error = "Too many varyings are captured";
            return false;
        }

        error = "";
        return true;
    }

    /// <summary>A program was linked: the current program uses its new executable when the link succeeded.</summary>
    private protected virtual void OnProgramLinked(WebGLProgram program)
    {
    }

    /// <summary>Returns a parameter of a program (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9"/>
    [IdlMember("getProgramParameter", WebGLSpecs.WebGL1 + "#5.14.9")]
    public object? GetProgramParameter(WebGLProgram program, uint pname)
    {
        if (_contextLost || !ValidateObject(program, allowDeleted: true))
            return null;

        var linked = program.Linked;
        switch (pname)
        {
            case DELETE_STATUS:
                return program.IsDeleted;
            case LINK_STATUS:
                return linked?.Success ?? false;
            case VALIDATE_STATUS:
                return program.ValidateStatus;
            case ATTACHED_SHADERS:
                return (program.VertexShader is null ? 0 : 1) + (program.FragmentShader is null ? 0 : 1);
            case ACTIVE_ATTRIBUTES:
                return linked is { Success: true } ? linked.ActiveAttributes.Count : 0;
            case ACTIVE_UNIFORMS:
                return linked is { Success: true } ? linked.ActiveUniforms.Count : 0;
            case TRANSFORM_FEEDBACK_BUFFER_MODE when IsWebGL2:
                return program.LinkedTransformFeedbackVaryings.BufferMode;
            case TRANSFORM_FEEDBACK_VARYINGS when IsWebGL2:
                return program.LinkedTransformFeedbackVaryings.Varyings.Length;
            case ACTIVE_UNIFORM_BLOCKS when IsWebGL2:
                return linked is { Success: true } ? linked.UniformBlocks.Count : 0;
            default:
                SynthesizeError(INVALID_ENUM);
                return null;
        }
    }

    /// <summary>Returns the info log of the last link of a program (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9"/>
    [IdlMember("getProgramInfoLog", WebGLSpecs.WebGL1 + "#5.14.9")]
    public string? GetProgramInfoLog(WebGLProgram program)
    {
        if (_contextLost || !ValidateObject(program))
            return null;

        return program.InfoLog;
    }

    /// <summary>Makes a program the current program; null removes it (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9"/>
    [IdlMember("useProgram", WebGLSpecs.WebGL1 + "#5.14.9")]
    public void UseProgram(WebGLProgram? program)
    {
        if (!Begin() || !ValidateObject(program))
            return;

        if (program is not null && program.Linked is not { Success: true })
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        if (IsTransformFeedbackActiveAndNotPaused())
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        var previous = CurrentProgram;
        CurrentProgram = program;
        if (previous is not null && previous != program && previous.IsDeleted)
        {
            ReleaseProgram(previous);
        }
    }

    /// <summary>Returns whether a transform feedback is active and not paused (WebGL 2): the current program cannot change.</summary>
    private protected virtual bool IsTransformFeedbackActiveAndNotPaused() => false;

    /// <summary>Validates a program: it can be used by a draw (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.9"/>
    [IdlMember("validateProgram", WebGLSpecs.WebGL1 + "#5.14.9")]
    public void ValidateProgram(WebGLProgram program)
    {
        if (!Begin() || !ValidateObject(program))
            return;

        program.ValidateStatus = program.Linked is { Success: true } linked && ValidateSamplers(linked);
    }

    /// <summary>Returns false when two samplers of different types use the same texture unit.</summary>
    private static bool ValidateSamplers(GlslProgram linked)
    {
        var types = new Dictionary<int, uint>();
        foreach (var uniform in linked.ActiveUniforms)
        {
            if (!IsSamplerType((uint)uniform.GLType))
                continue;

            for (var i = 0; i < uniform.Size; i++)
            {
                var name = uniform.Size > 1 && uniform.Name.EndsWith("[0]", StringComparison.Ordinal) ? string.Concat(uniform.Name.AsSpan(0, uniform.Name.Length - 3), "[", i.ToString(System.Globalization.CultureInfo.InvariantCulture), "]") : uniform.Name;
                if (linked.GetUniformLocation(name) is not { } location || linked.GetUniformValue(location) is not int[] { Length: > 0 } value)
                    continue;

                var unitType = GetSamplerTarget((uint)uniform.GLType);
                if (types.TryGetValue(value[0], out var existing) && existing != unitType)
                    return false;

                types[value[0]] = unitType;
            }
        }

        return true;
    }

    // ---- Active variables

    private GlslProgram? GetLinkedProgram(WebGLProgram program)
    {
        if (_contextLost || !ValidateObject(program))
            return null;

        return program.Linked;
    }

    /// <summary>Returns the information on an active attribute (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("getActiveAttrib", WebGLSpecs.WebGL1 + "#5.14.10")]
    public WebGLActiveInfo? GetActiveAttrib(WebGLProgram program, uint index)
    {
        if (GetLinkedProgram(program) is not { } linked)
            return null;

        if (!linked.Success || index >= linked.ActiveAttributes.Count)
        {
            SynthesizeError(INVALID_VALUE);
            return null;
        }

        var attribute = linked.ActiveAttributes[(int)index];
        return new WebGLActiveInfo(attribute.Name, (uint)attribute.GLType, attribute.Size);
    }

    /// <summary>Returns the information on an active uniform (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("getActiveUniform", WebGLSpecs.WebGL1 + "#5.14.10")]
    public WebGLActiveInfo? GetActiveUniform(WebGLProgram program, uint index)
    {
        if (GetLinkedProgram(program) is not { } linked)
            return null;

        if (!linked.Success || index >= linked.ActiveUniforms.Count)
        {
            SynthesizeError(INVALID_VALUE);
            return null;
        }

        var uniform = linked.ActiveUniforms[(int)index];
        return new WebGLActiveInfo(uniform.Name, (uint)uniform.GLType, uniform.Size);
    }

    /// <summary>Returns the location of an attribute, or -1 (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("getAttribLocation", WebGLSpecs.WebGL1 + "#5.14.10")]
    public int GetAttribLocation(WebGLProgram program, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (_contextLost || !ValidateObject(program) || !ValidateName(name))
            return -1;

        if (name.StartsWith("webgl_", StringComparison.Ordinal) || name.StartsWith("_webgl_", StringComparison.Ordinal))
            return -1;

        if (program.Linked is not { Success: true } linked)
        {
            SynthesizeError(INVALID_OPERATION);
            return -1;
        }

        return linked.GetAttributeLocation(name);
    }

    /// <summary>Returns the location of a uniform, or null (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("getUniformLocation", WebGLSpecs.WebGL1 + "#5.14.10")]
    public WebGLUniformLocation? GetUniformLocation(WebGLProgram program, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (_contextLost || !ValidateObject(program) || !ValidateName(name))
            return null;

        if (name.StartsWith("webgl_", StringComparison.Ordinal) || name.StartsWith("_webgl_", StringComparison.Ordinal))
            return null;

        if (program.Linked is not { Success: true } linked)
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        // The members of the uniform blocks have no location
        return linked.GetUniformLocation(name) is { } location ? new WebGLUniformLocation(program, program.LinkCount, location) : null;
    }

    /// <summary>Returns the value of a uniform (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("getUniform", WebGLSpecs.WebGL1 + "#5.14.10")]
    public object? GetUniform(WebGLProgram program, WebGLUniformLocation location)
    {
        if (_contextLost || !ValidateObject(program))
            return null;

        ArgumentNullException.ThrowIfNull(location);
        if (location.Program != program || location.LinkCount != program.LinkCount || program.Linked is not { Success: true } linked)
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        var type = (uint)location.Location.GLType;
        var value = linked.GetUniformValue(location.Location);
        var count = GetUniformComponentCount(type);
        return value switch
        {
            float[] floats when count == 1 => (double)floats[0],
            float[] floats => WebGLData.ToTypedArray(floats.AsSpan(0, count).ToArray()),
            int[] ints when count == 1 => ints[0],
            int[] ints => WebGLData.ToTypedArray(ints.AsSpan(0, count).ToArray()),
            uint[] uints when count == 1 => uints[0],
            uint[] uints => WebGLData.ToTypedArray(uints.AsSpan(0, count).ToArray()),
            bool[] bools when count == 1 => bools[0],
            bool[] bools => bools.AsSpan(0, count).ToArray(),
            _ => null,
        };
    }

    // ---- Uniforms

    /// <summary>Returns the number of components of a GL type of a uniform or of an attribute.</summary>
    internal static int GetUniformComponentCount(uint type) => type switch
    {
        FLOAT_VEC2 or INT_VEC2 or UNSIGNED_INT_VEC2 or BOOL_VEC2 => 2,
        FLOAT_VEC3 or INT_VEC3 or UNSIGNED_INT_VEC3 or BOOL_VEC3 => 3,
        FLOAT_VEC4 or INT_VEC4 or UNSIGNED_INT_VEC4 or BOOL_VEC4 or FLOAT_MAT2 => 4,
        FLOAT_MAT2x3 or FLOAT_MAT3x2 => 6,
        FLOAT_MAT2x4 or FLOAT_MAT4x2 => 8,
        FLOAT_MAT3 => 9,
        FLOAT_MAT3x4 or FLOAT_MAT4x3 => 12,
        FLOAT_MAT4 => 16,
        _ => 1,
    };

    private enum UniformKind
    {
        Float,
        Int,
        UInt,
        Bool,
        Sampler,
        Matrix,
    }

    private static UniformKind GetUniformKind(uint type) => type switch
    {
        FLOAT or FLOAT_VEC2 or FLOAT_VEC3 or FLOAT_VEC4 => UniformKind.Float,
        INT or INT_VEC2 or INT_VEC3 or INT_VEC4 => UniformKind.Int,
        UNSIGNED_INT or UNSIGNED_INT_VEC2 or UNSIGNED_INT_VEC3 or UNSIGNED_INT_VEC4 => UniformKind.UInt,
        BOOL or BOOL_VEC2 or BOOL_VEC3 or BOOL_VEC4 => UniformKind.Bool,
        _ when IsSamplerType(type) => UniformKind.Sampler,
        _ => UniformKind.Matrix,
    };

    internal static bool IsSamplerType(uint type) => type is SAMPLER_2D or SAMPLER_CUBE or SAMPLER_3D or SAMPLER_2D_ARRAY or SAMPLER_2D_SHADOW or SAMPLER_CUBE_SHADOW or SAMPLER_2D_ARRAY_SHADOW
        or INT_SAMPLER_2D or INT_SAMPLER_3D or INT_SAMPLER_CUBE or INT_SAMPLER_2D_ARRAY or UNSIGNED_INT_SAMPLER_2D or UNSIGNED_INT_SAMPLER_3D or UNSIGNED_INT_SAMPLER_CUBE or UNSIGNED_INT_SAMPLER_2D_ARRAY;

    /// <summary>Returns the texture target of a sampler type.</summary>
    internal static uint GetSamplerTarget(uint type) => type switch
    {
        SAMPLER_CUBE or SAMPLER_CUBE_SHADOW or INT_SAMPLER_CUBE or UNSIGNED_INT_SAMPLER_CUBE => TEXTURE_CUBE_MAP,
        SAMPLER_3D or INT_SAMPLER_3D or UNSIGNED_INT_SAMPLER_3D => TEXTURE_3D,
        SAMPLER_2D_ARRAY or SAMPLER_2D_ARRAY_SHADOW or INT_SAMPLER_2D_ARRAY or UNSIGNED_INT_SAMPLER_2D_ARRAY => TEXTURE_2D_ARRAY,
        _ => TEXTURE_2D,
    };

    /// <summary>
    /// Validates a location for a <c>uniform*</c> call: null does nothing, a location of another program or of a previous link is
    /// an <c>INVALID_OPERATION</c>, and so is a function that does not match the type of the uniform.
    /// </summary>
    private GlslUniformLocation? ValidateUniform(WebGLUniformLocation? location, UniformKind function, int components, int valueCount, bool isArrayFunction)
    {
        if (!Begin() || location is null)
            return null;

        if (!IsFromContext(location.Program))
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        if (CurrentProgram is not { } program || location.Program != program || location.LinkCount != program.LinkCount || program.Linked is not { Success: true })
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        var uniform = location.Location;
        var type = (uint)uniform.GLType;
        var kind = GetUniformKind(type);
        var typeComponents = GetUniformComponentCount(type);
        var compatible = kind switch
        {
            UniformKind.Bool => function is UniformKind.Float or UniformKind.Int or UniformKind.UInt,
            UniformKind.Sampler => function == UniformKind.Int && typeComponents == components,
            _ => kind == function,
        };
        if (!compatible || typeComponents != components)
        {
            SynthesizeError(INVALID_OPERATION);
            return null;
        }

        if (isArrayFunction)
        {
            if (valueCount == 0 || valueCount % components != 0)
            {
                SynthesizeError(INVALID_VALUE);
                return null;
            }

            if (valueCount > components && !uniform.IsArray)
            {
                SynthesizeError(INVALID_OPERATION);
                return null;
            }
        }

        return uniform;
    }

    private void SetUniformFloats(WebGLUniformLocation? location, int components, ReadOnlySpan<float> values, bool isArrayFunction)
    {
        if (ValidateUniform(location, UniformKind.Float, components, values.Length, isArrayFunction) is not { } uniform)
            return;

        location!.Program.Linked!.SetUniform(uniform, Truncate(values, uniform, components));
    }

    private void SetUniformInts(WebGLUniformLocation? location, int components, ReadOnlySpan<int> values, bool isArrayFunction)
    {
        if (ValidateUniform(location, UniformKind.Int, components, values.Length, isArrayFunction) is not { } uniform)
            return;

        var data = Truncate(values, uniform, components);
        if (uniform.IsSampler)
        {
            foreach (var unit in data)
            {
                if (unit < 0 || unit >= WebGLLimits.MaxCombinedTextureImageUnits)
                {
                    SynthesizeError(INVALID_VALUE);
                    return;
                }
            }
        }

        location!.Program.Linked!.SetUniform(uniform, data);
    }

    private protected void SetUniformUInts(WebGLUniformLocation? location, int components, ReadOnlySpan<uint> values, bool isArrayFunction)
    {
        if (ValidateUniform(location, UniformKind.UInt, components, values.Length, isArrayFunction) is not { } uniform)
            return;

        location!.Program.Linked!.SetUniform(uniform, Truncate(values, uniform, components));
    }

    private protected void SetUniformMatrix(WebGLUniformLocation? location, int components, bool transpose, ReadOnlySpan<float> values)
    {
        if (ValidateUniform(location, UniformKind.Matrix, components, values.Length, isArrayFunction: true) is not { } uniform)
            return;

        // WebGL 1: transpose must be false
        if (transpose && !IsWebGL2)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        var data = Truncate(values, uniform, components);
        if (transpose)
        {
            var columns = ((uint)uniform.GLType) switch
            {
                FLOAT_MAT2 => (2, 2),
                FLOAT_MAT3 => (3, 3),
                FLOAT_MAT4 => (4, 4),
                FLOAT_MAT2x3 => (2, 3),
                FLOAT_MAT2x4 => (2, 4),
                FLOAT_MAT3x2 => (3, 2),
                FLOAT_MAT3x4 => (3, 4),
                FLOAT_MAT4x2 => (4, 2),
                _ => (4, 3),
            };
            var transposed = new float[data.Length];
            var (cols, rows) = columns;
            for (var m = 0; m < data.Length / components; m++)
            {
                for (var c = 0; c < cols; c++)
                {
                    for (var r = 0; r < rows; r++)
                    {
                        // The input is row-major: element (row r, column c) is at r * cols + c
                        transposed[(m * components) + (c * rows) + r] = data[(m * components) + (r * cols) + c];
                    }
                }
            }

            data = transposed;
        }

        location!.Program.Linked!.SetUniform(uniform, data);
    }

    /// <summary>Returns the values that fit in the array elements from the location.</summary>
    private static T[] Truncate<T>(ReadOnlySpan<T> values, GlslUniformLocation uniform, int components)
    {
        var max = uniform.RemainingArrayElements * components;
        return values.Length > max ? values[..max].ToArray() : values.ToArray();
    }

    /// <summary>Returns the values of a <c>Float32List</c>, with a <c>TypeError</c> when it is not one.</summary>
    private protected static float[] GetFloatList(object? value, uint srcOffset = 0, uint srcLength = 0) => Slice(WebGLData.ToFloats(value) ?? throw new TypeErrorException("The value is not a Float32List"), srcOffset, srcLength);

    /// <summary>Returns the values of an <c>Int32List</c>, with a <c>TypeError</c> when it is not one.</summary>
    private protected static int[] GetIntList(object? value, uint srcOffset = 0, uint srcLength = 0) => Slice(WebGLData.ToInts(value) ?? throw new TypeErrorException("The value is not an Int32List"), srcOffset, srcLength);

    /// <summary>Returns the values of a <c>Uint32List</c>, with a <c>TypeError</c> when it is not one.</summary>
    private protected static uint[] GetUIntList(object? value, uint srcOffset = 0, uint srcLength = 0) => Slice(WebGLData.ToUInts(value) ?? throw new TypeErrorException("The value is not a Uint32List"), srcOffset, srcLength);

    /// <summary>
    /// Returns the values from <paramref name="srcOffset"/> (<paramref name="srcLength"/> values, or to the end when 0); an
    /// out-of-range range returns null so that the caller reports an <c>INVALID_VALUE</c>.
    /// </summary>
    private static T[] Slice<T>(T[] values, uint srcOffset, uint srcLength)
    {
        if (srcOffset == 0 && srcLength == 0)
            return values;

        if (srcOffset > values.Length || (srcLength != 0 && (long)srcOffset + srcLength > values.Length))
            return [];

        return srcLength == 0 ? values[(int)srcOffset..] : values.AsSpan((int)srcOffset, (int)srcLength).ToArray();
    }

    /// <summary>Sets a float uniform (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("uniform1f", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void Uniform1f(WebGLUniformLocation? location, float x) => SetUniformFloats(location, 1, [x], isArrayFunction: false);

    /// <summary>Sets a vec2 uniform (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("uniform2f", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void Uniform2f(WebGLUniformLocation? location, float x, float y) => SetUniformFloats(location, 2, [x, y], isArrayFunction: false);

    /// <summary>Sets a vec3 uniform (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("uniform3f", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void Uniform3f(WebGLUniformLocation? location, float x, float y, float z) => SetUniformFloats(location, 3, [x, y, z], isArrayFunction: false);

    /// <summary>Sets a vec4 uniform (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("uniform4f", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void Uniform4f(WebGLUniformLocation? location, float x, float y, float z, float w) => SetUniformFloats(location, 4, [x, y, z, w], isArrayFunction: false);

    /// <summary>Sets an int, a bool or a sampler uniform (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("uniform1i", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void Uniform1i(WebGLUniformLocation? location, int x) => SetUniformInts(location, 1, [x], isArrayFunction: false);

    /// <summary>Sets an ivec2 uniform (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("uniform2i", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void Uniform2i(WebGLUniformLocation? location, int x, int y) => SetUniformInts(location, 2, [x, y], isArrayFunction: false);

    /// <summary>Sets an ivec3 uniform (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("uniform3i", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void Uniform3i(WebGLUniformLocation? location, int x, int y, int z) => SetUniformInts(location, 3, [x, y, z], isArrayFunction: false);

    /// <summary>Sets an ivec4 uniform (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("uniform4i", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void Uniform4i(WebGLUniformLocation? location, int x, int y, int z, int w) => SetUniformInts(location, 4, [x, y, z, w], isArrayFunction: false);

    /// <summary>Sets float uniforms from a <c>Float32List</c> (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("uniform1fv", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void Uniform1fv(WebGLUniformLocation? location, object? v) => SetUniformFloatList(location, 1, v, 0, 0);

    /// <summary>Sets vec2 uniforms from a <c>Float32List</c> (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("uniform2fv", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void Uniform2fv(WebGLUniformLocation? location, object? v) => SetUniformFloatList(location, 2, v, 0, 0);

    /// <summary>Sets vec3 uniforms from a <c>Float32List</c> (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("uniform3fv", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void Uniform3fv(WebGLUniformLocation? location, object? v) => SetUniformFloatList(location, 3, v, 0, 0);

    /// <summary>Sets vec4 uniforms from a <c>Float32List</c> (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("uniform4fv", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void Uniform4fv(WebGLUniformLocation? location, object? v) => SetUniformFloatList(location, 4, v, 0, 0);

    /// <summary>Sets int uniforms from an <c>Int32List</c> (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("uniform1iv", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void Uniform1iv(WebGLUniformLocation? location, object? v) => SetUniformIntList(location, 1, v, 0, 0);

    /// <summary>Sets ivec2 uniforms from an <c>Int32List</c> (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("uniform2iv", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void Uniform2iv(WebGLUniformLocation? location, object? v) => SetUniformIntList(location, 2, v, 0, 0);

    /// <summary>Sets ivec3 uniforms from an <c>Int32List</c> (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("uniform3iv", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void Uniform3iv(WebGLUniformLocation? location, object? v) => SetUniformIntList(location, 3, v, 0, 0);

    /// <summary>Sets ivec4 uniforms from an <c>Int32List</c> (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("uniform4iv", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void Uniform4iv(WebGLUniformLocation? location, object? v) => SetUniformIntList(location, 4, v, 0, 0);

    /// <summary>Sets mat2 uniforms from a <c>Float32List</c> (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("uniformMatrix2fv", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void UniformMatrix2fv(WebGLUniformLocation? location, bool transpose, object? value) => SetUniformMatrixList(location, 4, transpose, value, 0, 0);

    /// <summary>Sets mat3 uniforms from a <c>Float32List</c> (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("uniformMatrix3fv", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void UniformMatrix3fv(WebGLUniformLocation? location, bool transpose, object? value) => SetUniformMatrixList(location, 9, transpose, value, 0, 0);

    /// <summary>Sets mat4 uniforms from a <c>Float32List</c> (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("uniformMatrix4fv", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void UniformMatrix4fv(WebGLUniformLocation? location, bool transpose, object? value) => SetUniformMatrixList(location, 16, transpose, value, 0, 0);

    private protected void SetUniformFloatList(WebGLUniformLocation? location, int components, object? value, uint srcOffset, uint srcLength)
    {
        var values = GetFloatList(value);
        if (!ValidateSourceRange(values.Length, srcOffset, srcLength))
            return;

        SetUniformFloats(location, components, Slice(values, srcOffset, srcLength), isArrayFunction: true);
    }

    private protected void SetUniformIntList(WebGLUniformLocation? location, int components, object? value, uint srcOffset, uint srcLength)
    {
        var values = GetIntList(value);
        if (!ValidateSourceRange(values.Length, srcOffset, srcLength))
            return;

        SetUniformInts(location, components, Slice(values, srcOffset, srcLength), isArrayFunction: true);
    }

    private protected void SetUniformUIntList(WebGLUniformLocation? location, int components, object? value, uint srcOffset, uint srcLength)
    {
        var values = GetUIntList(value);
        if (!ValidateSourceRange(values.Length, srcOffset, srcLength))
            return;

        SetUniformUInts(location, components, Slice(values, srcOffset, srcLength), isArrayFunction: true);
    }

    private protected void SetUniformMatrixList(WebGLUniformLocation? location, int components, bool transpose, object? value, uint srcOffset, uint srcLength)
    {
        var values = GetFloatList(value);
        if (!ValidateSourceRange(values.Length, srcOffset, srcLength))
            return;

        SetUniformMatrix(location, components, transpose, Slice(values, srcOffset, srcLength));
    }

    /// <summary>A source range out of the list is an <c>INVALID_VALUE</c> (when there is a location to set).</summary>
    private bool ValidateSourceRange(int length, uint srcOffset, uint srcLength)
    {
        if (srcOffset > length || (srcLength != 0 && (long)srcOffset + srcLength > length))
        {
            if (!_contextLost)
            {
                SynthesizeError(INVALID_VALUE);
            }

            return false;
        }

        return true;
    }

    // ---- Generic vertex attributes

    private bool ValidateAttributeIndex(uint index)
    {
        if (!Begin())
            return false;

        if (index >= WebGLLimits.MaxVertexAttribs)
        {
            SynthesizeError(INVALID_VALUE);
            return false;
        }

        return true;
    }

    private void SetGenericAttribute(uint index, float x, float y, float z, float w)
    {
        if (ValidateAttributeIndex(index))
        {
            GenericAttributes[index] = new GlslAttributeValue(GlslScalarKind.Float, x, y, z, w, 0, 0, 0, 0);
        }
    }

    private protected void SetGenericAttribute(uint index, GlslScalarKind kind, int x, int y, int z, int w)
    {
        if (ValidateAttributeIndex(index))
        {
            GenericAttributes[index] = new GlslAttributeValue(kind, 0, 0, 0, 0, x, y, z, w);
        }
    }

    private void SetGenericAttribute(uint index, object? values, int components)
    {
        var floats = GetFloatList(values);
        if (!ValidateAttributeIndex(index))
            return;

        if (floats.Length < components)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        GenericAttributes[index] = new GlslAttributeValue(GlslScalarKind.Float, floats[0], components > 1 ? floats[1] : 0, components > 2 ? floats[2] : 0, components > 3 ? floats[3] : 1, 0, 0, 0, 0);
    }

    /// <summary>Sets a generic vertex attribute (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("vertexAttrib1f", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void VertexAttrib1f(uint index, float x) => SetGenericAttribute(index, x, 0, 0, 1);

    /// <summary>Sets a generic vertex attribute (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("vertexAttrib2f", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void VertexAttrib2f(uint index, float x, float y) => SetGenericAttribute(index, x, y, 0, 1);

    /// <summary>Sets a generic vertex attribute (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("vertexAttrib3f", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void VertexAttrib3f(uint index, float x, float y, float z) => SetGenericAttribute(index, x, y, z, 1);

    /// <summary>Sets a generic vertex attribute (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("vertexAttrib4f", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void VertexAttrib4f(uint index, float x, float y, float z, float w) => SetGenericAttribute(index, x, y, z, w);

    /// <summary>Sets a generic vertex attribute from a <c>Float32List</c> (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("vertexAttrib1fv", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void VertexAttrib1fv(uint index, object? values) => SetGenericAttribute(index, values, 1);

    /// <summary>Sets a generic vertex attribute from a <c>Float32List</c> (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("vertexAttrib2fv", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void VertexAttrib2fv(uint index, object? values) => SetGenericAttribute(index, values, 2);

    /// <summary>Sets a generic vertex attribute from a <c>Float32List</c> (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("vertexAttrib3fv", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void VertexAttrib3fv(uint index, object? values) => SetGenericAttribute(index, values, 3);

    /// <summary>Sets a generic vertex attribute from a <c>Float32List</c> (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("vertexAttrib4fv", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void VertexAttrib4fv(uint index, object? values) => SetGenericAttribute(index, values, 4);

    /// <summary>Enables the attribute array of an attribute (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("enableVertexAttribArray", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void EnableVertexAttribArray(uint index)
    {
        if (ValidateAttributeIndex(index))
        {
            BoundVertexArray.Attributes[index].Enabled = true;
        }
    }

    /// <summary>Disables the attribute array of an attribute (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("disableVertexAttribArray", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void DisableVertexAttribArray(uint index)
    {
        if (ValidateAttributeIndex(index))
        {
            BoundVertexArray.Attributes[index].Enabled = false;
        }
    }

    /// <summary>Sets the attribute array of an attribute: the bound <c>ARRAY_BUFFER</c> and its layout (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("vertexAttribPointer", WebGLSpecs.WebGL1 + "#5.14.10")]
    public void VertexAttribPointer(uint index, int size, uint type, bool normalized, int stride, long offset)
    {
        if (!ValidateAttributeIndex(index))
            return;

        var valid = type is BYTE or UNSIGNED_BYTE or SHORT or UNSIGNED_SHORT or FLOAT || (IsWebGL2 && type is INT or UNSIGNED_INT or HALF_FLOAT or INT_2_10_10_10_REV or UNSIGNED_INT_2_10_10_10_REV);
        if (!valid)
        {
            SynthesizeError(INVALID_ENUM);
            return;
        }

        SetAttributePointer(index, size, type, normalized, stride, offset, integer: false);
    }

    private protected void SetAttributePointer(uint index, int size, uint type, bool normalized, int stride, long offset, bool integer)
    {
        if (size is < 1 or > 4 || stride is < 0 or > 255 || offset < 0)
        {
            SynthesizeError(INVALID_VALUE);
            return;
        }

        if (type is INT_2_10_10_10_REV or UNSIGNED_INT_2_10_10_10_REV && size != 4)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        // https://registry.khronos.org/webgl/specs/latest/1.0/#6.4: the offset and the stride are multiples of the size of the type
        var typeSize = WebGLFormats.GetTypeSize(type);
        if (offset % typeSize != 0 || stride % typeSize != 0)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        // A non-zero offset needs a buffer: the client arrays do not exist in WebGL
        if (ArrayBufferBinding is null && offset != 0)
        {
            SynthesizeError(INVALID_OPERATION);
            return;
        }

        var attribute = BoundVertexArray.Attributes[index];
        attribute.Buffer = ArrayBufferBinding;
        attribute.Size = size;
        attribute.Type = type;
        attribute.Normalized = normalized;
        attribute.Stride = stride;
        attribute.Offset = offset;
        attribute.Integer = integer;
    }

    /// <summary>Returns a parameter of a vertex attribute (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("getVertexAttrib", WebGLSpecs.WebGL1 + "#5.14.10")]
    public object? GetVertexAttrib(uint index, uint pname)
    {
        if (_contextLost)
            return null;

        if (index >= WebGLLimits.MaxVertexAttribs)
        {
            SynthesizeError(INVALID_VALUE);
            return null;
        }

        var attribute = BoundVertexArray.Attributes[index];
        switch (pname)
        {
            case VERTEX_ATTRIB_ARRAY_BUFFER_BINDING:
                return attribute.Buffer;
            case VERTEX_ATTRIB_ARRAY_ENABLED:
                return attribute.Enabled;
            case VERTEX_ATTRIB_ARRAY_SIZE:
                return attribute.Size;
            case VERTEX_ATTRIB_ARRAY_STRIDE:
                return attribute.Stride;
            case VERTEX_ATTRIB_ARRAY_TYPE:
                return attribute.Type;
            case VERTEX_ATTRIB_ARRAY_NORMALIZED:
                return attribute.Normalized;
            case VERTEX_ATTRIB_ARRAY_INTEGER when IsWebGL2:
                return attribute.Integer;
            case VERTEX_ATTRIB_ARRAY_DIVISOR when IsWebGL2 || _extensions.Enabled.Contains("ANGLE_instanced_arrays"):
                return attribute.Divisor;
            case CURRENT_VERTEX_ATTRIB:
                var value = GenericAttributes[index];
                return value.Kind switch
                {
                    GlslScalarKind.Int => WebGLData.ToTypedArray(new[] { value.IX, value.IY, value.IZ, value.IW }),
                    GlslScalarKind.UInt => WebGLData.ToTypedArray(new[] { (uint)value.IX, (uint)value.IY, (uint)value.IZ, (uint)value.IW }),
                    _ => WebGLData.ToTypedArray(new[] { value.X, value.Y, value.Z, value.W }),
                };
            default:
                SynthesizeError(INVALID_ENUM);
                return null;
        }
    }

    /// <summary>Returns the offset of the attribute array of an attribute (https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10).</summary>
    /// <seealso href="https://registry.khronos.org/webgl/specs/latest/1.0/#5.14.10"/>
    [IdlMember("getVertexAttribOffset", WebGLSpecs.WebGL1 + "#5.14.10")]
    public long GetVertexAttribOffset(uint index, uint pname)
    {
        if (_contextLost)
            return 0;

        if (index >= WebGLLimits.MaxVertexAttribs)
        {
            SynthesizeError(INVALID_VALUE);
            return 0;
        }

        if (pname != VERTEX_ATTRIB_ARRAY_POINTER)
        {
            SynthesizeError(INVALID_ENUM);
            return 0;
        }

        return BoundVertexArray.Attributes[index].Offset;
    }
}
