namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Encodes the samples of an image into a JPEG XR codestream from top to bottom, one row of macroblocks at a time: the
/// memory depends on the width of the image, and on the coded bytes, which are kept because the index table and the
/// container precede them.
/// </summary>
internal sealed class JpegXrCodestreamEncoder : IDisposable
{
    private readonly JpegXrCodestreamHeader _header;
    private readonly JpegXrPlaneTransformer[] _components;
    private readonly JpegXrMacroblockEncoder _encoder;
    private readonly JpegXrTileContext[] _contexts;
    private readonly JpegXrBitstreamWriter[] _writers;
    private readonly long[] _packetOffsets;
    private readonly JpegXrBitstreamWriter _headerWriter;
    private readonly PooledPayloadWriter _payload;
    private readonly AllocationCharge _charge;
    private int _packetCount;
    private int _tileRow = -1;

    public JpegXrCodestreamEncoder(JpegXrCodestreamHeader header, AllocationScope scope)
    {
        _header = header;
        var tileColumns = header.TileColumns.Length - 1;
        var packetCount = checked(tileColumns * (header.TileRows.Length - 1));
        _charge = scope.Charge(JpegXrPredictor.GetStateLength(header.Plane.ComponentCount, header.MacroblockColumns) + ((long)tileColumns * JpegXrTileContext.ApproximateSize) + (packetCount * (long)sizeof(long)), AllocationKind.Temporary);
        _components = new JpegXrPlaneTransformer[header.Plane.ComponentCount];
        _encoder = new JpegXrMacroblockEncoder(header.Plane, header.MacroblockColumns);
        _contexts = new JpegXrTileContext[tileColumns];
        _writers = new JpegXrBitstreamWriter[tileColumns];
        _packetOffsets = new long[packetCount];
        for (var i = 0; i < tileColumns; i++)
        {
            _contexts[i] = new JpegXrTileContext(header.Plane.ColorFormat);
            _writers[i] = new JpegXrBitstreamWriter(scope);
        }

        _headerWriter = new JpegXrBitstreamWriter(scope);
        _payload = new PooledPayloadWriter(scope);
        try
        {
            for (var i = 0; i < _components.Length; i++)
            {
                _components[i] = new JpegXrPlaneTransformer(header, i, scope);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Gets the header of the codestream, once it is complete.</summary>
    public ReadOnlyMemory<byte> HeaderBytes => _headerWriter.WrittenMemory;

    /// <summary>Gets the packets of the codestream, once it is complete.</summary>
    public ReadOnlyMemory<byte> Packets => _payload.WrittenMemory;

    /// <summary>Gets a component, whose samples of the next row of macroblocks the caller fills.</summary>
    public JpegXrPlaneTransformer GetComponent(int component) => _components[component];

    /// <summary>Encodes what the samples of a row of macroblocks complete: the previous row.</summary>
    /// <param name="row">The index of the row of macroblocks, or the number of rows to complete the codestream.</param>
    public void EncodeRow(int row)
    {
        foreach (var component in _components)
        {
            component.Process(row);
        }

        if (row > 0)
        {
            EncodeMacroblocks(row - 1);
        }

        if (row == _header.MacroblockRows)
        {
            _header.Write(_headerWriter, _packetOffsets);
            return;
        }

        foreach (var component in _components)
        {
            component.Advance();
        }
    }

    public void Dispose()
    {
        foreach (var component in _components)
        {
            component?.Dispose();
        }

        foreach (var writer in _writers)
        {
            writer.Dispose();
        }

        _headerWriter.Dispose();
        _payload.Dispose();
        _charge.Dispose();
    }

    private void EncodeMacroblocks(int row)
    {
        var isTopmost = row == _header.TileRows[_tileRow + 1];
        if (isTopmost)
        {
            _tileRow++;
            for (var tile = 0; tile < _writers.Length; tile++)
            {
                // The start code, then the location hash of the tile, which decoders ignore
                _contexts[tile].Reset();
                _writers[tile].Write(1, 24);
                _writers[tile].Write((uint)((((_tileRow * _writers.Length) + tile) & 0x1F) << 3), 8);
            }
        }

        for (var tile = 0; tile < _writers.Length; tile++)
        {
            var start = _header.TileColumns[tile];
            var end = _header.TileColumns[tile + 1];
            for (var column = start; column < end; column++)
            {
                _encoder.Encode(_contexts[tile], _writers[tile], column, start, end, isTopmost, _components);
            }
        }

        _encoder.EndRow();
        if (row + 1 != _header.TileRows[_tileRow + 1])
            return;

        foreach (var writer in _writers)
        {
            writer.Align();
            _packetOffsets[_packetCount++] = _payload.Length;
            _payload.Write(writer.WrittenSpan);
            writer.Reset();
        }
    }
}
