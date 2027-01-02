namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Decodes the samples of a JPEG XR codestream from top to bottom, one row of macroblocks at a time. The tiles of a row of
/// tiles are decoded together, and so are the bands of the frequency order: the memory depends on the width of the image
/// only.
/// </summary>
internal sealed class JpegXrCodestreamDecoder : IDisposable
{
    private readonly JpegXrCodestreamHeader _header;
    private readonly PooledBuffer _data;
    private readonly ImageCodecContext _context;
    private readonly Plane[] _planes;
    private readonly JpegXrBandReaders[] _readers;
    private readonly List<AllocationCharge> _charges = [];
    private int _tileRow = -1;
    private int _nextRow;

    /// <summary>Creates a decoder.</summary>
    /// <param name="header">The header of the codestream.</param>
    /// <param name="data">The codestream; the caller disposes it.</param>
    /// <param name="context">The operation context.</param>
    public JpegXrCodestreamDecoder(JpegXrCodestreamHeader header, PooledBuffer data, ImageCodecContext context)
    {
        _header = header;
        _data = data;
        _context = context;
        var tileColumns = header.TileColumns.Length - 1;
        _planes = new Plane[header.AlphaPlane is null ? 1 : 2];
        _readers = new JpegXrBandReaders[tileColumns];
        try
        {
            _charges.Add(context.Scope.Charge((long)tileColumns * _planes.Length * (JpegXrTileContext.ApproximateSize + (header.Plane.ComponentCount * JpegXrQuantizers.ApproximateComponentSize)), AllocationKind.DecoderState));
            for (var i = 0; i < _planes.Length; i++)
            {
                var plane = i == 0 ? header.Plane : header.AlphaPlane!;
                _charges.Add(context.Scope.Charge(JpegXrMacroblockDecoder.GetStateLength(plane, header.MacroblockColumns), AllocationKind.DecoderState));
                _planes[i] = new Plane(header, plane);
                _planes[i].RentSamples(context.Scope);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Gets a component of the color plane.</summary>
    public JpegXrPlaneReconstructor GetComponent(int component) => _planes[0].Components[component]!;

    /// <summary>Gets the component of the interleaved alpha plane.</summary>
    public JpegXrPlaneReconstructor GetAlpha() => _planes[1].Components[0]!;

    /// <summary>Decodes up to a row of macroblocks, whose samples the components then hold.</summary>
    /// <param name="row">The index of the row, not before the one of the last call.</param>
    public void MoveTo(int row)
    {
        // The last rows of a macroblock depend on the next row of macroblocks
        while (_nextRow <= row + 1)
        {
            _context.CancellationToken.ThrowIfCancellationRequested();
            if (_nextRow > 0)
            {
                foreach (var plane in _planes)
                {
                    plane.Advance();
                }
            }

            if (_nextRow < _header.MacroblockRows)
            {
                DecodeRow(_nextRow);
            }

            foreach (var plane in _planes)
            {
                plane.Process(_nextRow);
            }

            _nextRow++;
        }
    }

    public void Dispose()
    {
        foreach (var plane in _planes)
        {
            plane?.Dispose();
        }

        foreach (var charge in _charges)
        {
            charge.Dispose();
        }

        _charges.Clear();
    }

    private void DecodeRow(int row)
    {
        var isTopmost = row == _header.TileRows[_tileRow + 1];
        if (isTopmost)
        {
            _tileRow++;
            OpenTiles();
        }

        for (var tile = 0; tile < _readers.Length; tile++)
        {
            ref readonly var readers = ref _readers[tile];
            var start = _header.TileColumns[tile];
            var end = _header.TileColumns[tile + 1];
            for (var column = start; column < end; column++)
            {
                foreach (var plane in _planes)
                {
                    plane.Decode(tile, readers, column, start, end, isTopmost);
                }

                readers.Dc.EnsureNotPastEnd();
                if (_header.IsFrequencyOrder)
                {
                    readers.LowPass.EnsureNotPastEnd();
                    readers.HighPass.EnsureNotPastEnd();
                    readers.Flexbits.EnsureNotPastEnd();
                }
            }
        }

        foreach (var plane in _planes)
        {
            plane.EndRow();
        }
    }

    /// <summary>Reads the headers of the tiles of a row of tiles.</summary>
    private void OpenTiles()
    {
        for (var tile = 0; tile < _readers.Length; tile++)
        {
            foreach (var plane in _planes)
            {
                plane.StartTile(tile);
            }

            var packet = ((_tileRow * _readers.Length) + tile) * _header.PacketsPerTile;
            var dc = OpenPacket(packet);
            if (!_header.IsFrequencyOrder)
            {
                ReadTrimmedBits(tile, dc);
                _readers[tile] = new JpegXrBandReaders(dc, dc, dc, dc);
            }
            else
            {
                var bands = _header.Plane.BandCount;
                var lowPass = bands > 1 ? OpenPacket(packet + 1) : dc;
                var highPass = bands > 2 ? OpenPacket(packet + 2) : dc;
                var flexbits = dc;
                if (bands > 3)
                {
                    flexbits = OpenPacket(packet + 3);
                    ReadTrimmedBits(tile, flexbits);
                }

                _readers[tile] = new JpegXrBandReaders(dc, lowPass, highPass, flexbits);
            }

            foreach (var plane in _planes)
            {
                plane.ReadDcQuantizers(tile, _readers[tile].Dc);
            }

            foreach (var plane in _planes)
            {
                plane.ReadLowPassQuantizers(tile, _readers[tile].LowPass);
            }

            foreach (var plane in _planes)
            {
                plane.ReadHighPassQuantizers(tile, _readers[tile].HighPass);
            }
        }
    }

    private JpegXrBitReader OpenPacket(int index)
    {
        var reader = new JpegXrBitReader(_data.RawBuffer, (int)_header.PacketOffsets[index], _data.Length);

        // A start code, then a byte that decoders ignore
        if (reader.Read(24) != 1)
            throw JpegXrFormat.Invalid("A tile of the JPEG XR image does not start with its start code.");

        reader.Skip(8);
        return reader;
    }

    private void ReadTrimmedBits(int tile, JpegXrBitReader reader)
    {
        if (!_header.HasTrimmedFlexbits)
            return;

        var bits = (int)reader.Read(4);
        foreach (var plane in _planes)
        {
            plane.SetTrimmedBits(tile, bits);
        }
    }

    private sealed class Plane : IDisposable
    {
        private readonly JpegXrCodestreamHeader _header;
        private readonly JpegXrPlaneHeader _plane;
        private readonly JpegXrMacroblockDecoder _decoder;
        private readonly JpegXrTileContext[] _contexts;
        private readonly JpegXrQuantizers[] _quantizers;
        private readonly PooledBuffer[] _coefficients;

        public Plane(JpegXrCodestreamHeader header, JpegXrPlaneHeader plane)
        {
            _header = header;
            _plane = plane;
            _decoder = new JpegXrMacroblockDecoder(plane, header.MacroblockColumns, header.IsFrequencyOrder);
            var tileColumns = header.TileColumns.Length - 1;
            _contexts = new JpegXrTileContext[tileColumns];
            _quantizers = new JpegXrQuantizers[tileColumns];
            for (var i = 0; i < tileColumns; i++)
            {
                _contexts[i] = new JpegXrTileContext(plane.ColorFormat);
                _quantizers[i] = new JpegXrQuantizers(plane.ComponentCount, plane.IsScaled);
            }

            Components = new JpegXrPlaneReconstructor?[plane.ComponentCount];
            _coefficients = new PooledBuffer[plane.ComponentCount];
        }

        public JpegXrPlaneReconstructor?[] Components { get; }

        public void RentSamples(AllocationScope scope)
        {
            for (var i = 0; i < Components.Length; i++)
            {
                Components[i] = new JpegXrPlaneReconstructor(_header, _plane, i, scope);
            }
        }

        public void StartTile(int tile)
        {
            _contexts[tile].Reset();
            _quantizers[tile].CopyFrom(_plane.Quantizers);
        }

        public void SetTrimmedBits(int tile, int bits) => _contexts[tile].TrimmedBits = bits;

        public void ReadDcQuantizers(int tile, JpegXrBitReader reader)
        {
            if (!_plane.IsDcUniform)
            {
                _quantizers[tile].ReadDc(reader);
            }
        }

        public void ReadLowPassQuantizers(int tile, JpegXrBitReader reader)
        {
            if (!_plane.HasLowPass || _plane.IsLowPassUniform)
                return;

            if (reader.ReadBoolean())
            {
                _quantizers[tile].UseDcForLowPass();
            }
            else
            {
                _quantizers[tile].ReadLowPass(reader, (int)reader.Read(4) + 1);
            }
        }

        public void ReadHighPassQuantizers(int tile, JpegXrBitReader reader)
        {
            if (!_plane.HasHighPass || _plane.IsHighPassUniform)
                return;

            if (reader.ReadBoolean())
            {
                _quantizers[tile].UseLowPassForHighPass();
            }
            else
            {
                _quantizers[tile].ReadHighPass(reader, (int)reader.Read(4) + 1);
            }
        }

        public void Decode(int tile, in JpegXrBandReaders readers, int column, int start, int end, bool isTopmost)
        {
            if (column == 0)
            {
                for (var i = 0; i < Components.Length; i++)
                {
                    _coefficients[i] = Components[i]!.Coefficients;
                }
            }

            _decoder.Decode(_contexts[tile], _quantizers[tile], readers, column, start, end, isTopmost, _coefficients);
            if (_header.IsLegacyTransform)
            {
                SetLegacyQuantizers(tile, column);
            }
        }

        public void EndRow() => _decoder.EndRow();

        public void Advance()
        {
            foreach (var component in Components)
            {
                component!.Advance();
            }
        }

        public void Process(int row)
        {
            if (row == _header.MacroblockRows && _header.IsLegacyTransform)
            {
                // The legacy decoder filters the last rows with the quantizer of the last macroblock
                for (var tile = 0; tile < _quantizers.Length; tile++)
                {
                    for (var column = _header.TileColumns[tile]; column < _header.TileColumns[tile + 1]; column++)
                    {
                        SetLegacyQuantizers(tile, column);
                    }
                }
            }

            foreach (var component in Components)
            {
                component!.Process(row);
            }
        }

        public void Dispose()
        {
            foreach (var component in Components)
            {
                component?.Dispose();
            }
        }

        private void SetLegacyQuantizers(int tile, int column)
        {
            var quantizers = _quantizers[tile];
            var index = Math.Min(_decoder.HighPassIndex, quantizers.HighPassCount - 1);
            for (var i = 0; i < Components.Length; i++)
            {
                // The legacy decoder takes the quantizers of the first two components for subsampled chroma
                var component = i > 0 && _plane.IsSubsampled ? i - 1 : i;
                Components[i]!.SetLegacyQuantizer(column, _plane.HasHighPass ? quantizers.GetHighPass(component, index) : int.MaxValue);
            }
        }
    }
}
