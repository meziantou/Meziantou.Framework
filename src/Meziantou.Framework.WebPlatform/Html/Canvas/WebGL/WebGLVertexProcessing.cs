using System.Buffers.Binary;
using System.Numerics;
using Meziantou.Framework.WebPlatform.Glsl;
using static Meziantou.Framework.WebPlatform.Dom.WebGLConstants;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>The indices of the vertices of a draw, read when they are needed: consecutive vertices, or the element array buffer.</summary>
internal readonly struct WebGLIndexStream
{
    private readonly byte[]? _data;
    private readonly int _start;
    private readonly uint _type;
    private readonly long _restartIndex;

    /// <summary>The vertices of <c>drawArrays</c>.</summary>
    public WebGLIndexStream(int first, int count)
    {
        _start = first;
        Count = count;
        _restartIndex = -1;
    }

    /// <summary>The vertices of <c>drawElements</c>: the indices are in the data of the element array buffer, from an offset.</summary>
    public WebGLIndexStream(byte[] data, int offset, uint type, int count, bool primitiveRestart)
    {
        _data = data;
        _start = offset;
        _type = type;
        Count = count;

        // WebGL 2: the primitive restart index is always enabled (https://registry.khronos.org/webgl/specs/latest/2.0/#4.1.4)
        _restartIndex = !primitiveRestart ? -1 : type switch { UNSIGNED_BYTE => 0xFF, UNSIGNED_SHORT => 0xFFFF, _ => 0xFFFFFFFFL };
        HasRestart = primitiveRestart;
    }

    public int Count { get; }

    /// <summary>Whether the vertices are consecutive.</summary>
    public bool IsSequential => _data is null;

    /// <summary>Whether an index can be -1: it separates two primitives.</summary>
    public bool HasRestart { get; }

    /// <summary>Gets the index of a vertex, or -1 for the primitive restart index.</summary>
    public int this[int position] => _data is null ? _start + position : (int)GetElement(position);

    /// <summary>Gets the largest index, or -1 when there is none.</summary>
    /// <param name="checkInterrupt">Throws when the draw must stop.</param>
    public long GetMaxIndex(Action? checkInterrupt)
    {
        if (_data is null)
            return Count == 0 ? -1 : _start + (long)Count - 1;

        var max = -1L;
        for (var i = 0; i < Count; i++)
        {
            max = Math.Max(max, GetElement(i));
            if (i % 65536 == 65535)
            {
                checkInterrupt?.Invoke();
            }
        }

        return max;
    }

    private long GetElement(int position)
    {
        long index = _type switch
        {
            UNSIGNED_BYTE => _data![_start + position],
            UNSIGNED_SHORT => BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(_start + (position * 2))),
            _ => BinaryPrimitives.ReadUInt32LittleEndian(_data.AsSpan(_start + (position * 4))),
        };

        return index == _restartIndex ? -1 : index;
    }
}

/// <summary>A vertex after the vertex shader, in clip coordinates.</summary>
internal sealed class WebGLVertex(int varyingComponentCount)
{
    public GlslVertexOutput Output { get; } = new() { Varyings = new float[varyingComponentCount] };

    /// <summary>The index of the vertex in the attribute arrays.</summary>
    public int Index { get; set; } = -1;

    public int Instance { get; set; }

    public Vector4 Position
    {
        get => Output.Position;
        set => Output.Position = value;
    }

    public float PointSize => Output.PointSize;

    public float[] Varyings => Output.Varyings;

    public void CopyFrom(WebGLVertex other)
    {
        Output.Position = other.Output.Position;
        Output.PointSize = other.Output.PointSize;
        other.Output.Varyings.CopyTo(Output.Varyings, 0);
        Index = other.Index;
        Instance = other.Instance;
    }
}

/// <summary>
/// The vertices of a draw that were processed last, as the post-transform cache of a GPU: the vertex shader runs again for a
/// vertex that is used after it left the cache. The memory of a draw does not depend on its number of vertices.
/// </summary>
internal sealed class WebGLVertexCache
{
    /// <summary>The size for consecutive vertices: the primitives use the last three vertices, and the ones given to <see cref="Keep"/>.</summary>
    public const int SequentialSize = 4;

    /// <summary>The largest size: a mesh of fewer vertices processes each of them once.</summary>
    private const int MaxSize = 4096;

    /// <summary>The number of the last vertices that stay valid after they left the cache: more than a primitive needs.</summary>
    private const int EvictedCount = 4;

    private readonly WebGLRenderingContextBase _context;
    private readonly GlslProgram _program;
    private readonly IGlslEnvironment _environment;
    private readonly GlslAttributeValue[] _attributes = new GlslAttributeValue[WebGLLimits.MaxVertexAttribs];
    private readonly WebGLVertex?[] _vertices;
    private readonly WebGLVertex?[] _evicted = new WebGLVertex?[EvictedCount];
    private WebGLVertex? _kept;
    private int _nextEvicted;

    public WebGLVertexCache(WebGLRenderingContextBase context, GlslProgram program, IGlslEnvironment environment, long vertexCount)
    {
        _context = context;
        _program = program;
        _environment = environment;
        _vertices = new WebGLVertex?[BitOperations.RoundUpToPowerOf2((uint)Math.Clamp(vertexCount, SequentialSize, MaxSize))];
    }

    /// <summary>Gets a processed vertex. It is valid until the next <see cref="EvictedCount"/> calls.</summary>
    public WebGLVertex Get(int index, int instance)
    {
        ref var slot = ref _vertices[index & (_vertices.Length - 1)];
        if (slot is { } cached && cached.Index == index && cached.Instance == instance)
            return cached;

        // The replaced vertex can belong to the current primitive: it is only reused after the next ones
        var vertex = _evicted[_nextEvicted] ?? new WebGLVertex(_program.VaryingComponentCount);
        _evicted[_nextEvicted] = slot;
        _nextEvicted = (_nextEvicted + 1) % EvictedCount;
        slot = vertex;

        _context.FetchAttributes(_attributes, index, instance);
        _program.RunVertex(_attributes, index, instance, _environment, vertex.Output);
        vertex.Index = index;
        vertex.Instance = instance;
        return vertex;
    }

    /// <summary>Copies a vertex that all the primitives of a strip use: the copy is valid until the next call of this method.</summary>
    public WebGLVertex Keep(WebGLVertex vertex)
    {
        _kept ??= new WebGLVertex(_program.VaryingComponentCount);
        _kept.CopyFrom(vertex);
        return _kept;
    }
}
