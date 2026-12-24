using SqueezeStep = Meziantou.Framework.Imaging.Internals.JpegXlModularTransform.SqueezeStep;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The default squeezes of a large image (<see cref="JpegXlModularTransform.ApplyDefaultSqueeze"/>), computed from the
/// samples of one group at a time: the residuals of the first steps, which are as large as the image, only exist for the
/// group that is coded, and the channels reduced by 8 or more, which the groups before it in the file code, are kept.
/// </summary>
/// <remarks>
/// An average only depends on the samples it replaces, and a residual on the averages next to it: the samples of a group
/// and of a margin of <see cref="Margin"/> samples give the residuals of the group that the squeezes of the whole image
/// give, as long as the window starts at a multiple of the largest reduction.
/// </remarks>
internal sealed class JpegXlWindowedSqueeze : IDisposable
{
    // The luma is reduced by 8 in one direction and 4 in the other when the last residuals of the groups are computed, and
    // the chroma, which is squeezed once more, by 16 at most: the margin is one sample of the most reduced channel
    private const int MaxShift = 4;
    private const int Margin = 1 << MaxShift;

    // The channels whose smaller shift is below this one are coded in the groups, the others in the LF groups
    private const int CoarseShift = 3;

    private readonly int _width;
    private readonly int _height;
    private readonly int _groupDimension;
    private readonly int _channelCount;
    private readonly List<SqueezeStep> _fineSteps;
    private readonly List<SqueezeStep> _coarseSteps;

    private JpegXlWindowedSqueeze(int width, int height, int groupDimension, JpegXlModularImage image, int channelCount, List<SqueezeStep> fineSteps, List<SqueezeStep> coarseSteps)
    {
        _width = width;
        _height = height;
        _groupDimension = groupDimension;
        Image = image;
        _channelCount = channelCount;
        _fineSteps = fineSteps;
        _coarseSteps = coarseSteps;
    }

    /// <summary>
    /// Gets the channels after the steps that the groups code: only the channels that the groups do not code have samples.
    /// After <see cref="Complete"/>, the channels after every step.
    /// </summary>
    public JpegXlModularImage Image { get; }

    /// <summary>Gets the index of the first residual in <see cref="Image"/>, before <see cref="Complete"/>.</summary>
    public int FirstResidual => _channelCount;

    /// <summary>
    /// Prepares the squeezes of an image, or returns <see langword="null"/> when they cannot be computed group by group: an
    /// image so small that the global section codes channels that the groups would compute, or one so narrow that a
    /// direction is no longer squeezed while the other one is.
    /// </summary>
    public static JpegXlWindowedSqueeze? TryCreate(int width, int height, int channelCount, int bitDepth, int groupDimension, AllocationScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        using var last = CreateChannels(width, height, channelCount, bitDepth);
        var steps = JpegXlModularTransform.GetDefaultSqueezes(last);
        var fineStepCount = 0;
        for (var i = 0; i < steps.Count; i++)
        {
            JpegXlModularTransform.ApplySqueezeToChannelList(last, steps[i]);

            // The channels of a step have the shifts of their residuals
            for (var c = steps[i].BeginChannel; c < steps[i].BeginChannel + steps[i].ChannelCount; c++)
            {
                if (!IsCoarse(last.Channels[c]))
                {
                    fineStepCount = i + 1;
                }
            }
        }

#pragma warning disable CA2000 // The result owns the image, which is disposed when there is no result
        var image = CreateChannels(width, height, channelCount, bitDepth);
#pragma warning restore CA2000
        try
        {
            var fineSteps = steps.GetRange(0, fineStepCount);
            foreach (var step in fineSteps)
            {
                JpegXlModularTransform.ApplySqueezeToChannelList(image, step);
            }

            // The steps that follow insert their residuals before those that exist
            var added = last.Channels.Count - image.Channels.Count;
            var globalCount = 0;
            while (globalCount < last.Channels.Count && last.Channels[globalCount].Width <= groupDimension && last.Channels[globalCount].Height <= groupDimension)
            {
                globalCount++;
            }

            for (var i = 0; i < image.Channels.Count; i++)
            {
                var channel = image.Channels[i];
                if (channel.HorizontalShift > MaxShift || channel.VerticalShift > MaxShift || (i >= channelCount && i + added < globalCount && !IsCoarse(channel)))
                {
                    image.Dispose();
                    return null;
                }
            }

            for (var i = 0; i < image.Channels.Count; i++)
            {
                if (!image.Channels[i].IsEmpty && (i < channelCount || IsCoarse(image.Channels[i])))
                {
                    image.Channels[i].Allocate(scope);
                }
            }

            return new JpegXlWindowedSqueeze(width, height, groupDimension, image, channelCount, fineSteps, steps.GetRange(fineStepCount, steps.Count - fineStepCount));
        }
        catch
        {
            image.Dispose();
            throw;
        }
    }

    /// <summary>Gets the rectangle of the image whose samples give the channels of a group: the group and its margin.</summary>
    public Rectangle GetWindow(int groupX, int groupY)
    {
        var x = Math.Max(0, groupX - Margin);
        var y = Math.Max(0, groupY - Margin);
        return new Rectangle(x, y, Math.Min(_width, groupX + _groupDimension + Margin) - x, Math.Min(_height, groupY + _groupDimension + Margin) - y);
    }

    /// <summary>Squeezes the samples of the window of a group (<see cref="GetWindow"/>), and keeps the channels that the group does not code.</summary>
    /// <param name="window">The samples of the window, replaced with its channels, in the order of <see cref="Image"/>.</param>
    /// <param name="groupX">The first column of the group.</param>
    /// <param name="groupY">The first row of the group.</param>
    /// <param name="scope">The scope of the channels of the window.</param>
    public void SqueezeGroup(JpegXlModularImage window, int groupX, int groupY, AllocationScope scope)
    {
        ArgumentNullException.ThrowIfNull(window);
        foreach (var step in _fineSteps)
        {
            JpegXlModularTransform.ApplySqueeze(window, step, scope);
        }

        var origin = GetWindow(groupX, groupY);
        for (var i = 0; i < Image.Channels.Count; i++)
        {
            var target = Image.Channels[i];
            if (target.IsEmpty || (i >= _channelCount && !IsCoarse(target)))
                continue;

            var x = groupX >> target.HorizontalShift;
            var y = groupY >> target.VerticalShift;
            var width = Math.Min(_groupDimension >> target.HorizontalShift, target.Width - x);
            var height = Math.Min(_groupDimension >> target.VerticalShift, target.Height - y);
            if (width <= 0)
                continue;

            for (var row = 0; row < height; row++)
            {
                var source = window.Channels[i].GetRow(y + row - (origin.Y >> target.VerticalShift));
                source.Slice(x - (origin.X >> target.HorizontalShift), width).CopyTo(target.GetRow(y + row).Slice(x, width));
            }
        }
    }

    /// <summary>Applies the last steps, once every group is squeezed.</summary>
    public void Complete(AllocationScope scope)
    {
        foreach (var step in _coarseSteps)
        {
            JpegXlModularTransform.ApplySqueeze(Image, step, scope);
        }
    }

    public void Dispose() => Image.Dispose();

    private static bool IsCoarse(JpegXlModularChannel channel) => Math.Min(channel.HorizontalShift, channel.VerticalShift) >= CoarseShift;

    private static JpegXlModularImage CreateChannels(int width, int height, int channelCount, int bitDepth)
    {
        var image = new JpegXlModularImage(bitDepth);
        for (var i = 0; i < channelCount; i++)
        {
            image.AddChannel(width, height, 0, 0);
        }

        return image;
    }
}
