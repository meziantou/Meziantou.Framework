using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Formats;

namespace Meziantou.Framework.Pdf.Editing;

/// <summary>
/// Splits a scanned page into the layers of mixed raster content: a mask of the text at the resolution of the scan,
/// compressed without loss with CCITT Group 4; a foreground, the colors of the text, and a background, the paper and the
/// pictures, both at a low resolution and compressed with JPEG. The page paints the background, then the foreground where
/// the mask is black.
/// </summary>
internal static class ScanCompressor
{
    // The pixels darker than their neighborhood and than this can be text: the light marks of the paper stay in the background
    private const int MaxInkLuminance = 208;

    // The pixels darker than this are text, or a dark area that the components find to be a picture: without it, only the
    // edges of a dark area are darker than their neighborhood
    private const int DarkLuminance = 96;

    // The weight of the deviation in Sauvola's threshold: low, so that the light edges of thin strokes are text
    private const double SauvolaK = 0.2;

    // A component of fewer pixels is a speck of the paper
    private const int MinComponentArea = 2;

    // The pixels of the scan, at most: the labels of the components take 4 bytes each
    private const long MaxPixels = 200_000_000;

    private static readonly (int X, int Y)[] Neighbors = [(-1, 0), (1, 0), (0, -1), (0, 1)];

    /// <summary>Creates the layers of a scan; <see langword="null"/> when it has no text.</summary>
    public static ScanLayers? Split(Image<Rgba32> image, double resolution, PdfScanCompressionOptions options)
    {
        var width = image.Width;
        var height = image.Height;
        var count = (long)width * height;
        if (count > MaxPixels)
            throw new PdfResourceLimitException($"The scan has more than {MaxPixels} pixels");

        var pixels = (int)count;
        var rgb = new byte[pixels * 3];
        var luminance = new byte[pixels];
        var isGray = true;
        image.Frames[0].ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                var row = rows.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    var i = (y * width) + x;
                    var pixel = row[x];
                    rgb[3 * i] = pixel.R;
                    rgb[(3 * i) + 1] = pixel.G;
                    rgb[(3 * i) + 2] = pixel.B;
                    luminance[i] = (byte)(((pixel.R * 2126) + (pixel.G * 7152) + (pixel.B * 722) + 5000) / 10000);
                    isGray &= pixel.R == pixel.G && pixel.G == pixel.B;
                }
            }
        });

        var ink = FindInk(luminance, width, height, resolution);
        if (!RemoveSpecksAndPictures(ink, width, height))
            return null;

        var mask = PdfImage.FromBilevel(PackBits(ink, width, height), width, height, PdfBilevelCompression.CcittGroup4).AsStencilMask();
        var encoder = new JpegEncoder { Quality = options.JpegQuality };
        var foreground = CreateForeground(rgb, luminance, ink, width, height, Math.Min(1, options.ForegroundResolution / resolution), isGray, encoder);
        var background = CreateBackground(rgb, ink, width, height, resolution, Math.Min(1, options.BackgroundResolution / resolution), isGray, encoder);
        return new ScanLayers(background, foreground.WithExplicitMask(mask), background.EncodedLength + foreground.EncodedLength + mask.EncodedLength);
    }

    /// <summary>Finds the pixels of the text: darker than their neighborhood (Sauvola's threshold) and dark enough, or dark.</summary>
    private static bool[] FindInk(byte[] luminance, int width, int height, double resolution)
    {
        // A window of about a tenth of an inch: a few lines of text
        var window = Math.Clamp((int)(resolution / 10) | 1, 15, 101);
        using var gray = Image.ImportPixelBytes<Gray8>(luminance, width, height);
        gray.Threshold(new ThresholdOptions { Method = ThresholdMethod.Sauvola, WindowSize = window, SauvolaK = SauvolaK });
        var ink = new bool[luminance.Length];
        gray.Frames[0].ProcessPixelRows(rows =>
        {
            for (var y = 0; y < rows.Height; y++)
            {
                var row = rows.GetRowSpan(y);
                for (var x = 0; x < row.Length; x++)
                {
                    var i = (y * width) + x;
                    ink[i] = (row[x].Value == 0 && luminance[i] <= MaxInkLuminance) || luminance[i] <= DarkLuminance;
                }
            }
        });

        return ink;
    }

    /// <summary>
    /// Removes from the text the specks and the pictures: the components (8-connected) of very few pixels, and those that
    /// fill most of a large box. Returns whether text remains.
    /// </summary>
    private static bool RemoveSpecksAndPictures(bool[] ink, int width, int height)
    {
        // Two passes: the labels of the neighbors above and on the left, joined by union-find
        var labels = new int[ink.Length];
        var parents = new List<int> { 0 };
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = (y * width) + x;
                if (!ink[i])
                    continue;

                var label = 0;
                Join(ref label, x > 0 ? labels[i - 1] : 0);
                if (y > 0)
                {
                    Join(ref label, x > 0 ? labels[i - width - 1] : 0);
                    Join(ref label, labels[i - width]);
                    Join(ref label, x + 1 < width ? labels[i - width + 1] : 0);
                }

                if (label == 0)
                {
                    label = parents.Count;
                    parents.Add(label);
                }

                labels[i] = label;
            }
        }

        var components = parents.Count;
        var area = new int[components];
        var left = new int[components];
        var top = new int[components];
        var right = new int[components];
        var bottom = new int[components];
        left.AsSpan().Fill(int.MaxValue);
        top.AsSpan().Fill(int.MaxValue);
        for (var i = 0; i < ink.Length; i++)
        {
            if (labels[i] == 0)
                continue;

            var root = labels[i] = Find(labels[i]);
            var (x, y) = (i % width, i / width);
            area[root]++;
            left[root] = Math.Min(left[root], x);
            right[root] = Math.Max(right[root], x);
            top[root] = Math.Min(top[root], y);
            bottom[root] = Math.Max(bottom[root], y);
        }

        var pictureArea = (long)ink.Length / 100;
        var removed = new bool[components];
        for (var label = 1; label < components; label++)
        {
            if (area[label] == 0)
                continue;

            var box = (long)(right[label] - left[label] + 1) * (bottom[label] - top[label] + 1);
            removed[label] = area[label] < MinComponentArea || (box > pictureArea && area[label] > box / 2);
        }

        var hasInk = false;
        for (var i = 0; i < ink.Length; i++)
        {
            if (labels[i] != 0 && removed[labels[i]])
            {
                ink[i] = false;
            }

            hasInk |= ink[i];
        }

        return hasInk;

        void Join(ref int label, int other)
        {
            if (other == 0)
                return;

            other = Find(other);
            if (label == 0)
            {
                label = other;
            }
            else if (label != other)
            {
                var (low, high) = label < other ? (label, other) : (other, label);
                parents[high] = low;
                label = low;
            }
        }

        int Find(int label)
        {
            while (parents[label] != label)
            {
                parents[label] = parents[parents[label]];
                label = parents[label];
            }

            return label;
        }
    }

    /// <summary>Packs the pixels of the text in rows of bits, a set bit for black, as <see cref="PdfImage.FromBilevel"/> reads them.</summary>
    private static byte[] PackBits(bool[] ink, int width, int height)
    {
        var stride = (width + 7) / 8;
        var bits = new byte[stride * height];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (ink[(y * width) + x])
                {
                    bits[(y * stride) + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                }
            }
        }

        return bits;
    }

    /// <summary>Creates the foreground: in each cell, the color of its text, the darkest pixels weighing the most; elsewhere the mean color of the text.</summary>
    private static PdfImage CreateForeground(byte[] rgb, byte[] luminance, bool[] ink, int width, int height, double scale, bool isGray, JpegEncoder encoder)
    {
        var cellWidth = Math.Max(1, (int)Math.Ceiling(width * scale));
        var cellHeight = Math.Max(1, (int)Math.Ceiling(height * scale));
        var sums = new double[cellWidth * cellHeight * 3];
        var weights = new double[cellWidth * cellHeight];
        Span<double> total = stackalloc double[4];
        for (var y = 0; y < height; y++)
        {
            var cellY = (int)((long)y * cellHeight / height);
            for (var x = 0; x < width; x++)
            {
                var i = (y * width) + x;
                if (!ink[i])
                    continue;

                // The edges of the glyphs mix the ink with the paper
                var darkness = 256 - luminance[i];
                double weight = darkness * darkness;
                var cell = (cellY * cellWidth) + (int)((long)x * cellWidth / width);
                for (var c = 0; c < 3; c++)
                {
                    sums[(3 * cell) + c] += weight * rgb[(3 * i) + c];
                    total[c] += weight * rgb[(3 * i) + c];
                }

                weights[cell] += weight;
                total[3] += weight;
            }
        }

        var samples = new byte[cellWidth * cellHeight * 3];
        for (var cell = 0; cell < weights.Length; cell++)
        {
            for (var c = 0; c < 3; c++)
            {
                var value = weights[cell] > 0 ? sums[(3 * cell) + c] / weights[cell] : total[3] > 0 ? total[c] / total[3] : 0;
                samples[(3 * cell) + c] = (byte)Math.Clamp(Math.Round(value, MidpointRounding.AwayFromZero), 0, 255);
            }
        }

        return Encode(samples, cellWidth, cellHeight, isGray, encoder);
    }

    /// <summary>Creates the background: in each cell, the mean color of its pixels that are not text nor next to it; the cells with none take the colors around them.</summary>
    private static PdfImage CreateBackground(byte[] rgb, bool[] ink, int width, int height, double resolution, double scale, bool isGray, JpegEncoder encoder)
    {
        var cellWidth = Math.Max(1, (int)Math.Ceiling(width * scale));
        var cellHeight = Math.Max(1, (int)Math.Ceiling(height * scale));

        // The pixels next to the text mix its ink with the paper: about 1/150 inch around it
        var radius = Math.Max(1, (int)Math.Round(resolution / 150, MidpointRounding.AwayFromZero));
        var near = Dilate(ink, width, height, radius);
        var sums = new long[cellWidth * cellHeight * 3];
        var counts = new int[cellWidth * cellHeight];
        for (var y = 0; y < height; y++)
        {
            var cellY = (int)((long)y * cellHeight / height);
            for (var x = 0; x < width; x++)
            {
                var i = (y * width) + x;
                if (near[i])
                    continue;

                var cell = (cellY * cellWidth) + (int)((long)x * cellWidth / width);
                sums[3 * cell] += rgb[3 * i];
                sums[(3 * cell) + 1] += rgb[(3 * i) + 1];
                sums[(3 * cell) + 2] += rgb[(3 * i) + 2];
                counts[cell]++;
            }
        }

        var samples = new byte[cellWidth * cellHeight * 3];
        var filled = new bool[counts.Length];
        var any = false;
        for (var cell = 0; cell < counts.Length; cell++)
        {
            if (counts[cell] == 0)
                continue;

            for (var c = 0; c < 3; c++)
            {
                samples[(3 * cell) + c] = (byte)((sums[(3 * cell) + c] + (counts[cell] / 2)) / counts[cell]);
            }

            filled[cell] = true;
            any = true;
        }

        if (!any)
        {
            samples.AsSpan().Fill(255);
        }
        else
        {
            FillEmptyCells(samples, filled, cellWidth, cellHeight);
        }

        return Encode(samples, cellWidth, cellHeight, isGray, encoder);
    }

    /// <summary>Gives the cells without a color the mean color of their filled neighbors, pass after pass.</summary>
    private static void FillEmptyCells(byte[] samples, bool[] filled, int width, int height)
    {
        // A pass fills the empty cells next to the ones the pass before filled: the others have no filled neighbor yet
        var next = new List<int>();
        var following = new List<int>();
        var isQueued = new bool[filled.Length];
        for (var cell = 0; cell < filled.Length; cell++)
        {
            if (filled[cell])
            {
                AddEmptyNeighbors(cell, next);
            }
        }

        while (next.Count > 0)
        {
            foreach (var cell in next)
            {
                var (x, y) = (cell % width, cell / width);
                var red = 0;
                var green = 0;
                var blue = 0;
                var count = 0;
                foreach (var (dx, dy) in Neighbors)
                {
                    var (nx, ny) = (x + dx, y + dy);
                    if (nx < 0 || ny < 0 || nx >= width || ny >= height || !filled[(ny * width) + nx])
                        continue;

                    var neighbor = (ny * width) + nx;
                    red += samples[3 * neighbor];
                    green += samples[(3 * neighbor) + 1];
                    blue += samples[(3 * neighbor) + 2];
                    count++;
                }

                samples[3 * cell] = (byte)((red + (count / 2)) / count);
                samples[(3 * cell) + 1] = (byte)((green + (count / 2)) / count);
                samples[(3 * cell) + 2] = (byte)((blue + (count / 2)) / count);
            }

            foreach (var cell in next)
            {
                filled[cell] = true;
            }

            following.Clear();
            foreach (var cell in next)
            {
                AddEmptyNeighbors(cell, following);
            }

            (next, following) = (following, next);
        }

        void AddEmptyNeighbors(int cell, List<int> cells)
        {
            var (x, y) = (cell % width, cell / width);
            foreach (var (dx, dy) in Neighbors)
            {
                var (nx, ny) = (x + dx, y + dy);
                if (nx < 0 || ny < 0 || nx >= width || ny >= height)
                    continue;

                var neighbor = (ny * width) + nx;
                if (!filled[neighbor] && !isQueued[neighbor])
                {
                    isQueued[neighbor] = true;
                    cells.Add(neighbor);
                }
            }
        }
    }

    /// <summary>Gets the pixels at most <paramref name="radius"/> pixels from a pixel of the text, horizontally and vertically.</summary>
    private static bool[] Dilate(bool[] ink, int width, int height, int radius)
    {
        // Rows, then columns: a square of 2 * radius + 1 pixels
        var rows = new bool[ink.Length];
        for (var y = 0; y < height; y++)
        {
            var last = int.MinValue / 2;
            for (var x = 0; x < width; x++)
            {
                if (ink[(y * width) + x])
                {
                    last = x;
                }

                rows[(y * width) + x] = x - last <= radius;
            }

            last = int.MaxValue / 2;
            for (var x = width - 1; x >= 0; x--)
            {
                if (ink[(y * width) + x])
                {
                    last = x;
                }

                rows[(y * width) + x] |= last - x <= radius;
            }
        }

        var result = new bool[ink.Length];
        for (var x = 0; x < width; x++)
        {
            var last = int.MinValue / 2;
            for (var y = 0; y < height; y++)
            {
                if (rows[(y * width) + x])
                {
                    last = y;
                }

                result[(y * width) + x] = y - last <= radius;
            }

            last = int.MaxValue / 2;
            for (var y = height - 1; y >= 0; y--)
            {
                if (rows[(y * width) + x])
                {
                    last = y;
                }

                result[(y * width) + x] |= last - y <= radius;
            }
        }

        return result;
    }

    private static PdfImage Encode(byte[] rgb, int width, int height, bool isGray, JpegEncoder encoder)
    {
        if (isGray)
        {
            var gray = new byte[width * height];
            for (var i = 0; i < gray.Length; i++)
            {
                gray[i] = rgb[3 * i];
            }

            using var grayImage = Image.ImportPixelBytes<Gray8>(gray, width, height);
            return PdfImage.FromImageAsJpeg(grayImage, encoder);
        }

        using var image = Image.ImportPixelBytes<Rgb24>(rgb, width, height);
        return PdfImage.FromImageAsJpeg(image, encoder);
    }

    /// <summary>The layers of a scan: the background, the foreground with its mask, and the size of their data.</summary>
    internal sealed record ScanLayers(PdfImage Background, PdfImage Foreground, long Size);
}
