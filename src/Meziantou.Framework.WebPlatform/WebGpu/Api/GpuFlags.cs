#pragma warning disable MA0048 // File name must match type name: the flags of WebGPU
namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>The usages of a buffer (a combination of flags) (<c>GPUBufferUsage</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#namespacedef-gpubufferusage"/>
[IdlInterface("GPUBufferUsage", "https://gpuweb.github.io/gpuweb/#namespacedef-gpubufferusage")]
public static class GpuBufferUsage
{
    /// <summary>The <c>MAP_READ</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubufferusage-map_read"/>
    [IdlMember("MAP_READ", "https://gpuweb.github.io/gpuweb/#dom-gpubufferusage-map_read")]
    public const uint MapRead = 0x0001;

    /// <summary>The <c>MAP_WRITE</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubufferusage-map_write"/>
    [IdlMember("MAP_WRITE", "https://gpuweb.github.io/gpuweb/#dom-gpubufferusage-map_write")]
    public const uint MapWrite = 0x0002;

    /// <summary>The <c>COPY_SRC</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubufferusage-copy_src"/>
    [IdlMember("COPY_SRC", "https://gpuweb.github.io/gpuweb/#dom-gpubufferusage-copy_src")]
    public const uint CopySrc = 0x0004;

    /// <summary>The <c>COPY_DST</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubufferusage-copy_dst"/>
    [IdlMember("COPY_DST", "https://gpuweb.github.io/gpuweb/#dom-gpubufferusage-copy_dst")]
    public const uint CopyDst = 0x0008;

    /// <summary>The <c>INDEX</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubufferusage-index"/>
    [IdlMember("INDEX", "https://gpuweb.github.io/gpuweb/#dom-gpubufferusage-index")]
    public const uint Index = 0x0010;

    /// <summary>The <c>VERTEX</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubufferusage-vertex"/>
    [IdlMember("VERTEX", "https://gpuweb.github.io/gpuweb/#dom-gpubufferusage-vertex")]
    public const uint Vertex = 0x0020;

    /// <summary>The <c>UNIFORM</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubufferusage-uniform"/>
    [IdlMember("UNIFORM", "https://gpuweb.github.io/gpuweb/#dom-gpubufferusage-uniform")]
    public const uint Uniform = 0x0040;

    /// <summary>The <c>STORAGE</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubufferusage-storage"/>
    [IdlMember("STORAGE", "https://gpuweb.github.io/gpuweb/#dom-gpubufferusage-storage")]
    public const uint Storage = 0x0080;

    /// <summary>The <c>INDIRECT</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubufferusage-indirect"/>
    [IdlMember("INDIRECT", "https://gpuweb.github.io/gpuweb/#dom-gpubufferusage-indirect")]
    public const uint Indirect = 0x0100;

    /// <summary>The <c>QUERY_RESOLVE</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpubufferusage-query_resolve"/>
    [IdlMember("QUERY_RESOLVE", "https://gpuweb.github.io/gpuweb/#dom-gpubufferusage-query_resolve")]
    public const uint QueryResolve = 0x0200;
}

/// <summary>The modes of the mapping of a buffer (<c>GPUMapMode</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#namespacedef-gpumapmode"/>
[IdlInterface("GPUMapMode", "https://gpuweb.github.io/gpuweb/#namespacedef-gpumapmode")]
public static class GpuMapMode
{
    /// <summary>The <c>READ</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpumapmode-read"/>
    [IdlMember("READ", "https://gpuweb.github.io/gpuweb/#dom-gpumapmode-read")]
    public const uint Read = 0x0001;

    /// <summary>The <c>WRITE</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpumapmode-write"/>
    [IdlMember("WRITE", "https://gpuweb.github.io/gpuweb/#dom-gpumapmode-write")]
    public const uint Write = 0x0002;
}

/// <summary>The usages of a texture (a combination of flags) (<c>GPUTextureUsage</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#namespacedef-gputextureusage"/>
[IdlInterface("GPUTextureUsage", "https://gpuweb.github.io/gpuweb/#namespacedef-gputextureusage")]
public static class GpuTextureUsage
{
    /// <summary>The <c>COPY_SRC</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureusage-copy_src"/>
    [IdlMember("COPY_SRC", "https://gpuweb.github.io/gpuweb/#dom-gputextureusage-copy_src")]
    public const uint CopySrc = 0x01;

    /// <summary>The <c>COPY_DST</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureusage-copy_dst"/>
    [IdlMember("COPY_DST", "https://gpuweb.github.io/gpuweb/#dom-gputextureusage-copy_dst")]
    public const uint CopyDst = 0x02;

    /// <summary>The <c>TEXTURE_BINDING</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureusage-texture_binding"/>
    [IdlMember("TEXTURE_BINDING", "https://gpuweb.github.io/gpuweb/#dom-gputextureusage-texture_binding")]
    public const uint TextureBinding = 0x04;

    /// <summary>The <c>STORAGE_BINDING</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureusage-storage_binding"/>
    [IdlMember("STORAGE_BINDING", "https://gpuweb.github.io/gpuweb/#dom-gputextureusage-storage_binding")]
    public const uint StorageBinding = 0x08;

    /// <summary>The <c>RENDER_ATTACHMENT</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureusage-render_attachment"/>
    [IdlMember("RENDER_ATTACHMENT", "https://gpuweb.github.io/gpuweb/#dom-gputextureusage-render_attachment")]
    public const uint RenderAttachment = 0x10;

    /// <summary>The <c>TRANSIENT_ATTACHMENT</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gputextureusage-transient_attachment"/>
    [IdlMember("TRANSIENT_ATTACHMENT", "https://gpuweb.github.io/gpuweb/#dom-gputextureusage-transient_attachment")]
    public const uint TransientAttachment = 0x20;
}

/// <summary>The shader stages that can access a binding (a combination of flags) (<c>GPUShaderStage</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#namespacedef-gpushaderstage"/>
[IdlInterface("GPUShaderStage", "https://gpuweb.github.io/gpuweb/#namespacedef-gpushaderstage")]
public static class GpuShaderStage
{
    /// <summary>The <c>VERTEX</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpushaderstage-vertex"/>
    [IdlMember("VERTEX", "https://gpuweb.github.io/gpuweb/#dom-gpushaderstage-vertex")]
    public const uint Vertex = 0x1;

    /// <summary>The <c>FRAGMENT</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpushaderstage-fragment"/>
    [IdlMember("FRAGMENT", "https://gpuweb.github.io/gpuweb/#dom-gpushaderstage-fragment")]
    public const uint Fragment = 0x2;

    /// <summary>The <c>COMPUTE</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpushaderstage-compute"/>
    [IdlMember("COMPUTE", "https://gpuweb.github.io/gpuweb/#dom-gpushaderstage-compute")]
    public const uint Compute = 0x4;
}

/// <summary>The channels written to a color target (a combination of flags) (<c>GPUColorWrite</c>).</summary>
/// <seealso href="https://gpuweb.github.io/gpuweb/#namespacedef-gpucolorwrite"/>
[IdlInterface("GPUColorWrite", "https://gpuweb.github.io/gpuweb/#namespacedef-gpucolorwrite")]
public static class GpuColorWrite
{
    /// <summary>The <c>RED</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucolorwrite-red"/>
    [IdlMember("RED", "https://gpuweb.github.io/gpuweb/#dom-gpucolorwrite-red")]
    public const uint Red = 0x1;

    /// <summary>The <c>GREEN</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucolorwrite-green"/>
    [IdlMember("GREEN", "https://gpuweb.github.io/gpuweb/#dom-gpucolorwrite-green")]
    public const uint Green = 0x2;

    /// <summary>The <c>BLUE</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucolorwrite-blue"/>
    [IdlMember("BLUE", "https://gpuweb.github.io/gpuweb/#dom-gpucolorwrite-blue")]
    public const uint Blue = 0x4;

    /// <summary>The <c>ALPHA</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucolorwrite-alpha"/>
    [IdlMember("ALPHA", "https://gpuweb.github.io/gpuweb/#dom-gpucolorwrite-alpha")]
    public const uint Alpha = 0x8;

    /// <summary>The <c>ALL</c> flag.</summary>
    /// <seealso href="https://gpuweb.github.io/gpuweb/#dom-gpucolorwrite-all"/>
    [IdlMember("ALL", "https://gpuweb.github.io/gpuweb/#dom-gpucolorwrite-all")]
    public const uint All = 0xF;
}
