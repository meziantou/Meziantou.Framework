using System.Buffers.Binary;
using Meziantou.Framework.Compression.Internals.Ppmd;

namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>
/// Keeps the PPMd model of the last folder for the next one: the archive chooses the size of the model, up to several GiB,
/// whatever the size of the folder is, and a used model is initialized without clearing its memory. One thread uses it.
/// </summary>
internal sealed class SevenZipPpmdModelCache
{
    private Ppmd7Model? _model;
    private uint _memorySize;

    /// <summary>Gets a model to initialize: the one kept, when it has the right size, or a new one.</summary>
    public Ppmd7Model Rent(uint memorySize)
    {
        var model = _memorySize == memorySize ? _model : null;
        _model = null;
        return model ?? new Ppmd7Model(memorySize);
    }

    /// <summary>Keeps a model that its decoder does not use anymore.</summary>
    public void Return(Ppmd7Model model, uint memorySize)
    {
        _model = model;
        _memorySize = memorySize;
    }

    /// <summary>Releases the model when a folder does not use it, so that its memory is not added to the one of the folder.</summary>
    public void Trim(SevenZipFolder folder)
    {
        if (_model is not null && !Array.Exists(folder.Coders, coder => coder.MethodId is SevenZipMethodId.Ppmd && coder.Properties.Length >= 5 && BinaryPrimitives.ReadUInt32LittleEndian(coder.Properties.AsSpan(1)) == _memorySize))
        {
            Clear();
        }
    }

    public void Clear() => _model = null;
}
