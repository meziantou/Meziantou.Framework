using System.Runtime.InteropServices;
using Meziantou.Framework.Pdf.Content;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Parsing;
using Meziantou.Framework.Pdf.Rendering;
using Meziantou.Framework.Pdf.Rendering.Colors;

namespace Meziantou.Framework.Pdf;

/// <summary>
/// Lists the colorants a page paints (ISO 32000-2, 8.6.6.4): the process colorants (cyan, magenta, yellow, black) and the
/// spot colorants of its separation and DeviceN color spaces. Render the plate of a colorant with
/// <see cref="PdfRenderOptions.Plate"/>, and simulate overprinting with <see cref="PdfRenderOptions.SimulateOverprint"/>.
/// </summary>
public static class PdfSeparations
{
    private const int MaxDepth = 16;
    private const int MaxOperations = 1_000_000;

    // The components of the device color spaces: those of the other ones do not choose the colorants
    private const int MaxComponents = 4;

    private static readonly PdfName CsName = PdfName.Create("CS");
    private static readonly PdfName ImageMaskName = PdfName.Create("ImageMask");
    private static readonly PdfName IMName = PdfName.Create("IM");
    private static readonly PdfName PatternTypeName = PdfName.Create("PatternType");
    private static readonly PdfName PaintTypeName = PdfName.Create("PaintType");
    private static readonly PdfName AppearanceName = PdfName.Create("AP");

    /// <summary>Lists the colorants and the color spaces a page uses: its content, its forms, images, shadings and patterns, and the appearances of its annotations.</summary>
    /// <param name="page">The page.</param>
    /// <returns>The colorants.</returns>
    /// <remarks>
    /// Gray paints black; RGB and the other color spaces that are not separated (Lab, calibrated RGB, ICC-based RGB) paint
    /// the four process colorants, into which they are converted. A color counts when it paints something: the colors set
    /// and not used are not listed, and the initial color, black, is. The content that cannot be read is skipped, and
    /// <see cref="PdfColorantUsage.IsTruncated"/> tells when a page is too long or too deep to be read as a whole.
    /// </remarks>
    public static PdfColorantUsage GetColorants(PdfPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        var scanner = new Scanner();
        scanner.ScanPage(page);
        return scanner.ToUsage();
    }

    /// <summary>Gets the spot colorants of a page, with the color of their full tint in their alternate color space.</summary>
    internal static List<(string Name, RgbColor Color)> GetSpotColors(PdfPage page)
    {
        var scanner = new Scanner();
        scanner.ScanPage(page);
        return [.. scanner.SpotColors.Select(item => (item.Key, item.Value))];
    }

    /// <summary>A current color: its color space, its components when they are numbers, and its pattern.</summary>
    private sealed record PaintColor(PdfObject Space, double[] Components, PdfObject? Pattern)
    {
        public bool Is(PdfObject space, ReadOnlySpan<double> components, PdfObject? pattern) => ReferenceEquals(Space, space) && ReferenceEquals(Pattern, pattern) && components.SequenceEqual(Components);
    }

    /// <summary>The parameters of the graphics state that choose the colorants a painting operator paints.</summary>
    private sealed record GraphicsState(PaintColor Fill, PaintColor Stroke, int TextRenderingMode)
    {
        /// <summary>The initial graphics state: black in DeviceGray (8.4.1).</summary>
        public static GraphicsState Initial { get; } = new(new PaintColor(PdfNames.DeviceGray, [0], Pattern: null), new PaintColor(PdfNames.DeviceGray, [0], Pattern: null), TextRenderingMode: 0);
    }

    /// <summary>A form, and what it inherits from the content that paints it: the objects by their identifier, the device colors by the process colorants they paint.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct FormUse(int Form, int Resources, int FillSpace, int FillPattern, int FillMask, int StrokeSpace, int StrokePattern, int StrokeMask, int TextRenderingMode);

    private sealed class Scanner
    {
        private readonly HashSet<string> _process = new(StringComparer.Ordinal);
        private readonly SortedSet<string> _families = new(StringComparer.Ordinal);
        private readonly HashSet<FormUse> _visited = [];
        private readonly Dictionary<PdfObject, int> _ids = new(ReferenceEqualityComparer.Instance);
        private int _operations;

        public SortedDictionary<string, RgbColor> SpotColors { get; } = new(StringComparer.Ordinal);

        public bool UsesOverprint { get; private set; }

        private bool IsTruncated { get; set; }

        public PdfColorantUsage ToUsage()
        {
            var process = RenderColorSpace.ProcessColorants.Where(_process.Contains).ToArray();
            return new PdfColorantUsage(process, [.. SpotColors.Keys], [.. _families], UsesOverprint, IsTruncated);
        }

        public void ScanPage(PdfPage page)
        {
            using var cache = new RenderCache(new PdfRenderOptions { UseSystemFonts = false });
            try
            {
                ScanContent(page.GetContentData(), page.Resources, GraphicsState.Initial, cache, depth: 0);
            }
            catch (PdfException)
            {
            }

            foreach (var annotation in page.Annotations)
            {
                try
                {
                    if (annotation.Dictionary.GetResolved(AppearanceName) is PdfDictionary appearances)
                    {
                        switch (appearances.GetResolved(PdfNames.N))
                        {
                            case PdfStream stream:
                                ScanForm(stream, resources: null, GraphicsState.Initial, cache, depth: 1);
                                break;
                            case PdfDictionary states:
                                foreach (var (key, _) in states)
                                {
                                    if (states.GetResolved(key) is PdfStream state)
                                    {
                                        ScanForm(state, resources: null, GraphicsState.Initial, cache, depth: 1);
                                    }
                                }

                                break;
                        }
                    }
                }
                catch (PdfException)
                {
                }
            }
        }

        private void ScanForm(PdfStream form, PdfDictionary? resources, GraphicsState state, RenderCache cache, int depth)
        {
            if (depth > MaxDepth)
            {
                IsTruncated = true;
                return;
            }

            // A form inherits the colors of the content that paints it: it is read once for the colors that paint the same colorants
            resources = form.Dictionary.GetResolved(PdfNames.Resources) as PdfDictionary ?? resources;
            var use = new FormUse(GetId(form), GetId(resources), GetId(state.Fill.Space), GetId(state.Fill.Pattern), GetProcessMask(state.Fill), GetId(state.Stroke.Space), GetId(state.Stroke.Pattern), GetProcessMask(state.Stroke), state.TextRenderingMode);
            if (_visited.Add(use))
            {
                ScanContent(form.GetDecodedData(), resources, state, cache, depth);
            }
        }

        private int GetId(PdfObject? value)
        {
            if (value is null)
                return 0;

            if (GetDeviceFamily(value) is { } family)
                return -family.Length - (family == "DeviceGray" ? 1 : 0);

            if (!_ids.TryGetValue(value, out var id))
            {
                id = _ids.Count + 1;
                _ids[value] = id;
            }

            return id;
        }

        private void ScanContent(ReadOnlyMemory<byte> content, PdfDictionary? resources, GraphicsState state, RenderCache cache, int depth)
        {
            var reader = new ContentStreamReader(content);
            var savedStates = new Stack<GraphicsState>();
            var hasPath = false;
            while (reader.TryRead(out var name))
            {
                if (_operations >= MaxOperations)
                {
                    IsTruncated = true;
                    return;
                }

                _operations++;
                var operands = reader.Operands;
                try
                {
                    switch (name)
                    {
                        case "q":
                            savedStates.Push(state);
                            break;
                        case "Q":
                            if (savedStates.TryPop(out var savedState))
                            {
                                state = savedState;
                            }

                            break;

                        // The operators of the device colors select their color space too (8.6.8)
                        case "g":
                            SetFill(PdfNames.DeviceGray, operands, pattern: null);
                            break;
                        case "G":
                            SetStroke(PdfNames.DeviceGray, operands, pattern: null);
                            break;
                        case "rg":
                            SetFill(PdfNames.DeviceRGB, operands, pattern: null);
                            break;
                        case "RG":
                            SetStroke(PdfNames.DeviceRGB, operands, pattern: null);
                            break;
                        case "k":
                            SetFill(PdfNames.DeviceCMYK, operands, pattern: null);
                            break;
                        case "K":
                            SetStroke(PdfNames.DeviceCMYK, operands, pattern: null);
                            break;
                        case "cs" when operands.Length > 0 && reader.TryGetName(operands[0], out var fillSpace):
                            state = state with { Fill = CreateInitialColor(ResolveColorSpace(fillSpace, resources)) };
                            break;
                        case "CS" when operands.Length > 0 && reader.TryGetName(operands[0], out var strokeSpace):
                            state = state with { Stroke = CreateInitialColor(ResolveColorSpace(strokeSpace, resources)) };
                            break;
                        case "sc" or "scn":
                            SetFill(state.Fill.Space, operands, GetPattern(operands));
                            break;
                        case "SC" or "SCN":
                            SetStroke(state.Stroke.Space, operands, GetPattern(operands));
                            break;
                        case "Tr" when operands.Length > 0 && operands[0].TryGetNumber(out var mode):
                            state = state with { TextRenderingMode = mode is >= 0 and <= 7 ? (int)mode : 0 };
                            break;

                        case "l" or "c" or "v" or "y" or "h" or "re":
                            hasPath = true;
                            break;
                        case "n":
                            hasPath = false;
                            break;
                        case "f" or "F" or "f*":
                            Paint(hasPath, stroke: false);
                            hasPath = false;
                            break;
                        case "S" or "s":
                            Paint(fill: false, hasPath || name == "s");
                            hasPath = false;
                            break;
                        case "B" or "B*" or "b" or "b*":
                            Paint(hasPath, hasPath);
                            hasPath = false;
                            break;
                        case "Tj" or "TJ" or "'" or "\"" when operands.Length > 0 && HasText(reader, operands[^1]):
                            Paint(state.TextRenderingMode is 0 or 2 or 4 or 6, state.TextRenderingMode is 1 or 2 or 5 or 6);
                            break;

                        case "sh" when operands.Length > 0 && reader.TryGetName(operands[0], out var shadingName) && ResolveResource(resources, PdfNames.Shading, shadingName) is { } shading:
                            ScanShading(shading, resources, cache);
                            break;
                        case "gs" when operands.Length > 0 && reader.TryGetName(operands[0], out var stateName) && ResolveResource(resources, PdfNames.ExtGState, stateName) is PdfDictionary parameters:
                            UsesOverprint |= parameters.GetBoolean(PdfName.Create("OP")) || parameters.GetBoolean(PdfName.Create("op"));
                            break;
                        case "Do" when operands.Length > 0 && reader.TryGetName(operands[^1], out var xobjectName) && ResolveResource(resources, PdfNames.XObject, xobjectName) is PdfStream xobject:
                            ScanXObject(xobject, resources, state, cache, depth);
                            break;
                        case "BI" when operands.Length > 0 && operands[0].Object is PdfDictionary image:
                            if (image.GetBoolean(IMName) || image.GetBoolean(ImageMaskName))
                            {
                                Paint(fill: true, stroke: false);
                            }
                            else if ((image[CsName] ?? image[PdfNames.ColorSpace]) is { } inlineColorSpace)
                            {
                                AddColorSpace(inlineColorSpace, resources, cache);
                            }

                            break;
                    }
                }
                catch (PdfException)
                {
                    // A damaged object: the next operators are still read
                }
            }

            // A color set again to the current one, as many producers do for each path, makes no other state
            void SetFill(PdfObject space, ReadOnlySpan<ContentOperand> operands, PdfObject? pattern)
            {
                Span<double> components = stackalloc double[MaxComponents];
                components = ReadNumbers(operands, components);
                if (!state.Fill.Is(space, components, pattern))
                {
                    state = state with { Fill = new PaintColor(space, components.ToArray(), pattern) };
                }
            }

            void SetStroke(PdfObject space, ReadOnlySpan<ContentOperand> operands, PdfObject? pattern)
            {
                Span<double> components = stackalloc double[MaxComponents];
                components = ReadNumbers(operands, components);
                if (!state.Stroke.Is(space, components, pattern))
                {
                    state = state with { Stroke = new PaintColor(space, components.ToArray(), pattern) };
                }
            }

            PdfObject? GetPattern(ReadOnlySpan<ContentOperand> operands)
            {
                return operands.Length > 0 && reader.TryGetName(operands[^1], out var patternName) ? ResolveResource(resources, PdfNames.Pattern, patternName) : null;
            }

            void Paint(bool fill, bool stroke)
            {
                if (fill)
                {
                    AddColor(state.Fill, resources, cache, depth);
                }

                if (stroke)
                {
                    AddColor(state.Stroke, resources, cache, depth);
                }
            }
        }

        private static bool HasText(ContentStreamReader reader, in ContentOperand operand)
        {
            if (reader.TryGetString(operand, out var text))
                return text.Length > 0;

            if (reader.TryGetArray(operand, out var array))
            {
                for (var i = 0; i < array.Count; i++)
                {
                    if (reader.TryGetString(array[i], out var itemText) && itemText.Length > 0)
                        return true;
                }
            }

            return false;
        }

        /// <summary>Reads the components of a color: the operands before its pattern, 0 for those that are not finite numbers.</summary>
        private static Span<double> ReadNumbers(ReadOnlySpan<ContentOperand> operands, Span<double> values)
        {
            var count = 0;
            foreach (var operand in operands)
            {
                if (operand.Token.Kind is not PdfTokenKind.Name && operand.Object is not PdfName && count < values.Length)
                {
                    values[count++] = operand.TryGetNumber(out var number) && double.IsFinite(number) ? number : 0;
                }
            }

            return values[..count];
        }

        private static PdfObject ResolveColorSpace(PdfObject colorSpace, PdfDictionary? resources)
        {
            colorSpace = PdfReference.ResolveIfReference(colorSpace);
            return colorSpace is PdfName name && ResolveResource(resources, PdfNames.ColorSpace, name) is { } resource ? resource : colorSpace;
        }

        /// <summary>The initial color of a color space: black in the device color spaces (8.6.4).</summary>
        private static PaintColor CreateInitialColor(PdfObject space) => new(space, GetDeviceFamily(space) switch
        {
            "DeviceGray" => [0],
            "DeviceRGB" => [0, 0, 0],
            "DeviceCMYK" => [0, 0, 0, 1],
            _ => [],
        }, Pattern: null);

        /// <summary>Gets the name of a device color space, or <see langword="null"/> for another color space.</summary>
        private static string? GetDeviceFamily(PdfObject? space)
        {
            var name = space switch
            {
                PdfName value => value.Value,
                PdfArray { Count: 1 } array => (array.GetResolved(0) as PdfName)?.Value,
                _ => null,
            };
            return name switch
            {
                "DeviceGray" or "G" => "DeviceGray",
                "DeviceRGB" or "RGB" => "DeviceRGB",
                "DeviceCMYK" or "CMYK" => "DeviceCMYK",
                _ => null,
            };
        }

        /// <summary>Records a color that paints something.</summary>
        private void AddColor(PaintColor color, PdfDictionary? resources, RenderCache cache, int depth)
        {
            if (color.Pattern is { } pattern)
            {
                _families.Add("Pattern");

                // An uncolored tiling pattern is a stencil, painted with the color given with the pattern (8.7.3.3)
                if (pattern is PdfStream cell && cell.Dictionary.GetInteger(PatternTypeName) == 1 && cell.Dictionary.GetInteger(PaintTypeName) == 2)
                {
                    if (color.Space is PdfArray { Count: >= 2 } space && space.GetResolved(0) is PdfName { Value: "Pattern" })
                    {
                        AddColor(new PaintColor(ResolveColorSpace(space[1], resources), color.Components, Pattern: null), resources, cache, depth);
                    }

                    return;
                }

                ScanPattern(pattern, resources, cache, depth);
                return;
            }

            if (GetDeviceFamily(color.Space) is { } device)
            {
                AddDeviceColor(device, color.Components);
            }
            else if (color.Space is not PdfName { Value: "Pattern" } && !(color.Space is PdfArray { Count: > 0 } array && array.GetResolved(0) is PdfName { Value: "Pattern" }))
            {
                AddColorSpace(color.Space, resources, cache);
            }
        }

        /// <summary>Records a device color: the process colorants of its nonzero components (gray is black, RGB is separated into the process colorants).</summary>
        private void AddDeviceColor(string family, ReadOnlySpan<double> values)
        {
            _families.Add(family);
            AddProcessColorants(GetProcessMask(family, values));
        }

        private void AddProcessColorants(int mask)
        {
            for (var i = 0; i < RenderColorSpace.ProcessColorants.Length; i++)
            {
                if ((mask & (1 << i)) != 0)
                {
                    _process.Add(RenderColorSpace.ProcessColorants[i]);
                }
            }
        }

        /// <summary>Gets the process colorants a device color paints: a bit per colorant, in the order of <see cref="RenderColorSpace.ProcessColorants"/>.</summary>
        private static int GetProcessMask(PaintColor color)
        {
            if (GetDeviceFamily(color.Space) is { } family)
                return GetProcessMask(family, color.Components);

            // The color of an uncolored pattern
            return color.Space is PdfArray { Count: >= 2 } space && color.Pattern is not null && GetDeviceFamily(space.GetResolved(1)) is { } baseFamily ? GetProcessMask(baseFamily, color.Components) : 0;
        }

        private static int GetProcessMask(string family, ReadOnlySpan<double> values)
        {
            var mask = 0;
            switch (family)
            {
                case "DeviceGray" when values.Length >= 1 && values[0] < 1:
                    mask = 1 << Array.IndexOf(RenderColorSpace.ProcessColorants, "Black");
                    break;
                case "DeviceRGB" when values.Length >= 3:
                    for (var i = 0; i < RenderColorSpace.ProcessColorants.Length; i++)
                    {
                        if (RenderColorSpace.TryGetProcessTint(new RgbColor(values[0], values[1], values[2]), RenderColorSpace.ProcessColorants[i], out var tint) && tint > 0)
                        {
                            mask |= 1 << i;
                        }
                    }

                    break;
                case "DeviceCMYK" when values.Length >= 4:
                    for (var i = 0; i < 4; i++)
                    {
                        if (values[i] > 0)
                        {
                            mask |= 1 << i;
                        }
                    }

                    break;
            }

            return mask;
        }

        private void ScanXObject(PdfStream xobject, PdfDictionary? resources, GraphicsState state, RenderCache cache, int depth)
        {
            var dictionary = xobject.Dictionary;
            switch (dictionary.GetName(PdfNames.Subtype)?.Value)
            {
                case "Image":
                    if (dictionary.GetBoolean(ImageMaskName))
                    {
                        // A stencil, painted with the current color (8.9.6.2)
                        AddColor(state.Fill, resources, cache, depth);
                    }
                    else if (dictionary.GetResolved(PdfNames.ColorSpace) is { } colorSpace)
                    {
                        AddColorSpace(colorSpace, resources, cache);
                    }

                    break;
                case "Form":
                    ScanForm(xobject, resources, state, cache, depth + 1);
                    break;
            }
        }

        private void ScanPattern(PdfObject pattern, PdfDictionary? resources, RenderCache cache, int depth)
        {
            var dictionary = pattern is PdfStream stream ? stream.Dictionary : pattern as PdfDictionary;
            if (dictionary?.GetInteger(PatternTypeName) == 2 && dictionary.GetResolved(PdfNames.Shading) is { } shading)
            {
                ScanShading(shading, resources, cache);
            }
            else if (pattern is PdfStream cell)
            {
                ScanForm(cell, resources, GraphicsState.Initial, cache, depth + 1);
            }
        }

        private void ScanShading(PdfObject shading, PdfDictionary? resources, RenderCache cache)
        {
            var dictionary = shading is PdfStream stream ? stream.Dictionary : shading as PdfDictionary;
            if (dictionary?.GetResolved(PdfNames.ColorSpace) is { } colorSpace)
            {
                AddColorSpace(colorSpace, resources, cache);
            }
        }

        /// <summary>Records a color space and the colorants it paints.</summary>
        private void AddColorSpace(PdfObject colorSpace, PdfDictionary? resources, RenderCache cache, int depth = 0)
        {
            if (depth > MaxDepth)
            {
                IsTruncated = true;
                return;
            }

            colorSpace = ResolveColorSpace(colorSpace, resources);
            var family = colorSpace switch
            {
                PdfName name => name.Value,
                PdfArray { Count: > 0 } array => (array.GetResolved(0) as PdfName)?.Value,
                _ => null,
            };
            if (family is null)
                return;

            family = family switch { "G" => "DeviceGray", "RGB" => "DeviceRGB", "CMYK" => "DeviceCMYK", "I" => "Indexed", _ => family };
            _families.Add(family);
            var array2 = colorSpace as PdfArray;
            switch (family)
            {
                case "DeviceGray" or "CalGray":
                    _process.Add("Black");
                    break;
                case "DeviceCMYK" or "DeviceRGB" or "CalRGB" or "Lab":
                    _process.UnionWith(RenderColorSpace.ProcessColorants);
                    break;
                case "ICCBased" when array2 is { Count: >= 2 } && array2.GetResolved(1) is PdfStream profile:
                    if (profile.Dictionary.GetInteger(PdfNames.N) == 1)
                    {
                        _process.Add("Black");
                    }
                    else
                    {
                        _process.UnionWith(RenderColorSpace.ProcessColorants);
                    }

                    break;
                case "Indexed" or "Pattern" when array2 is { Count: >= 2 }:
                    AddColorSpace(array2.GetResolved(1) ?? PdfNull.Instance, resources, cache, depth + 1);
                    break;
                case "Separation" when array2 is { Count: >= 4 } && array2.GetResolved(1) is PdfName colorant:
                    AddColorants(array2, [colorant.Value], resources, cache);
                    break;
                case "DeviceN" when array2 is { Count: >= 4 } && array2.GetResolved(1) is PdfArray names:
                    AddColorants(array2, [.. names.Select(item => PdfReference.ResolveIfReference(item) is PdfName n ? n.Value : "")], resources, cache);
                    break;
            }
        }

        private void AddColorants(PdfArray colorSpace, string[] colorants, PdfDictionary? resources, RenderCache cache)
        {
            RenderColorSpace? space = null;
            for (var i = 0; i < colorants.Length; i++)
            {
                var colorant = colorants[i];
                if (colorant is "None" or "")
                    continue;

                if (colorant == "All")
                {
                    _process.UnionWith(RenderColorSpace.ProcessColorants);
                    continue;
                }

                if (Array.IndexOf(RenderColorSpace.ProcessColorants, colorant) >= 0)
                {
                    _process.Add(colorant);
                    continue;
                }

                if (SpotColors.ContainsKey(colorant))
                    continue;

                // The color of the full tint of the colorant alone, in the alternate color space
                RgbColor color;
                try
                {
                    space ??= RenderColorSpace.Read(colorSpace, resources, cache);
                    var components = new double[colorants.Length];
                    components[i] = 1;
                    color = space.ToRgb(components);
                }
                catch (PdfException)
                {
                    color = new RgbColor(0, 0, 0);
                }

                SpotColors[colorant] = color;
            }
        }

        private static PdfObject? ResolveResource(PdfDictionary? resources, PdfName category, PdfName name)
        {
            return resources?.GetResolved(category) is PdfDictionary dictionary ? dictionary.GetResolved(name) : null;
        }
    }
}
