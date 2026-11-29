---
title: Blur, sharpen and convolution
description: Blur, remove specks, smooth noise and keep edges with bilateral, guided and adaptive Wiener filters, sharpen with an unsharp mask, add or undo a motion blur, add a zoom or spin blur, apply your own convolution matrix and detect edges.
---

These operations compute each pixel from its neighbors. They keep the size, the pixel format, the frames and the
metadata of the image, apply to every frame and to the poster frame, and also exist for one frame.

## Blur and sharpen

| Method | What it does |
| --- | --- |
| `GaussianBlur(sigma)` | A blur with a bell curve of standard deviation `sigma` (the radius CSS gives to a blur is twice the deviation) |
| `BoxBlur(radius)` | Every sample becomes the mean of the square of `2 radius + 1` pixels around it; the cost per pixel does not depend on the radius while the square fits in the image |
| `MedianBlur(radius)` | Every sample becomes the median of the square of `2 radius + 1` pixels around it: isolated specks disappear and edges stay sharp |
| `PercentileFilter(radius, percentile)` | Every sample becomes a percentile of the same square: 50 is the median, 0 the darkest sample (an erosion) and 100 the brightest (a dilation); 10 or 90 darken or brighten while ignoring a few outliers |
| `Sharpen(sigma, amount, threshold)` | An unsharp mask: adds `amount` times the difference from a Gaussian blur of deviation `sigma`, except where the difference is less than `threshold` times the range of a sample |

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_BlurAndSharpen;format=md-fenced-code-block;dedent=true -->
```csharp
public static void CleanUpScan(string inputPath, string cleanedPath, string backgroundPath)
{
    using var image = Image.Load(inputPath);

    // The median of every 3x3 square removes isolated specks and keeps edges. The unsharp mask then adds half the
    // difference from a Gaussian blur of deviation 1.5, except where it is under 2% of the range: flat paper stays flat
    image.MedianBlur(1);
    image.Sharpen(1.5, amount: 0.5, threshold: 0.02);
    image.Save(cleanedPath);

    // A box blur costs the same whatever its radius; a separable matrix is applied to the rows, then to the columns
    image.BoxBlur(25, ConvolutionEdgeMode.Mirror);
    image.Convolve(new ConvolutionOptions(ConvolutionKernel.CreateSeparable([0.25, 0.5, 0.25], [0.25, 0.5, 0.25])));
    image.Save(backgroundPath);
}
```
<!-- endref -->

- The threshold of [Sharpen](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.Sharpen) keeps flat areas and their noise as they are, while the details get more contrast. Its
  result is clamped to the range of the samples: the ringing beyond black and white is clipped, except for the colors
  of floating-point samples.
- [GaussianBlur](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.GaussianBlur), [BoxBlur](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.BoxBlur) and [Sharpen](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.Sharpen) take an edge mode and a working space, as a convolution does (see below).
  [MedianBlur](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.MedianBlur) takes an edge mode and filters every sample, alpha included, as stored: it computes nothing, it only
  picks one of the samples. So does [PercentileFilter](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.PercentileFilter), with the same cost. Frames of 8-bit samples are
  fastest up to a radius of 10 (15 on x64 processors with AVX2), where the samples are selected in vectors rather than counted. So are 16-bit and half-precision frames up to a radius of 4 to 10, depending on the processor. Single-precision frames
  ([RgbaFloat](cref:Meziantou.Framework.Imaging.RgbaFloat)) with at most 65,536 distinct samples, such as frames converted from 8-bit, 16-bit or half-precision ones, are filtered
  as fast as 16-bit frames; frames with more distinct samples are slower, by up to several times for large radii.

## Add a motion blur

[ConvolutionKernel.CreateMotionBlur](cref:Meziantou.Framework.Imaging.ConvolutionKernel.CreateMotionBlur) gives the matrix of a straight trail of `length` pixels at an angle (clockwise from the
horizontal, as [Rotate](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.Rotate) turns), for [Convolve](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.Convolve): the blur of a camera or a subject that moved while the shutter was
open. Every pixel weighs the length of the trail inside it, so the brightness is kept, and the trail is centered on
each pixel, so the image does not move. The cost grows with the number of pixels the trail crosses.

## Undo a known blur

[WienerDeconvolve](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.WienerDeconvolve) makes a blurred photo sharp again when you know the blur: the trail of a camera that moved
([ConvolutionKernel.CreateMotionBlur](cref:Meziantou.Framework.Imaging.ConvolutionKernel.CreateMotionBlur)), a soft focus ([ConvolutionKernel.CreateGaussianBlur](cref:Meziantou.Framework.Imaging.ConvolutionKernel.CreateGaussianBlur), the matrix of
[GaussianBlur](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.GaussianBlur)), or any matrix you measured. It undoes what [Convolve](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.Convolve) does with that matrix:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_Deblur;format=md-fenced-code-block;dedent=true -->
```csharp
public static void Deblur(string shakenPath, string softPath, string outputDirectory)
{
    // The camera moved 12 pixels at 20 degrees while the shutter was open. A noise-to-signal ratio of 0.005 restores
    // what the blur weakened, and leaves what it erased instead of amplifying the noise there
    using (var shaken = Image.Load(shakenPath))
    {
        var trail = ConvolutionKernel.CreateMotionBlur(length: 12, degrees: 20);
        shaken.WienerDeconvolve(new WienerDeconvolutionOptions(trail, noiseToSignalRatio: 0.005));
        shaken.Save(Path.Combine(outputDirectory, "steady.png"));
    }

    // A soft focus is close to a Gaussian blur. The lens blurred light, so the deconvolution works in linear light
    using var soft = Image.Load(softPath);
    var focus = ConvolutionKernel.CreateGaussianBlur(sigma: 1.5);
    soft.WienerDeconvolve(new WienerDeconvolutionOptions(focus, noiseToSignalRatio: 0.002) { WorkingSpace = ConvolutionWorkingSpace.LinearSrgb });
    soft.Save(Path.Combine(outputDirectory, "focused.png"));
}
```
<!-- endref -->

The [NoiseToSignalRatio](cref:Meziantou.Framework.Imaging.WienerDeconvolutionOptions.NoiseToSignalRatio) sets how far the details are brought back. A blur weakens the fine details and
erases some of them; amplifying them back amplifies the noise too. The Wiener filter restores the details the blur kept
much more than this ratio, and leaves those it weakened below it:

| Ratio | Result |
| --- | --- |
| 0.0001 or less | The sharpest result, for a clean image whose blur is known exactly (a blur you applied yourself) |
| 0.001 to 0.01 | A photograph with a little noise or compression |
| 0.05 or more | A noisy image: a softer result, with less ringing around the edges |

- The matrix must match the blur: a trail of the wrong length or angle leaves copies of the edges instead of sharp ones.
  Try a few lengths and angles, and keep the one whose edges look single.
- The [EdgeMode](cref:Meziantou.Framework.Imaging.WienerDeconvolutionOptions.EdgeMode) says what the blur read beyond the edges, as for a convolution. [Wrap](cref:Meziantou.Framework.Imaging.ConvolutionEdgeMode.Wrap) undoes the blur of a
  tiling image exactly. [Clamp](cref:Meziantou.Framework.Imaging.ConvolutionEdgeMode.Clamp) (the default) and [Mirror](cref:Meziantou.Framework.Imaging.ConvolutionEdgeMode.Mirror) suit photographs: the pixels near the edges are
  less accurate than inside, as what the blur read beyond them is guessed. [Zero](cref:Meziantou.Framework.Imaging.ConvolutionEdgeMode.Zero) suits content whose blur lies inside
  the image, such as a sprite on a transparent canvas.
- A Wiener filter darkens the whole image slightly: its mean is multiplied by `1 / (1 + ratio)`, so 0.01 loses 1%.
- [WorkingSpace](cref:Meziantou.Framework.Imaging.WienerDeconvolutionOptions.WorkingSpace) set to [LinearSrgb](cref:Meziantou.Framework.Imaging.ConvolutionWorkingSpace.LinearSrgb) undoes a blur of light, as a lens or a moving
  camera makes it.
- The time does not depend on the size of the matrix: it grows a little faster than the number of pixels. The memory is
  about 30 bytes per pixel of the image (a copy of 4 bytes per sample, and 16 bytes per pixel of the transformed plane),
  a little more for the margins, and 8 more per pixel for a matrix that is not separable (a motion blur at an angle). The
  result is the same on every platform.

## Smooth noise and keep the edges

A blur softens the edges as much as the noise. [BilateralFilter](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.BilateralFilter) and [GuidedFilter](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.GuidedFilter) smooth what
varies a little (sensor noise, compression artifacts, skin texture) and keep what varies a lot (the edges):

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_EdgePreservingSmoothing;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DenoisePhoto(string inputPath, string outputPath)
{
    using var photo = Image.Load(inputPath);

    // The bilateral filter averages the pixels of a disk of radius 4 whose colors differ by less than about 8% of the
    // range (20 levels of 255): noise is smoothed, edges are not
    photo.BilateralFilter(radius: 4, spatialSigma: 2, rangeSigma: 0.08);

    // The guided filter flattens what varies less than √epsilon (here 5%) in windows of 17x17 pixels, in a constant
    // time per pixel whatever the radius
    photo.GuidedFilter(radius: 8, epsilon: 0.0025);
    photo.Save(outputPath);
}
```
<!-- endref -->

| Method | How it decides what to keep |
| --- | --- |
| [BilateralFilter](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.BilateralFilter)`(radius, spatialSigma, rangeSigma)` | Every pixel becomes a mean of the disk of `radius` around it, where each neighbor weighs less the farther it is (`spatialSigma`, in pixels) and the more its color differs (`rangeSigma`, a fraction of the range: 0.1 is about 25 levels of 255). The cost grows with the area of the disk |
| [GuidedFilter](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.GuidedFilter)`(radius, epsilon)` | In every window of `2 radius + 1` pixels, the colors that vary less than `√epsilon` (0.01 for about 25 levels of 255) are flattened to their mean, the others are kept. The cost does not depend on the radius |
| [WienerFilter](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.WienerFilter)`(radius, noiseVariance)` | In every window of `2 radius + 1` pixels, each sample moves toward the mean of the window: all the way where the window varies no more than the noise, and less the more it varies. `noiseVariance` is a squared fraction of the range (`(4 / 255)²` for 4 levels of 255); without it, the noise is estimated from the image. The cost does not depend on the radius |

On gray images, the bilateral filter gives the result of OpenCV's `cv2.bilateralFilter`, the guided filter the
result of `cv2.ximgproc.guidedFilter` with the edge mode [Mirror](cref:Meziantou.Framework.Imaging.ConvolutionEdgeMode.Mirror), and the adaptive Wiener filter
the result of MATLAB's `wiener2` and SciPy's `scipy.signal.wiener` with the edge mode [Zero](cref:Meziantou.Framework.Imaging.ConvolutionEdgeMode.Zero). Colors are
filtered premultiplied by alpha, so the hidden color of a transparent pixel does not spread.

The adaptive Wiener filter needs no tuning: it estimates the noise as the mean variance of the windows of the image,
for each color of each frame. That estimate assumes the noise is the same everywhere; on an image with large flat areas
and a few strong edges, it is close to the noise, while an image full of texture gives a larger estimate and a smoother
result. Pass the variance when you know the noise of the camera or the scanner:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_WienerFilter;format=md-fenced-code-block;dedent=true -->
```csharp
public static void RemoveSensorNoise(string inputPath, string outputPath, string scanPath, string cleanScanPath)
{
    // Without a noise variance, the filter estimates it as the mean variance of the 5x5 windows, then smooths the
    // windows that vary no more than the noise and keeps those that vary more: edges and texture
    using (var photo = Image.Load(inputPath))
    {
        photo.WienerFilter(radius: 2);
        photo.Save(outputPath);
    }

    // A known noise: a standard deviation of 4 levels of 255 is a variance of (4 / 255)², as a squared fraction of the range
    using var scan = Image.Load(scanPath);
    scan.WienerFilter(radius: 3, noiseVariance: (4 / 255.0) * (4 / 255.0));
    scan.Save(cleanScanPath);
}
```
<!-- endref -->

A [WienerFilter](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.WienerFilter) removes noise; to undo a blur, use
[WienerDeconvolve](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.WienerDeconvolve) (see [Undo a known blur](#undo-a-known-blur)).

## Add a zoom or a spin blur

[RadialBlur](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.RadialBlur) blurs along lines through a center ([RadialBlurKind.Zoom](cref:Meziantou.Framework.Imaging.RadialBlurKind.Zoom), the streaks of a zoom during
the exposure) or along circles around it ([RadialBlurKind.Spin](cref:Meziantou.Framework.Imaging.RadialBlurKind.Spin), a rotation). The center stays sharp, and
the streaks grow with the distance to it:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_RadialBlur;format=md-fenced-code-block;dedent=true -->
```csharp
public static void ZoomBurst(string inputPath, string outputPath)
{
    using var photo = Image.Load(inputPath);

    // Every pixel is blurred toward the center over 20% of its distance to the center; a spin blur
    // (RadialBlurKind.Spin) turns around the center by an angle instead
    var center = new PointD(photo.Width / 2.0, photo.Height / 2.0);
    photo.RadialBlur(new RadialBlurOptions(RadialBlurKind.Zoom, center, amount: 0.2));
    photo.Save(outputPath);
}
```
<!-- endref -->

The [Amount](cref:Meziantou.Framework.Imaging.RadialBlurOptions.Amount) is a fraction of the distance to the center for a zoom, and an angle in
degrees for a spin. The center is in pixel coordinates, where the center of a 100x80 image is `(50, 40)`, and can be
outside the image. Long streaks are sampled at most one pixel apart, up to [MaxSampleCount](cref:Meziantou.Framework.Imaging.RadialBlurOptions.MaxSampleCount) samples
per pixel (64 by default): raise it for very long streaks, at the cost of time.

## Apply a convolution matrix

[Convolve](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.Convolve) replaces every sample by the weighted sum of the same sample of the neighboring pixels: sharpening,
blurring, embossing and edge detection are all matrices. A [ConvolutionKernel](cref:Meziantou.Framework.Imaging.ConvolutionKernel) has its weights given row by row, and
its middle weight is the one of the pixel itself:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_Convolve;format=md-fenced-code-block;dedent=true -->
```csharp
public static void SharpenAndDetectEdges(string inputPath, string sharpenedPath, string edgesPath)
{
    using var image = Image.Load(inputPath);

    // The matrix is applied as written, row by row; weights that add up to 1 keep the overall brightness
    var sharpen = new ConvolutionKernel(3, 3, [0, -1, 0, -1, 5, -1, 0, -1, 0]);
    using (var sharpened = image.Clone())
    {
        sharpened.Convolve(new ConvolutionOptions(sharpen));
        sharpened.Save(sharpenedPath);
    }

    // Weights that add up to 0 would also filter alpha down to 0 (transparent black): keep the alpha instead, and
    // add half of the range so that negative sums show as darker than mid-gray instead of black
    var options = new ConvolutionOptions(ConvolutionKernel.Laplacian3x3) { PreserveAlpha = true, EdgeMode = ConvolutionEdgeMode.Mirror, Bias = 0.5 };
    image.Convolve(options);
    image.Save(edgesPath);
}
```
<!-- endref -->

The matrix is applied as written: the top-left weight multiplies the top-left neighbor (it is not flipped), and the
weights are used as given. Divide them by their sum, or set [Divisor](cref:Meziantou.Framework.Imaging.ConvolutionOptions.Divisor) to it, to keep the overall brightness. [ConvolutionKernel](cref:Meziantou.Framework.Imaging.ConvolutionKernel) has the
published matrices [SobelX](cref:Meziantou.Framework.Imaging.ConvolutionKernel.SobelX), [SobelY](cref:Meziantou.Framework.Imaging.ConvolutionKernel.SobelY), [ScharrX](cref:Meziantou.Framework.Imaging.ConvolutionKernel.ScharrX), [ScharrY](cref:Meziantou.Framework.Imaging.ConvolutionKernel.ScharrY), [PrewittX](cref:Meziantou.Framework.Imaging.ConvolutionKernel.PrewittX), [PrewittY](cref:Meziantou.Framework.Imaging.ConvolutionKernel.PrewittY) (horizontal and vertical
gradients), [Laplacian3x3](cref:Meziantou.Framework.Imaging.ConvolutionKernel.Laplacian3x3), [Laplacian5x5](cref:Meziantou.Framework.Imaging.ConvolutionKernel.Laplacian5x5), [LaplacianOfGaussian](cref:Meziantou.Framework.Imaging.ConvolutionKernel.LaplacianOfGaussian), [Emboss](cref:Meziantou.Framework.Imaging.ConvolutionKernel.Emboss) and [Sharpen3x3](cref:Meziantou.Framework.Imaging.ConvolutionKernel.Sharpen3x3).

[ConvolutionOptions](cref:Meziantou.Framework.Imaging.ConvolutionOptions) chooses:

| Option | Default | Meaning |
| --- | --- | --- |
| [EdgeMode](cref:Meziantou.Framework.Imaging.ConvolutionOptions.EdgeMode) | [Clamp](cref:Meziantou.Framework.Imaging.ConvolutionEdgeMode.Clamp) | The pixels read outside the image: [Clamp](cref:Meziantou.Framework.Imaging.ConvolutionEdgeMode.Clamp) (the nearest edge pixel), [Mirror](cref:Meziantou.Framework.Imaging.ConvolutionEdgeMode.Mirror) (the image reflected about its border), [Wrap](cref:Meziantou.Framework.Imaging.ConvolutionEdgeMode.Wrap) (the image tiled) or [Zero](cref:Meziantou.Framework.Imaging.ConvolutionEdgeMode.Zero) (transparent black) |
| [PreserveAlpha](cref:Meziantou.Framework.Imaging.ConvolutionOptions.PreserveAlpha) | `false` | By default, colors are filtered premultiplied by alpha and alpha is filtered too, so that hidden colors never bleed. A matrix whose weights add up to zero then turns every pixel transparent: set `true` to filter the colors as stored and keep alpha |
| [WorkingSpace](cref:Meziantou.Framework.Imaging.ConvolutionOptions.WorkingSpace) | [Encoded](cref:Meziantou.Framework.Imaging.ConvolutionWorkingSpace.Encoded) | [Encoded](cref:Meziantou.Framework.Imaging.ConvolutionWorkingSpace.Encoded) filters the stored values; [LinearSrgb](cref:Meziantou.Framework.Imaging.ConvolutionWorkingSpace.LinearSrgb) filters linear light, as for [resizing](03-Resizing.md) |
| [Bias](cref:Meziantou.Framework.Imaging.ConvolutionOptions.Bias) | 0 | Added to every color sum, as a fraction of the range: 0.5 shows the negative sums of a gradient or an emboss as darker than mid-gray instead of black |
| [Divisor](cref:Meziantou.Framework.Imaging.ConvolutionOptions.Divisor) | 1 | Divides every sum before [Bias](cref:Meziantou.Framework.Imaging.ConvolutionOptions.Bias) is added: the sum of the weights keeps the brightness of a matrix of integer weights |
| [Anchor](cref:Meziantou.Framework.Imaging.ConvolutionOptions.Anchor) | `null` | The column and the row of the weight of the pixel itself. By default, `(Width / 2, Height / 2)` rounded down: the middle of odd dimensions |

The sums are computed in double precision at the storage precision, then rounded and clamped to the range of the
samples: negative sums become 0. A separable matrix, whose weights are the products of a row and a column of weights
(a box, a binomial, Sobel), is applied as two passes, rows then columns: its cost grows with the sum of its
dimensions instead of their product.
`ConvolutionKernel.CreateSeparable(rowWeights, columnWeights)` makes one, and [IsSeparable](cref:Meziantou.Framework.Imaging.ConvolutionKernel.IsSeparable) tells whether a matrix is
one.

A matrix can have even dimensions. It then has no middle weight: by default, the pixel itself takes the weight right
of and below the middle, and [Anchor](cref:Meziantou.Framework.Imaging.ConvolutionOptions.Anchor) chooses another one. The result is the one of SVG's `feConvolveMatrix`
(`targetX`, `targetY`, `divisor`, `bias`) and of OpenCV's `cv2.filter2D` (`anchor`, `delta`):

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_ConvolveEvenKernel;format=md-fenced-code-block;dedent=true -->
```csharp
public static void AverageWithRightAndBottomNeighbors(string inputPath, string outputPath)
{
    using var image = Image.Load(inputPath);

    // A 2x2 box: every pixel becomes the mean of itself (the anchor, the top-left weight) and of its right, bottom and
    // bottom-right neighbors. The divisor divides the sums: the weights stay integers.
    var box = new ConvolutionKernel(2, 2, [1, 1, 1, 1]);
    image.Convolve(new ConvolutionOptions(box) { Anchor = new Point(0, 0), Divisor = 4 });
    image.Save(outputPath);
}
```
<!-- endref -->

## Detect edges

`DetectEdges(detector)` replaces every frame by its edges: bright where the colors change, black where they are flat:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_DetectEdges;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DetectEdges(string inputPath, string edgesPath)
{
    using var image = Image.Load(inputPath);

    // White edges on black, computed on the brightness (grayscale: false keeps the edges of every color); alpha is kept
    image.DetectEdges(EdgeDetector.Sobel);
    image.Save(edgesPath);
}
```
<!-- endref -->

| [EdgeDetector](cref:Meziantou.Framework.Imaging.EdgeDetector) | Strength of an edge |
| --- | --- |
| [Sobel](cref:Meziantou.Framework.Imaging.EdgeDetector.Sobel), [Scharr](cref:Meziantou.Framework.Imaging.EdgeDetector.Scharr), [Prewitt](cref:Meziantou.Framework.Imaging.EdgeDetector.Prewitt) | The magnitude of the horizontal and vertical gradients |
| [Kirsch](cref:Meziantou.Framework.Imaging.EdgeDetector.Kirsch), [Robinson](cref:Meziantou.Framework.Imaging.EdgeDetector.Robinson) | The largest response of the eight directions of a compass |
| [Laplacian3x3](cref:Meziantou.Framework.Imaging.EdgeDetector.Laplacian3x3), [Laplacian5x5](cref:Meziantou.Framework.Imaging.EdgeDetector.Laplacian5x5), [LaplacianOfGaussian](cref:Meziantou.Framework.Imaging.EdgeDetector.LaplacianOfGaussian) | The absolute value of a Laplacian |

By default, [DetectEdges](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.DetectEdges) converts every frame to grayscale first, which gives white edges on black; with
`grayscale: false`, every color has its own edges. Alpha is kept. The edge mode [Clamp](cref:Meziantou.Framework.Imaging.ConvolutionEdgeMode.Clamp) (default) finds no edge along
the border of the image, and [Zero](cref:Meziantou.Framework.Imaging.ConvolutionEdgeMode.Zero) reads black beyond it.

### Find thin edges with the Canny detector

The operators above give the strength of the edges, thick and with the noise. [DetectCannyEdges](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.DetectCannyEdges) gives the edges
themselves, as lines one pixel wide, white on black:

<!-- ref:../../../samples/Meziantou.Framework.Imaging.Samples/Examples.cs;region=Imaging_CannyEdges;format=md-fenced-code-block;dedent=true -->
```csharp
public static void DetectCannyEdges(string inputPath, string edgesPath)
{
    using var image = Image.Load(inputPath);

    // Lines one pixel wide, white on black. A larger Sigma blurs more before the gradient is computed, and ignores more
    // noise; the thresholds are fractions of the range: a gradient above 0.3 is an edge, and one above 0.1 continues it
    image.DetectCannyEdges(new CannyEdgeOptions { Sigma = 1.5, LowThreshold = 0.1, HighThreshold = 0.3 });
    image.Save(edgesPath);
}
```
<!-- endref -->

The detector blurs the luminance to remove the noise, computes the Sobel gradient of every pixel, keeps the gradients
that are a maximum across their edge (non-maximum suppression), then keeps those above the high threshold and those
above the low threshold that are connected to them (hysteresis): a weak edge is kept where it continues a strong one.

| [CannyEdgeOptions](cref:Meziantou.Framework.Imaging.CannyEdgeOptions) | Default | Meaning |
| --- | --- | --- |
| [Sigma](cref:Meziantou.Framework.Imaging.CannyEdgeOptions.Sigma) | 1 | The standard deviation of the Gaussian blur, in pixels: raise it to ignore more noise and finer details, 0 does not blur |
| [LowThreshold](cref:Meziantou.Framework.Imaging.CannyEdgeOptions.LowThreshold), [HighThreshold](cref:Meziantou.Framework.Imaging.CannyEdgeOptions.HighThreshold) | 0.1 and 0.2 | The magnitudes of the gradient, as fractions of the range, of the weak and the strong edges. A step from black to white has a magnitude of 4 |

The thresholds are those of scikit-image's `canny` on floating-point images; OpenCV's `cv2.Canny` takes them multiplied
by 255. With [Sigma](cref:Meziantou.Framework.Imaging.CannyEdgeOptions.Sigma) set to 0, the edges of an 8-bit grayscale image are exactly the ones `cv2.Canny` finds
with `L2gradient=True`. Alpha is kept, and the working memory (18 bytes per pixel) is charged to the allocation limit
of the image before any pixel changes.

## Precision and cost

16-bit images are filtered with 16-bit precision, and the colors of floating-point images are not clamped. The working
memory is charged to the allocation limit of the image. [Convolve](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.Convolve), the blurs and [Sharpen](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.Sharpen) rent it before any pixel
changes, so an exceeded [limit](../05-LoadingAndSaving/07-ResourceLimits.md) leaves the image unchanged. So do the
edge-preserving filters and [RadialBlur](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.RadialBlur), which also copy each frame as
single-precision samples. The EXIF
thumbnail, now stale, is removed.

The cost of [GaussianBlur](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.GaussianBlur) grows with its deviation, the cost of [BoxBlur](cref:Meziantou.Framework.Imaging.ImageProcessingExtensions.BoxBlur) does not depend on its radius while its square fits in the image (beyond, each row and column costs a time proportional to the radius), and the cost
of a matrix grows with its number of non-zero weights, unless it is separable. Large frames can be split between
several threads: see [Performance](../11-Performance.md).
