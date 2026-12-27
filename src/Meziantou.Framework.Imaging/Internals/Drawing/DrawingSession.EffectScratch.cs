using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <content>The rows that the workers of the blurs, the shadows and the color matrices compute in (<see cref="EffectWorkers"/>).</content>
internal sealed partial class DrawingSession
{
    // The scratch of the workers, the calling thread being the first one; kept until the session ends
    private EffectWorkerScratch?[] _effectScratch = [];

    /// <summary>Gets the number of workers of an effect applied to an area of the canvas.</summary>
    private int GetEffectWorkerCount(int width, int height) => EffectWorkers.GetWorkerCount(width, height, _image.Configuration.EffectiveMaxDegreeOfParallelism);

    /// <summary>
    /// Rents what the workers of an effect need: every rental comes before the first pixel that changes. The products of
    /// the coverages with a clip are written to the row of the session by the first worker, and to one of its own by each other.
    /// </summary>
    /// <exception cref="ImageResourceLimitException">The scratch exceeds the allocation limit.</exception>
    private void EnsureEffectScratch(int workers, EffectRows rows)
    {
        if (_effectScratch.Length < workers)
        {
            Array.Resize(ref _effectScratch, workers);
        }

        if (_clipDepth != 0)
        {
            EnsureCoverageRow();
        }

        for (var i = 0; i < workers; i++)
        {
            (_effectScratch[i] ??= new EffectWorkerScratch()).Ensure(_image.Owner.Scope, Width, rows, needsClipRow: i != 0 && _clipDepth != 0);
        }
    }

    /// <summary>Gets the row a worker writes the products of coverages with the clip to.</summary>
    private PooledBuffer? GetEffectClipRow(int worker) => worker == 0 ? _clipRow : _effectScratch[worker]!.ClipRow;

    private void DisposeEffectScratch()
    {
        foreach (var scratch in _effectScratch)
        {
            scratch?.Dispose();
        }

        _effectScratch = [];
    }

    /// <summary>The rows an effect needs for each worker.</summary>
    [Flags]
    private enum EffectRows
    {
        /// <summary>The colors of a row, as samples of the format that is drawn on.</summary>
        Colors = 0x1,

        /// <summary>The colors read by a blur, their products with their alpha, and the sums of a row of its result.</summary>
        Blur = 0x2 | Colors,

        /// <summary>The alpha a shadow is blurred from, the sums of a row of its result, and its coverages.</summary>
        Shadow = 0x4,
    }

    /// <summary>The rows a worker computes in.</summary>
    private sealed class EffectWorkerScratch : IDisposable
    {
        private PooledBuffer? _colors;
        private PooledBuffer? _blurValues;
        private PooledBuffer? _blurPixels;
        private PooledBuffer? _shadowValues;
        private PooledBuffer? _shadowCoverage;

        /// <summary>Gets the row the products of the coverages with the clip are written to.</summary>
        public PooledBuffer? ClipRow { get; private set; }

        /// <summary>Gets four samples per pixel of the canvas: the colors of a row.</summary>
        public Span<ushort> Colors => unsafe(MemoryMarshal.Cast<byte, ushort>(_colors!.Span));

        /// <summary>Gets eight values per pixel of the canvas: the products of the colors a blur reads with their alpha, then its sums.</summary>
        public Span<double> BlurValues => unsafe(MemoryMarshal.Cast<byte, double>(_blurValues!.Span));

        /// <summary>Gets two colors per pixel of the canvas: those a blur reads, then its result.</summary>
        public Span<Rgba64> BlurPixels => unsafe(MemoryMarshal.Cast<byte, Rgba64>(_blurPixels!.Span));

        /// <summary>Gets two values per pixel of the canvas: the alpha a shadow reads, then its sums.</summary>
        public Span<double> ShadowValues => unsafe(MemoryMarshal.Cast<byte, double>(_shadowValues!.Span));

        /// <summary>Gets the coverages of a row of a shadow.</summary>
        public Span<uint> ShadowCoverage => unsafe(MemoryMarshal.Cast<byte, uint>(_shadowCoverage!.Span));

        /// <summary>Rents the rows an effect needs: those the worker already has are kept.</summary>
        /// <exception cref="ImageResourceLimitException">The scratch exceeds the allocation limit.</exception>
        public void Ensure(AllocationScope scope, int width, EffectRows rows, bool needsClipRow)
        {
            if ((rows & EffectRows.Colors) != default)
            {
                _colors ??= ResampleWeights.Rent<ushort>(scope, 4L * width);
            }

            if ((rows & EffectRows.Blur) == EffectRows.Blur)
            {
                _blurValues ??= ResampleWeights.Rent<double>(scope, 8L * width);
                _blurPixels ??= ResampleWeights.Rent<Rgba64>(scope, 2L * width);
            }

            if ((rows & EffectRows.Shadow) != default)
            {
                _shadowValues ??= ResampleWeights.Rent<double>(scope, 2L * width);
                _shadowCoverage ??= ResampleWeights.Rent<uint>(scope, width);
            }

            if (needsClipRow)
            {
                ClipRow ??= ResampleWeights.Rent<uint>(scope, width);
            }
        }

        public void Dispose()
        {
            _colors?.Dispose();
            _blurValues?.Dispose();
            _blurPixels?.Dispose();
            _shadowValues?.Dispose();
            _shadowCoverage?.Dispose();
            ClipRow?.Dispose();
            _colors = _blurValues = _blurPixels = _shadowValues = _shadowCoverage = ClipRow = null;
        }
    }
}
