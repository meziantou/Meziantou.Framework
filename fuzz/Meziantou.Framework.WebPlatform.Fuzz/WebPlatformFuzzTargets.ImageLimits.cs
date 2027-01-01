using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Imaging;
using Meziantou.Framework.WebPlatform.PdfRendering;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the limits of the images (<see cref="ImagingRenderingBackendOptions.MaxPixelsPerImage"/> and
/// <see cref="ImagingRenderingBackendOptions.MaxImageBytesPerPage"/>): the input is the limits, the sizes of the images of a page,
/// and the images shown or hidden before each screenshot. The images that are drawn are the ones that a model of the limits
/// expects, whatever the previous screenshots decoded, and the decoded images never use more than the limit.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int ImageLimitsMaxImages = 8;
    private const int ImageLimitsMaxSteps = 12;

    [FuzzTarget("webplatform-image-limits")]
    [FuzzSeedSource(nameof(GetImageLimitsSeeds))]
    public static void ImageLimits(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
            return;

        // The sizes are from 1x1 to 16x16 pixels (1,024 bytes)
        var maxPixels = data[0] + 1;
        var maxBytes = (data[1] + 1) * 16L;
        var count = (data[2] % ImageLimitsMaxImages) + 1;
        if (data.Length < 3 + count)
            return;

        var sizes = new (int Width, int Height)[count];
        var html = new StringBuilder("<!DOCTYPE html><style>body { margin: 0 } img { display: block; width: 8px; height: 8px } .hidden { visibility: hidden }</style>");
        for (var i = 0; i < count; i++)
        {
            sizes[i] = ((data[3 + i] & 15) + 1, (data[3 + i] >> 4) + 1);
            using var image = new Image<Rgba32>(sizes[i].Width, sizes[i].Height, new Rgba32(0, 255, 0, 255));
            using var stream = new MemoryStream();
            image.Save(stream, new PngEncoder());
            html.Append("<img src='data:image/png;base64,").Append(Convert.ToBase64String(stream.ToArray())).Append("'>");
        }

        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            RenderingBackend = new ImagingRenderingBackend(new ImagingRenderingBackendOptions { MaxPixelsPerImage = maxPixels, MaxImageBytesPerPage = maxBytes }),
            TimeProvider = FrozenTimeProvider.Instance,
            Viewport = new ViewportOptions { Width = 8, Height = 8 * ImageLimitsMaxImages },
        });
        var document = context.Navigate("https://example.com/", _ => html.ToString());
        context.EventLoop.RunUntilIdle();
        var images = document.QuerySelectorAll("img").Cast<HtmlImageElement>().ToArray();
        FuzzAssert.Equal(count, images.Length, "the number of images");

        Verify();
        foreach (var step in data[(3 + count)..Math.Min(data.Length, 3 + count + ImageLimitsMaxSteps)])
        {
            // Each bit is an image
            for (var i = 0; i < count; i++)
            {
                images[i].ClassName = (step & (1 << i)) != 0 ? "hidden" : "";
            }

            Verify();
        }

        // The images over the limits do not prevent the printing
        using var pdf = new MemoryStream();
        context.PrintToPdf(pdf);
        FuzzAssert.True(pdf.Length > 0, "the page is printed");

        void Verify()
        {
            using var screenshot = context.TakeScreenshot();
            var used = new HashSet<(int Width, int Height)>();
            var usedBytes = 0L;
            for (var i = 0; i < count; i++)
            {
                // The images are drawn in the order of the document. The ones that have the same URL are decoded once
                var (width, height) = sizes[i];
                var pixels = width * height;
                FuzzAssert.Equal(pixels <= maxPixels, images[i].NaturalWidth != 0, $"whether the image {i} of {width}x{height} pixels is loaded");
                if (pixels > maxPixels || images[i].ClassName == "hidden")
                    continue;

                if (!used.Contains(sizes[i]) && usedBytes + (pixels * 4) <= maxBytes)
                {
                    used.Add(sizes[i]);
                    usedBytes += pixels * 4;
                }

                var expected = used.Contains(sizes[i]) ? new Rgba32(0, 255, 0, 255) : new Rgba32(255, 255, 255, 255);
                FuzzAssert.Equal(expected, screenshot.Frames[0][4, (8 * i) + 4], $"the color of the image {i}");
            }

            FuzzAssert.True(context.DecodedImages.ByteCount >= usedBytes && context.DecodedImages.ByteCount <= maxBytes, "the size of the decoded images is within the limit");
        }
    }

    private static IEnumerable<byte[]> GetImageLimitsSeeds()
    {
        // 3 images of 10x10 pixels at most: all of them fit, then 1 or none, then one is too large
        yield return [255, 255, 2, 0x99, 0x98, 0x89, 1, 2, 4, 0];
        yield return [255, 24, 2, 0x99, 0x98, 0x89, 1, 2, 4, 0];
        yield return [255, 10, 2, 0x99, 0x98, 0x89, 1, 2, 4, 0];
        yield return [80, 255, 2, 0x99, 0x98, 0x78, 1, 2, 4, 0];

        // The same image several times, and images shown one after the other
        yield return [255, 24, 3, 0x99, 0x99, 0x99, 0x99, 1, 3, 7, 15, 0];
        yield return [255, 31, 7, 0x77, 0x78, 0x87, 0x67, 0x76, 0x66, 0x68, 0x86, 0xFE, 0xFD, 0xFB, 0xF7, 0xEF, 0xDF, 0xBF, 0x7F, 0];
        yield return [0, 0, 0, 0, 0];
    }
}
