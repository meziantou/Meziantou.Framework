using System.Globalization;
using System.Text;
using System.Xml;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Geo;

namespace Meziantou.Framework.Charts.Fuzz;

/// <summary>
/// Drawing a chart never throws for the content of its data, apart from the documented cases (a cycle in the links of a
/// Sankey diagram), and gives a well-formed SVG document whose root is <c>svg</c>. The output is deterministic, and the
/// scene it comes from only holds finite coordinates: the SVG writer replaces a non-finite number with 0, which would
/// hide a shape drawn at the wrong place. The GeoJSON reader only throws a <see cref="FormatException"/>.
/// </summary>
public static class ChartsFuzzTargets
{
    private const int MaxRows = 200;

    private static readonly DateTime TimeOrigin = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    // Tiny sizes leave no room for the plot area once the margins are taken; huge ones multiply the coordinates
    private static readonly double[] Sizes = [640, 400, 1, 7, 50, 120, 300, 1000, 0.25, 4096, 33.3, 1e6, 200, 500, 80, 2];

    private static readonly string[] Tokens =
    [
        ",", "\n", "@", "-", "+", ".", "e", "E", "0", "1", "-1", "0.5", "1e308", "-1e308", "1e-308", "5e-324", "-0", "NaN", "Infinity", "-Infinity",
        "@0", "@-730000", "@2900000", "@36524", "<", ">", "&", "\"", "'", "\t", "\r", "\u00E9", "\U0001F600", "\uD800", "\uFFFE", "\0",
        "a", "b", "c", "/", "a/b", "a/b/c", "//", "$", "^", "$1.50", "^0.5", "$NaN", "^-Infinity", "$1E+300",
        "~", "~60000", "~-90000", "~1e14", "%", "%0", "%43200000",
    ];

    private static readonly string[] GeoJsonTokens =
    [
        "{", "}", "[", "]", ",", ":", "\"", "null", "true", "false", "0", "-1", "1.5", "1e400", "-180", "180", "90", "-90", "360",
        "\"type\"", "\"coordinates\"", "\"features\"", "\"geometry\"", "\"geometries\"", "\"properties\"", "\"id\"",
        "\"FeatureCollection\"", "\"Feature\"", "\"Point\"", "\"MultiPoint\"", "\"LineString\"", "\"MultiLineString\"", "\"Polygon\"", "\"MultiPolygon\"", "\"GeometryCollection\"",
    ];


    private enum PlotKind
    {
        Bar,
        Line,
        Area,
        Dot,
        Text,
        Tick,
        Rect,
        RuleX,
        RuleY,
        Box,
        Violin,
        Ridgeline,
        Contour,
        Hexbin,
        Candlestick,
        Waterfall,
        Funnel,
        Arc,
        Annotation,
        Sankey,
        Chord,
        Network,
        ParallelCoordinates,
        Layers,
    }

    private static readonly PlotKind[] PlotKinds = Enum.GetValues<PlotKind>();

    /// <summary>
    /// The input is a byte that selects the kind of mark, a byte of scales and coordinates, a byte of options, a byte
    /// that selects the width (low nibble) and the height (high nibble), then a text: its first line is the title, and
    /// each other line is a row of fields separated by commas. A field is missing when empty, a time when it is
    /// <c>@</c> followed by a number of days since 2000-01-01, a duration or a time of a day when it is <c>~</c> or
    /// <c>%</c> followed by a number of milliseconds, a number when it parses as one (<c>NaN</c> and
    /// <c>Infinity</c> included), and a category otherwise.
    /// </summary>
    [FuzzTarget("charts-plot")]
    [FuzzSeedSource(nameof(GetPlotSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void PlotTarget(byte kindByte, byte scales, byte options, byte size, string text)
    {
        var kind = PlotKinds[kindByte % PlotKinds.Length];
        var (title, rows) = ReadRows(text);

        var plot = CreatePlot(title, size, options);
        plot.XScale = CreateScale(scales & 7);
        plot.YScale = CreateScale((scales >> 3) & 7);
        if ((scales & 0x40) != 0)
        {
            plot.Coordinates = new PolarCoordinates { InnerRadius = (scales & 0x80) != 0 ? 0.4 : 0, StartAngle = -90, EndAngle = (scales & 0x80) != 0 ? 90 : 360 };
        }

        foreach (var mark in CreateMarks(kind, rows, options))
        {
            plot.Add(mark);
        }

        try
        {
            CheckPlot(plot, kind.ToString());
        }
        catch (InvalidOperationException ex) when (kind is PlotKind.Sankey && ex.Message.Contains("cycle", StringComparison.Ordinal))
        {
        }
    }

    /// <summary>
    /// The options that <c>charts-plot</c> does not use. The input is a byte that selects the kind of mark, a byte of
    /// transforms, a byte of options, a byte of coordinates, then rows as in <c>charts-plot</c>.
    /// </summary>
    [FuzzTarget("charts-options")]
    [FuzzSeedSource(nameof(GetOptionsSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void OptionsTarget(byte kindByte, byte transforms, byte options, byte coordinates, string text)
    {
        var kind = PlotKinds[kindByte % PlotKinds.Length];
        var (title, rows) = ReadRows(text);
        var plot = new Plot { Title = title, Subtitle = (options & 0x80) != 0 ? title : null };
        plot.XAxis.TickRotation = (options & 0x20) != 0 ? 30 : null;
        plot.Legend.MaxHeight = (options & 0x40) != 0 ? 40 : null;

        // The kinds of coordinates: a map for any mark, and the transposed Cartesian and polar ones
        GeoProjection projection = ((coordinates >> 3) & 3) switch
        {
            0 => new EquirectangularProjection(),
            1 => new MercatorProjection(),
            2 => new EqualEarthProjection(),
            _ => new AlbersProjection(),
        };
        plot.Coordinates = (coordinates & 7) switch
        {
            0 or 1 or 2 => new CartesianCoordinates { Transposed = true },
            3 => new PolarCoordinates { Transposed = true, StartAngle = -3600, EndAngle = 10 },
            4 or 5 => new GeoCoordinates { Projection = projection, GraticuleStep = 15, Outline = true },
            _ => null,
        };

        // The numbers of the first row are the ticks, or the bounds, of the scales
        var numbers = rows.Count is 0 ? [] : Enumerable.Range(0, 5).Select(i => rows[0][i]).OfType<double>().ToArray();
        ContinuousScale? scale = (coordinates >> 5) switch
        {
            1 => new LinearScale { Ticks = numbers },
            2 => new LogScale { Ticks = numbers },
            3 => new LinearScale { Minimum = numbers.Length > 0 ? numbers[0] : null },
            4 => new LogScale { Maximum = numbers.Length > 0 ? numbers[0] : null },
            5 => new TimeScale { TimeZone = CreateTimeZone(TimeSpan.FromMinutes((options * 3) - 380)) },
            6 => new LinearScale { Minimum = numbers.Length > 0 ? numbers[0] : null, Maximum = numbers.Length > 1 ? numbers[1] : null, Reverse = true },
            _ => null,
        };
        if ((options & 8) != 0)
        {
            plot.XScale = scale;
        }
        else
        {
            plot.YScale = scale;
        }

        Transform?[] all = [CreateTransform(transforms & 15, options), CreateTransform(transforms >> 4, options)];
        foreach (var mark in CreateMarks(kind, rows, (byte)(options & 0x17)))
        {
            SetTransform(mark, new CompositeTransform([.. all.OfType<Transform>()]));
            if (mark is BarMark<Row> bar)
            {
                bar.Group = row => row[2];
            }

            plot.Add(mark);
        }

        try
        {
            CheckPlot(plot, kind.ToString());
        }
        catch (InvalidOperationException ex) when (kind is PlotKind.Sankey && ex.Message.Contains("cycle", StringComparison.Ordinal))
        {
        }
    }

    /// <summary>
    /// The input is a byte that selects a property, a byte of options, then small numbers (a byte each). The properties are
    /// those a reader expects of a chart: the stacks of each group start at the baseline, a tick is at the place of the
    /// value of its label, a bar, a box and a violin are centered on their x value, every row with values is drawn, and
    /// the connectors of a waterfall are between its bars, and the approximations and the incremental computations agree with
    /// the direct ones.
    /// </summary>
    [FuzzTarget("charts-properties")]
    [FuzzSeedSource(nameof(GetPropertiesSeeds))]
    internal static void PropertiesTarget(byte selector, byte options, ReadOnlySpan<byte> data)
    {
        var values = data[..Math.Min(data.Length, MaxRows)].ToArray();
        if (values.Length is 0)
            return;

        switch (selector % 10)
        {
            case 0:
                CheckStacks(values, options);
                break;
            case 1:
                CheckTickLabels(values, options);
                break;
            case 2:
                CheckCenters(values, options);
                break;
            case 3:
                CheckRowsAreDrawn(values, options);
                break;
            case 4:
                CheckStackedAreas(values, options);
                break;
            case 5:
                CheckWindow(values, options);
                break;
            case 6:
                CheckDensity(values, options);
                break;
            case 7:
                CheckFlows(values, options);
                break;
            case 9:
                CheckWaterfall(values, options);
                break;
            default:
                CheckQuadtree(values);
                break;
        }
    }

    /// <summary>
    /// The input is a byte that selects the mark (pack, treemap, partition, tree) and the way the tree is built (paths or
    /// identifiers), a byte of options, a byte that selects the size, then rows as in <c>charts-plot</c>: the first field
    /// is the path of the node (or its identifier), the second its value, the third the identifier of its parent.
    /// <see cref="Hierarchy.Stratify"/> may only reject the rows with an <see cref="ArgumentException"/>. The three low
    /// bits of the options select the node that is the root of the chart: a node of a larger tree is drawn as the same tree
    /// built alone.
    /// </summary>
    [FuzzTarget("charts-hierarchy")]
    [FuzzSeedSource(nameof(GetHierarchySeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void HierarchyTarget(byte selector, byte options, byte size, string text)
    {
        var (title, rows) = ReadRows(text);

        HierarchyNode<Row?> root;
        if ((selector & 0x10) == 0)
        {
            var separator = (selector & 0x20) == 0 ? '/' : ' ';
            try
            {
                root = Hierarchy.FromPaths(rows, row => row.Text(0) ?? "", row => row.Number(1), separator);
            }
            catch (ArgumentException) when (rows.Exists(row => (row.Text(0) ?? "").Split(separator, StringSplitOptions.RemoveEmptyEntries).Length > 1000))
            {
                return;
            }

            CheckPaths(root, rows, separator);
        }
        else
        {
            try
            {
                root = Hierarchy.Stratify(rows, row => row.Text(0) ?? "", row => row.Text(2), row => row.Number(1))!;
            }
            catch (ArgumentException ex) when (ex.GetType() == typeof(ArgumentException))
            {
                return;
            }
        }

        var nodes = root.Descendants().ToList();
        var node = nodes[(options & 7) * nodes.Count / 8];
        CheckHierarchyLayouts(node);
        var mark = CreateMark(node);
        CheckPlot(CreateHierarchyPlot(mark), mark.GetType().Name);
        if (node == root)
            return;

        HierarchyNode<Row?> alone;
        if ((selector & 0x10) == 0)
        {
            var separator = (selector & 0x20) == 0 ? '/' : ' ';
            var prefix = node.Ancestors().Reverse().Skip(1).Select(ancestor => ancestor.Name).ToArray();
            var subtreeRows = rows.Where(row => GetSegments(row).Take(prefix.Length).SequenceEqual(prefix, StringComparer.Ordinal));
            alone = Hierarchy.FromPaths(subtreeRows, row => string.Join(separator, GetSegments(row).Skip(prefix.Length)), row => row.Number(1), separator);

            string[] GetSegments(Row row) => (row.Text(0) ?? "").Split(separator, StringSplitOptions.RemoveEmptyEntries);
        }
        else
        {
            var subtreeRows = node.Descendants().Select(descendant => descendant.Data).ToHashSet();
            alone = Hierarchy.Stratify(rows.Where(subtreeRows.Contains), row => row!.Text(0) ?? "", row => row == node.Data ? null : row!.Text(2), row => row!.Number(1))!;
        }

        FuzzAssert.Equal(alone.Value, node.Value, "The value of a node depends on the tree above it");
        FuzzAssert.True(GetPartition(alone).SequenceEqual(GetPartition(node)), "The partition of a node of a larger tree differs from the one of the same tree alone");
        FuzzAssert.True(GetTreemap(alone).SequenceEqual(GetTreemap(node)), "The treemap of a node of a larger tree differs from the one of the same tree alone");
        FuzzAssert.True(GetPoints(new TreeLayout().Layout(alone)).SequenceEqual(GetPoints(new TreeLayout().Layout(node))), "The tree of a node of a larger tree differs from the one of the same tree alone");
        FuzzAssert.True(GetPoints(new ClusterLayout().Layout(alone)).SequenceEqual(GetPoints(new ClusterLayout().Layout(node))), "The cluster of a node of a larger tree differs from the one of the same tree alone");
        FuzzAssert.True(GetCircles(alone).SequenceEqual(GetCircles(node)), "The circles of a node of a larger tree differ from the ones of the same tree alone");

        // This tiling depends on the depth of the nodes in the whole tree, as in d3
        if (mark is TreemapMark<Row?> { Tiling: TreemapTiling.SliceDice })
            return;

        var aloneMark = CreateMark(alone);
        foreach (var item in new[] { mark, aloneMark })
        {
            // The default labels, tooltips and colors come from the whole tree
            item.Label = item.Title = current => current == item.Root ? "root" : current.Name;
            item.FillColor = SceneColor.Black;
        }

        FuzzAssert.Equal(CreateHierarchyPlot(aloneMark).ToSvg(), CreateHierarchyPlot(mark).ToSvg(), "The chart of a node of a larger tree differs from the one of the same tree alone");

        HierarchyMark<Row?> CreateMark(HierarchyNode<Row?> root) => (selector & 3) switch
        {
            0 => new PackMark<Row?>(root) { Padding = (options & 0x40) != 0 ? 0 : 3, Label = node => node.Name },
            1 => new TreemapMark<Row?>(root) { Tiling = (TreemapTiling)(((selector >> 2) & 3) + (selector >> 7)), PaddingOuter = (options & 0x40) != 0 ? 2 : 0, PaddingTop = (options & 0x80) != 0 ? 12 : 0 },
            2 => new PartitionMark<Row?>(root) { ShowRoot = (options & 0x40) != 0 },
            _ => new TreeMark<Row?>(root) { Layout = (TreeLayoutKind)((selector >> 2) & 1) },
        };

        Plot CreateHierarchyPlot(Mark mark)
        {
            var plot = CreatePlot(title, size, options);
            if ((selector & 0x40) != 0)
            {
                plot.Coordinates = new PolarCoordinates();
            }

            plot.Add(mark);
            return plot;
        }
    }

    /// <summary>The nodes are inside the bounds of the layouts, a square of size 1, whether or not their root is a node of a larger tree.</summary>
    private static void CheckHierarchyLayouts(HierarchyNode<Row?> root)
    {
        foreach (var (x0, y0, x1, y1) in GetPartition(root).Concat(GetTreemap(root)))
        {
            // The remainder of a squarified treemap is rounded when a value is much larger than the next ones: their rectangles,
            // too thin to be seen, can be longer than the space that is left
            if (x1 - x0 < 1e-7 || y1 - y0 < 1e-7)
                continue;

            FuzzAssert.True(x0 >= -1e-6 && y0 >= -1e-6 && x1 <= 1 + 1e-6 && y1 <= 1 + 1e-6, $"A rectangle is out of the bounds of its layout: {x0}, {y0}, {x1}, {y1}");
        }

        foreach (var (x, y) in GetPoints(new TreeLayout().Layout(root)).Concat(GetPoints(new ClusterLayout().Layout(root))))
        {
            FuzzAssert.True(x is >= -1e-6 and <= 1 + 1e-6 && y is >= -1e-6 and <= 1 + 1e-6, $"A point is out of the bounds of its layout: {x}, {y}");
        }

        // The circles whose values are about 10^20 apart are misplaced, as the positions of the small ones are rounded, and
        // so are the circles of the tiniest values, as the squares of their radii underflow
        var values = root.Leaves().Select(leaf => leaf.Value).Where(value => value > 0).DefaultIfEmpty(1).ToArray();
        if (values.Min() < 1e-100 || values.Max() / values.Min() > 1e15)
            return;

        foreach (var (x, y, radius) in GetCircles(root))
        {
            FuzzAssert.True(x - radius >= -1e-6 && y - radius >= -1e-6 && x + radius <= 1 + 1e-6 && y + radius <= 1 + 1e-6, $"A circle is out of the bounds of its layout: {x}, {y}, {radius}");
        }
    }

    private static IEnumerable<(double X0, double Y0, double X1, double Y1)> GetPartition(HierarchyNode<Row?> root) => new PartitionLayout().Layout(root).Select(rectangle => (rectangle.X0, rectangle.Y0, rectangle.X1, rectangle.Y1));

    private static IEnumerable<(double X0, double Y0, double X1, double Y1)> GetTreemap(HierarchyNode<Row?> root) => new TreemapLayout().Layout(root).Select(rectangle => (rectangle.X0, rectangle.Y0, rectangle.X1, rectangle.Y1));

    private static IEnumerable<(double X, double Y, double Radius)> GetCircles(HierarchyNode<Row?> root) => new PackLayout().Layout(root).Select(circle => (circle.X, circle.Y, circle.Radius));

    private static IEnumerable<(double X, double Y)> GetPoints(IReadOnlyList<HierarchyPoint<Row?>> points) => points.Select(point => (point.X, point.Y));

    /// <summary>
    /// The input is a byte that selects the projection and the options of the map, then a GeoJSON document. Reading it
    /// throws a <see cref="FormatException"/> or gives features, read the same from a string and from a stream, that a
    /// map draws.
    /// </summary>
    [FuzzTarget("charts-geojson")]
    [FuzzSeedSource(nameof(GetGeoJsonSeeds))]
    [FuzzDictionary(nameof(GeoJsonTokens))]
    internal static void GeoJsonTarget(byte flags, string json)
    {
        IReadOnlyList<GeoFeature> features;
        try
        {
            features = GeoJson.Parse(json);
        }
        catch (FormatException)
        {
            return;
        }

        GeoProjection projection = (flags & 3) switch
        {
            0 => new EquirectangularProjection(),
            1 => new MercatorProjection(),
            2 => new EqualEarthProjection(),
            _ => new AlbersProjection(),
        };

        // A region that crosses the 180th meridian: a small one, or one almost as wide as the world
        GeoBounds? extent = (flags & 0xD0) switch
        {
            0xC0 => new GeoBounds(175, -25, -175, -10),
            0xD0 => new GeoBounds(-160, -50, -170, 70),
            _ => null,
        };
        var plot = new Plot { Title = "Map", Coordinates = new GeoCoordinates { Projection = projection, Extent = extent, Outline = (flags & 4) != 0, GraticuleStep = (flags & 8) != 0 ? 30 : null } };
        plot.Add(new GeoMark<GeoFeature>(features, feature => feature.Geometry)
        {
            Fill = (flags & 0x10) != 0 ? feature => feature.Properties.GetValueOrDefault("value") : null,
            Title = feature => feature.Id,
        });
        var svg = CheckPlot(plot, "GeoMark");

        // The same document read from UTF-8 bytes, when the text can be encoded (no unpaired surrogates)
        if ((flags & 0x20) != 0 && !HasUnpairedSurrogate(json))
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
            var streamFeatures = GeoJson.Read(stream);
            var streamPlot = new Plot { Title = "Map", Coordinates = plot.Coordinates };
            streamPlot.Add(new GeoMark<GeoFeature>(streamFeatures, feature => feature.Geometry)
            {
                Fill = (flags & 0x10) != 0 ? feature => feature.Properties.GetValueOrDefault("value") : null,
                Title = feature => feature.Id,
            });
            FuzzAssert.Equal(svg, streamPlot.ToSvg(), "The features read from a stream draw differently from the features read from a string");
        }
    }


    /// <summary>The data of the node of a path is the first row with this path, in any order of the rows.</summary>
    private static void CheckPaths(HierarchyNode<Row?> root, List<Row> rows, char separator)
    {
        var checkedNodes = new HashSet<HierarchyNode<Row?>>();
        foreach (var row in rows)
        {
            var node = root;
            foreach (var segment in (row.Text(0) ?? "").Split(separator, StringSplitOptions.RemoveEmptyEntries))
            {
                node = node.Children.First(child => string.Equals(child.Name, segment, StringComparison.Ordinal));
            }

            if (checkedNodes.Add(node) && !ReferenceEquals(row, node.Data))
                FuzzAssert.Fail("The data of a node is not the first row with its path");
        }

        foreach (var node in root.Descendants())
        {
            if (!checkedNodes.Contains(node) && node.Data is not null)
                FuzzAssert.Fail("An intermediate node has data");
        }
    }

    /// <summary>
    /// The input is a byte that selects the check and the options, 8 bytes of a number, then small numbers (a byte each):
    /// a regression does not depend on the origin of the x values, a window larger than the series includes all of it,
    /// grouping by a time keeps the distinct times, identical values have a bin, and a log axis has a limited number of
    /// ticks for any base.
    /// </summary>
    [FuzzTarget("charts-transforms")]
    [FuzzSeedSource(nameof(GetTransformsSeeds))]
    internal static void TransformsTarget(byte flags, ReadOnlySpan<byte> data)
    {
        Span<byte> buffer = stackalloc byte[8];
        for (var i = 0; i < buffer.Length; i++)
        {
            buffer[i] = FuzzReader.ReadByte(ref data);
        }

        var bits = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(buffer);
        var number = BitConverter.Int64BitsToDouble(bits);
        CheckNumberFormat(number);
        CheckNumberFormat(bits % 2_000_000_000_000 / 1e6);
        CheckNumberFormat(bits % 2_000_000_000_000 / 1e9);
        var values = data[..Math.Min(data.Length, MaxRows)].ToArray();
        var plot = new Plot();
        switch (flags % 5)
        {
            case 0:
                {
                    var points = values.Select((value, i) => (X: (double)(sbyte)(value ^ (i * 37)), Y: (double)(sbyte)value)).ToArray();
                    var degree = (flags >> 3) % 11;
                    if (points.Select(point => point.X).Distinct().Count() <= degree)
                        return;

                    // The shift is an integer small enough for the shifted values to be exact
                    var shift = (double)(bits % (1L << 40));
                    var fit = Regression.Fit(points, degree);
                    var shiftedFit = Regression.Fit(points.Select(point => (point.X + shift, point.Y)), degree);
                    foreach (var point in points)
                    {
                        FuzzAssert.Equal(fit.Evaluate(point.X), shiftedFit.Evaluate(point.X + shift), "The fitted value depends on the origin of the x values");
                    }

                    break;
                }

            case 1:
                {
                    var anchor = (WindowAnchor)((flags >> 3) % 3);
                    var minimumSize = Math.Max(1, values.Length * 2);
                    var size = (int)(minimumSize + (long)((ulong)bits % (uint)(int.MaxValue - minimumSize)));
                    FuzzAssert.Equal(CreateWindowChart(values, anchor, minimumSize), CreateWindowChart(values, anchor, size), "A window larger than the series depends on its size");
                    break;
                }

            case 2:
                {
                    // Times in the same second, a millisecond or more apart
                    var origin = new DateTime((long)((ulong)bits % (ulong)TimeSpan.FromDays(3_650_000).Ticks), DateTimeKind.Utc);
                    var times = values.Select(value => origin.AddMilliseconds(value)).ToArray();
                    plot.Add(new DotMark<DateTime>(times, time => time, _ => 1) { Transform = new GroupTransform() });
                    if ((flags & 8) != 0)
                    {
                        plot.XScale = new BandScale();
                    }

                    CheckPlot(plot, "grouped times");
                    FuzzAssert.Equal(times.Distinct().Count(), CountCircles(plot.CreateScene()), "Distinct times are in the same group");
                    break;
                }

            case 3:
                // The scales of the numbers close to the bounds of double overflow
                if (!double.IsFinite(number) || Math.Abs(number) > 1e300)
                    return;

                plot.Add(new RectMark<double>([number, number]) { X = value => value, Transform = new BinTransform() });
                plot.Add(new DotMark<double>([number], value => value, _ => 1));
                CheckPlot(plot, "histogram");
                break;

            default:
                {
                    var logBase = (flags & 8) != 0 ? 1 + Math.Abs(number) : 1 + ((1 + ((ulong)bits % 1_000_000)) * Math.Pow(2, -52));
                    if (!(logBase > 1) || !double.IsFinite(logBase))
                        return;

                    var ticks = 0;
                    plot.XScale = new LogScale
                    {
                        Base = logBase,
                        Minimum = 1,
                        Maximum = 10,
                        Nice = false,
                        TickFormat = value =>
                        {
                            ticks++;
                            return value.ToString(CultureInfo.InvariantCulture);
                        },
                    };
                    plot.Add(new DotMark<byte>(values, value => value, value => value));
                    CheckScene(plot.CreateScene(), "log");
                    if (ticks > 1000)
                        FuzzAssert.Fail("A log axis has too many ticks");

                    break;
                }
        }
    }

    /// <summary>The bars of each group are a stack from the baseline, as high as the sum of its values.</summary>
    private static void CheckStacks(byte[] values, byte options)
    {
        var rows = values.Select((value, i) => (X: i * 5 % 3, Group: value & 3, Series: (value >> 2) & 3, Y: (value >> 4) + 1)).ToArray();
        var plot = new Plot();
        plot.Add(new BarMark<(int X, int Group, int Series, int Y)>(rows, row => row.X, row => row.Y)
        {
            Group = row => row.Group,
            Fill = row => "s" + row.Series.ToString(CultureInfo.InvariantCulture),
            Transform = (options & 1) != 0 ? new CompositeTransform(new GroupTransform(), new StackTransform()) : new StackTransform { Order = (StackOrder)((options >> 1) & 3) },
        });
        var totals = rows.GroupBy(row => (row.X, row.Group)).Select(group => group.Sum(row => row.Y)).Order().ToArray();
        var stacks = GetShapes<SceneRectangle>(plot).GroupBy(bar => Math.Round(bar.X, 3, MidpointRounding.AwayFromZero)).ToArray();
        FuzzAssert.Equal(totals.Length, stacks.Length, "There is not a stack for each group");
        var baseline = stacks[0].Max(bar => bar.Y + bar.Height);
        var heights = new List<double>();
        foreach (var stack in stacks)
        {
            CheckClose(baseline, stack.Max(bar => bar.Y + bar.Height), "The first bar of a stack is not on the baseline");
            var height = stack.Sum(bar => bar.Height);
            CheckClose(baseline - stack.Min(bar => bar.Y), height, "The bars of a stack do not follow each other");
            heights.Add(height);
        }

        heights.Sort();
        for (var i = 0; i < totals.Length; i++)
        {
            CheckClose(heights[^1] * totals[i] / totals[^1], heights[i], "The height of a stack is not the sum of its values");
        }
    }

    /// <summary>Each label of an axis is the value at the place of its tick.</summary>
    private static void CheckTickLabels(byte[] values, byte options)
    {
        double[] divisors = [1, 2, 4, 8, 10, 100, 1000, 3];
        var divisor = divisors[options & 7];
        var ticks = values.Take(6).Select(value => Math.Round(value / divisor, 6, MidpointRounding.AwayFromZero)).Distinct().Order().ToArray();
        if (ticks.Length < 2)
            return;

        var explicitTicks = (options & 8) != 0;
        var plot = new Plot { Height = 2000 };
        plot.YScale = new LinearScale { Minimum = ticks[0], Maximum = ticks[^1], Ticks = explicitTicks ? ticks : null, Nice = false };
        if (explicitTicks)
        {
            var format = NumberFormats.ForValues(ticks, aligned: (options & 16) != 0);
            FuzzAssert.Equal(ticks.Length, ticks.Select(format).Distinct(StringComparer.Ordinal).Count(), "Two ticks have the same label");
        }

        plot.Add(new DotMark<double>([ticks[0], ticks[^1]], _ => 1, value => value));
        var dots = GetShapes<SceneCircle>(plot);
        FuzzAssert.Equal(2, dots.Count, "The bounds of the domain are not drawn");
        var axes = plot.CreateScene().Root.Children.OfType<SceneGroup>().Single(group => group.CssClass is "axes");
        var labels = axes.Children.OfType<SceneText>().Where(text => text.Anchor is SceneTextAnchor.End).ToArray();
        if (explicitTicks)
        {
            foreach (var label in labels)
            {
                FuzzAssert.True(ticks.Contains(double.Parse(label.Text, CultureInfo.InvariantCulture)), $"The label {label.Text} is not the value of a tick");
            }
        }

        // The labels are all at the same distance from their tick
        var offsets = labels.Select(label =>
        {
            var ratio = (double.Parse(label.Text, CultureInfo.InvariantCulture) - ticks[0]) / (ticks[^1] - ticks[0]);
            return label.Y - (dots[0].CenterY + (ratio * (dots[1].CenterY - dots[0].CenterY)));
        }).ToArray();
        FuzzAssert.True(offsets.Length is 0 || offsets.Max() - offsets.Min() < 0.01, "A label is not at the place of its value");
    }

    /// <summary>The marks drawn in a band are centered on the rule at their x value.</summary>
    private static void CheckCenters(byte[] values, byte options)
    {
        var rows = values.Select((value, i) => (X: (value & 7) * 10, Y: (i * 7 % 13) + (value >> 4))).ToArray();
        var positions = rows.Select(row => row.X).Distinct().ToArray();
        var distinct = rows.DistinctBy(row => row.X).ToArray();
        Mark mark = (options & 3) switch
        {
            0 => new BarMark<(int X, int Y)>(distinct, row => row.X, row => row.Y + 1),
            1 => new BoxMark<(int X, int Y)>(rows, row => row.X, row => row.Y),
            2 => new ViolinMark<(int X, int Y)>(rows, row => row.X, row => row.Y) { ShowBox = false },
            _ => new WaterfallMark<(int X, int Y)>(distinct, row => row.X, row => row.Y + 1),
        };
        mark.CssClass = "mark";
        var plot = new Plot
        {
            XScale = ((options >> 2) & 3) switch
            {
                0 => new LinearScale(),
                1 => new PointScale(),
                2 => new BandScale(),
                _ => new SqrtScale(),
            },
        };
        plot.Add(mark);
        plot.Add(new RuleXMark<int>(positions, x => x) { CssClass = "rule" });
        var groups = plot.CreateScene().Root.Children.OfType<SceneGroup>().Single(group => group.CssClass is "marks").Children.OfType<SceneGroup>().ToArray();
        var rules = groups.Single(group => group.CssClass is "rule").Children.OfType<SceneLine>().Select(line => line.X1).ToArray();
        var shapes = GetShapes(groups.Single(group => group.CssClass is "mark")).Where(shape => shape is SceneRectangle or ScenePath).ToArray();
        FuzzAssert.Equal(positions.Length, rules.Length, "A rule is not drawn");
        FuzzAssert.Equal(positions.Length, shapes.Length, "A mark of a band is not drawn");
        foreach (var shape in shapes)
        {
            var bounds = shape.GetBounds(_ => null)!.Value;
            FuzzAssert.True(rules.Any(rule => Math.Abs(rule - (bounds.X + (bounds.Width / 2))) < 0.01), "A mark is not centered on its x value");
        }
    }

    /// <summary>Each row that has values is drawn, unless its scale cannot map it, in the facet of the row.</summary>
    private static void CheckRowsAreDrawn(byte[] values, byte options)
    {
        var logarithmic = (options & 1) != 0;
        var rows = values.Select((value, i) => (X: i, Y: value is 255 ? double.NaN : (sbyte)value, Facet: value & 3)).ToArray();
        var plot = new Plot { YScale = logarithmic ? new LogScale() : null };
        plot.Add(new DotMark<(int X, double Y, int Facet)>(rows, row => row.X, row => row.Y)
        {
            FacetX = (options & 2) != 0 ? row => row.Facet : null,
            FacetY = (options & 4) != 0 ? row => row.Facet * 2 : null,
            Transform = (options & 8) != 0 ? new WindowTransform { Size = 1 } : null,
        });
        FuzzAssert.Equal(rows.Count(row => logarithmic ? row.Y > 0 : !double.IsNaN(row.Y)), GetShapes<SceneCircle>(plot).Count, "The number of dots is not the number of rows with values");
    }

    /// <summary>A stacked area has a point for every x value between its ends, on top of the areas under it.</summary>
    private static void CheckStackedAreas(byte[] values, byte options)
    {
        var rows = values.Select(value => (X: (double)(value & 7), Series: (value >> 3) & 3, Y: (value >> 5) + 1.0)).DistinctBy(row => (row.X, row.Series)).ToArray();
        if ((options & 8) == 0)
        {
            rows = [.. rows.OrderBy(row => row.X)];
        }

        var data = new MarkData(rows.Length)
        {
            X = ChannelValues.FromNumbers([.. rows.Select(row => row.X)]),
            Y = ChannelValues.FromNumbers([.. rows.Select(row => row.Y)]),
            Fill = ChannelValues.FromCategories([.. rows.Select(row => row.Series.ToString(CultureInfo.InvariantCulture))]),
            IsArea = true,
            AreaCurve = (Curve)((options & 7) % 6),
        };
        var stacked = new StackTransform().Apply(data);
        var points = Enumerable.Range(0, stacked.Count).Select(i => (X: stacked.X!.Numbers[i], Series: stacked.Fill!.GetCategory(i), Start: stacked.Y1!.Numbers[i], End: stacked.Y2!.Numbers[i])).ToArray();
        foreach (var series in points.GroupBy(point => point.Series))
        {
            var (first, last) = (series.Min(point => point.X), series.Max(point => point.X));
            var expected = rows.Select(row => row.X).Distinct().Where(x => x >= first && x <= last).Order();
            FuzzAssert.True(expected.SequenceEqual(series.Select(point => point.X).Order()), "An area does not have a point for each x value");
            foreach (var row in rows.Where(row => row.Series.ToString(CultureInfo.InvariantCulture) == series.Key))
            {
                var point = series.Single(point => point.X == row.X);
                CheckClose(row.Y, point.End - point.Start, "The value of an area changed");
            }
        }

        foreach (var stack in points.GroupBy(point => point.X))
        {
            var top = 0.0;
            foreach (var point in stack.OrderBy(point => point.Start))
            {
                CheckClose(top, point.Start, "Two areas overlap");
                top = point.End;
            }
        }

        // The series of the areas are the values of their fill, or of their stroke without a fill
        var fillPaths = GetPaths(useStroke: false);
        var strokePaths = GetPaths(useStroke: true);
        FuzzAssert.Equal(rows.DistinctBy(row => row.Series).Count(), strokePaths.Count, "There is not an area for each stroke");
        FuzzAssert.True(fillPaths.Zip(strokePaths).All(pair => pair.First.Data.Commands.SequenceEqual(pair.Second.Data.Commands)), "The areas whose series are their strokes differ from the ones whose series are their fills");

        List<ScenePath> GetPaths(bool useStroke)
        {
            var plot = new Plot();
            plot.Legend.Visible = false;
            plot.Add(new AreaMark<(double X, int Series, double Y)>(rows, row => row.X, row => row.Y)
            {
                Fill = useStroke ? null : row => row.Series,
                Stroke = useStroke ? row => row.Series : null,
                Curve = (Curve)((options & 7) % 6),
                Transform = (options & 16) == 0 ? new StackTransform { Offset = (StackOffset)((options >> 5) & 3) } : null,
            });
            return GetShapes<ScenePath>(plot);
        }
    }

    /// <summary>A connector of a waterfall goes from a bar to the next one without crossing them, in any order of the axis.</summary>
    private static void CheckWaterfall(byte[] values, byte options)
    {
        var rows = values.Distinct().Select((value, i) => (X: (int)value, Y: (sbyte)(value ^ (i * 37)))).ToArray();
        var transposed = (options & 2) != 0;
        var plot = new Plot
        {
            Coordinates = new CartesianCoordinates { Transposed = transposed },
            XScale = ((options >> 2) & 3) switch
            {
                0 => new BandScale(),
                1 => new PointScale(),
                2 => new BandScale { Domain = [.. rows.Select(row => row.X.ToString(CultureInfo.InvariantCulture)).Order(StringComparer.Ordinal)] },
                _ => new LinearScale(),
            },
        };
        plot.XScale.Reverse = (options & 1) != 0;
        plot.Add(new WaterfallMark<(int X, sbyte Y)>(rows, row => row.X, row => row.Y));
        var bars = GetShapes<SceneRectangle>(plot).Select(bar => transposed ? (Start: bar.Y, End: bar.Y + bar.Height) : (Start: bar.X, End: bar.X + bar.Width)).ToArray();
        var connectors = GetShapes<SceneLine>(plot).Select(line => transposed ? (Start: Math.Min(line.Y1, line.Y2), End: Math.Max(line.Y1, line.Y2)) : (Start: Math.Min(line.X1, line.X2), End: Math.Max(line.X1, line.X2))).ToArray();
        FuzzAssert.Equal(rows.Length, bars.Length, "A bar is not drawn");
        FuzzAssert.Equal(rows.Length - 1, connectors.Length, "There is not a connector between each bar and the next one");
        var inOrder = ((options >> 2) & 3) < 2;
        for (var i = 0; i < connectors.Length; i++)
        {
            // When the axis has another order than the rows, a connector can only cross the bars that are between the two
            foreach (var bar in inOrder ? bars : [bars[i], bars[i + 1]])
            {
                FuzzAssert.True(Math.Min(connectors[i].End, bar.End) - Math.Max(connectors[i].Start, bar.Start) < 1e-6, "A connector crosses a bar");
            }

            var gap = Math.Max(bars[i].Start, bars[i + 1].Start) - Math.Min(bars[i].End, bars[i + 1].End);
            CheckClose(gap, connectors[i].End - connectors[i].Start, "A connector does not join two bars");
        }
    }

    /// <summary>The reductions of the windows, computed from blocks, are those of their rows.</summary>
    private static void CheckWindow(byte[] values, byte options)
    {
        var numbers = values.Select(value => value is 255 ? double.NaN : (sbyte)value).ToArray();
        var reducer = (GroupReducer)((options & 7) % 6);
        var anchor = (WindowAnchor)((options >> 3) % 3);
        var size = 1 + (values[0] % 40);
        var results = new WindowTransform { Size = size, Anchor = anchor, Reducer = reducer }.Apply(new MarkData(numbers.Length) { Y = ChannelValues.FromNumbers(numbers) }).Y!.Numbers;
        for (var i = 0; i < numbers.Length; i++)
        {
            var first = anchor switch { WindowAnchor.Start => i, WindowAnchor.End => i - size + 1, _ => i - ((size - 1) / 2) };
            var window = Enumerable.Range(first, size).Where(index => index >= 0 && index < numbers.Length).Select(index => numbers[index]).ToArray();
            var expected = GroupTransform.Reduce(reducer, window.Length, [.. window.Where(value => !double.IsNaN(value))]);
            FuzzAssert.True(double.IsNaN(expected) ? double.IsNaN(results[i]) : Math.Abs(expected - results[i]) < 1e-9, "The reduction of a window is not the reduction of its rows");
        }
    }

    /// <summary>The densities, which ignore the far points, are the sums of the kernels of all the points.</summary>
    private static void CheckDensity(byte[] values, byte options)
    {
        var sorted = values.Select(value => (double)value).Order().ToArray();
        var bandwidth = 0.1 + options;
        for (var x = -20.0; x < 280; x += 7.3)
        {
            var expected = sorted.Sum(value => Math.Exp(-0.5 * Math.Pow((x - value) / bandwidth, 2))) / (sorted.Length * bandwidth * Math.Sqrt(2 * Math.PI));
            FuzzAssert.True(Math.Abs(expected - KernelDensity.Estimate(sorted, bandwidth, x)) < 1e-12, "The density is not the sum of the kernels");
        }

        var ys = values.Select((value, i) => (double)(value ^ i)).ToArray();
        var xs = values.Select(value => (double)value).ToArray();
        var (grid, x0, stepX, y0, stepY) = KernelDensity.Evaluate2D(xs, ys, bandwidth, 2 * bandwidth, size: 9);
        for (var i = 0; i < grid.Length; i++)
        {
            var (x, y) = (x0 + (i % 9 * stepX), y0 + (i / 9 * stepY));
            var expected = xs.Zip(ys, (vx, vy) => Math.Exp(-0.5 * (Math.Pow((x - vx) / bandwidth, 2) + Math.Pow((y - vy) / (2 * bandwidth), 2)))).Sum() / (xs.Length * 4 * Math.PI * bandwidth * bandwidth);
            FuzzAssert.True(Math.Abs(expected - grid[i]) < 1e-12, "The density of a cell is not the sum of the kernels");
        }
    }

    /// <summary>The nodes of a Sankey and of a chord diagram are as large as their values.</summary>
    private static void CheckFlows(byte[] values, byte options)
    {
        // The links go to a node with a larger index, so they have no cycle
        var links = values.Select((value, i) => (Source: value & 15, Target: (value & 15) + 1 + (i % 5), Value: (value >> 4) + 1.0)).ToArray();
        var sankey = SankeyLayout.Compute([.. links.Select(link => (link.Source.ToString(CultureInfo.InvariantCulture), link.Target.ToString(CultureInfo.InvariantCulture), link.Value))], new SceneBounds(0, 0, 600, 1000), 10, options & 31, 6, (SankeyAlignment)((options >> 5) & 3));
        var scale = sankey.Nodes.Max(node => (node.Y1 - node.Y0) / node.Value);
        foreach (var node in sankey.Nodes)
        {
            CheckClose(node.Value * scale, node.Y1 - node.Y0, "The height of a node of the Sankey diagram is not in proportion to its value");
            CheckClose(Math.Max(node.SourceLinks.Sum(link => link.Width), node.TargetLinks.Sum(link => link.Width)), node.Y1 - node.Y0, "The links do not fill their node");
        }

        foreach (var link in sankey.Links)
        {
            FuzzAssert.True(link.Target.Layer > link.Source.Layer, "A link does not go to the right");
        }

        var flows = links.GroupBy(link => (link.Source, link.Target)).ToDictionary(group => group.Key, group => group.Sum(link => link.Value));
        var (groups, chords) = ChordLayout.Compute(21, flows, padAngle: 0);
        FuzzAssert.Equal(flows.Count, chords.Count, "There is not a chord for each pair of nodes");
        var total = flows.Values.Sum();
        for (var i = 0; i < groups.Length; i++)
        {
            CheckClose(2 * Math.PI * flows.Where(flow => flow.Key.Source == i).Sum(flow => flow.Value) / total, groups[i].EndAngle - groups[i].StartAngle, "The angle of a node of the chord diagram is not in proportion to its value");
        }
    }

    /// <summary>The cells of the quadtree of a force layout have all the nodes, and the layout stays finite.</summary>
    private static void CheckQuadtree(byte[] values)
    {
        var x = values.Select(value => (double)(value & 15)).ToArray();
        var y = values.Select((value, i) => (value >> 4) + (i % 7 is 0 ? 1e-9 : 0)).ToArray();
        var tree = new ForceQuadtree(x.Length);
        FuzzAssert.True(tree.Build(x, y, strength: 1), "The quadtree of finite positions is not built");
        var cells = tree.OrderedCells;
        FuzzAssert.Equal((double)x.Length, cells[0].Strength, "The root of the quadtree does not have all the nodes");
        FuzzAssert.Equal(cells.Length, cells[0].Next, "The root of the quadtree does not have all the cells");
        CheckClose(x.Average(), cells[0].Center[0], "The center of the quadtree is not the mean of the positions");
        CheckClose(y.Average(), cells[0].Center[1], "The center of the quadtree is not the mean of the positions");
        var leafStrength = 0.0;
        for (var i = 0; i < cells.Length; i++)
        {
            FuzzAssert.True(cells[i].Next > i && cells[i].Next <= cells.Length, "A cell of the quadtree is not before the next one");
            leafStrength += cells[i].FirstNode >= 0 ? cells[i].Strength : 0;
        }

        FuzzAssert.Equal((double)x.Length, leafStrength, "The leaves of the quadtree do not have all the nodes");
        CheckExactForces(x, y);

        const int Count = ForceLayout.MaxExactCount + 10;
        var layout = new ForceLayout(Count, [.. values.Select((value, i) => (i, Count - 1 - value % 50))]);
        for (var i = 0; i < Count; i++)
        {
            layout.X[i] = x[i % x.Length];
            layout.Y[i] = y[i % y.Length];
        }

        layout.Run(5);
        FuzzAssert.True(Array.TrueForAll(layout.X, double.IsFinite) && Array.TrueForAll(layout.Y, double.IsFinite), "A node has no position");
    }

    /// <summary>The forces of a small network, computed by vectors, are the same to the last bit as one node after the other.</summary>
    private static void CheckExactForces(double[] x, double[] y)
    {
        var layout = new ForceLayout(Math.Min(x.Length, 40), []);
        for (var i = 0; i < layout.X.Length; i++)
        {
            layout.X[i] = x[i];
            layout.Y[i] = y[i];
        }

        layout.Tick();
        var jiggle = CirclePacking.CreateRandom();
        var strength = layout.ManyBodyStrength * layout.Alpha;
        var (forceX, forceY) = (new double[layout.X.Length], new double[layout.X.Length]);
        for (var i = 0; i < forceX.Length; i++)
        {
            for (var j = i + 1; j < forceX.Length; j++)
            {
                var (dx, dy) = (x[j] - x[i], y[j] - y[i]);
                var length = (dx * dx) + (dy * dy);
                if (dx is 0)
                {
                    dx = (jiggle() - 0.5) * 1e-6;
                    length += dx * dx;
                }

                if (dy is 0)
                {
                    dy = (jiggle() - 0.5) * 1e-6;
                    length += dy * dy;
                }

                var weight = strength / (length < 1 ? Math.Sqrt(length) : length);
                forceX[i] += dx * weight;
                forceY[i] += dy * weight;
                forceX[j] -= dx * weight;
                forceY[j] -= dy * weight;
            }
        }

        for (var i = 0; i < forceX.Length; i++)
        {
            FuzzAssert.Equal((forceX[i] * 0.6, forceY[i] * 0.6), (layout.VX[i], layout.VY[i]), "The vectors of the forces do not give the same sums");
        }
    }

    /// <summary>The common numbers are formatted without the custom format, and have its text.</summary>
    private static void CheckNumberFormat(double number)
    {
        if (!double.IsFinite(number))
            return;

        var rounded = NumberFormats.RoundSignificant(number, 6);
        if (Math.Abs(rounded) is >= 1e-6 and < 1e15)
        {
            FuzzAssert.Equal(rounded.ToString("#,##0.######", CultureInfo.InvariantCulture), NumberFormats.Default(number), "The number does not have the text of its format");
        }
    }

    private static void CheckClose(double expected, double actual, string message) => FuzzAssert.True(Math.Abs(expected - actual) < 1e-6 * Math.Max(1, Math.Abs(expected)), $"{message}: {expected} and {actual}");

    private static List<T> GetShapes<T>(Plot plot)
        where T : SceneElement
        => [.. GetShapes(plot.CreateScene().Root.Children.OfType<SceneGroup>().Single(group => group.CssClass is "marks")).OfType<T>()];

    private static IEnumerable<SceneElement> GetShapes(SceneElement element) => element is SceneGroup group ? group.Children.SelectMany(GetShapes) : [element];

    private static string CreateWindowChart(byte[] values, WindowAnchor anchor, int size)
    {
        var plot = new Plot();
        plot.Add(new DotMark<byte>(values, value => value, value => value) { Transform = new WindowTransform { Anchor = anchor, Size = size } });
        return CheckPlot(plot, "window");
    }

    private static int CountCircles(Scene scene)
    {
        var count = 0;
        var stack = new Stack<SceneElement>();
        stack.Push(scene.Root);
        while (stack.TryPop(out var element))
        {
            if (element is SceneCircle)
            {
                count++;
            }
            else if (element is SceneGroup group)
            {
                foreach (var child in group.Children)
                {
                    stack.Push(child);
                }
            }
        }

        return count;
    }

    private static Plot CreatePlot(string title, byte size, byte options)
    {
        var plot = new Plot
        {
            Width = Sizes[size & 15],
            Height = Sizes[size >> 4],
            Title = title.Length > 0 ? title : null,
            Subtitle = (options & 0x20) != 0 ? title : null,
            Theme = (options & 8) != 0 ? ChartTheme.Dark : ChartTheme.Light,
            Clip = (options & 0x10) != 0,
        };
        plot.Legend.Position = (LegendPosition)((options >> 6) % 3);
        return plot;
    }

    private static Scale? CreateScale(int selector) => selector switch
    {
        1 => new LinearScale { Nice = false, Zero = true },
        2 => new LogScale(),
        3 => new SymlogScale(),
        4 => new SqrtScale(),
        5 => new PowScale { Exponent = -2 },
        6 => new BandScale(),
        7 => new TimeScale(),
        _ => null,
    };

    /// <summary>A time zone with daylight saving time, from April 1 to October 1, so an hour of each year is repeated and another one is skipped.</summary>
    private static TimeZoneInfo CreateTimeZone(TimeSpan offset)
    {
        var time = new DateTime(1, 1, 1, 2, 0, 0);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1), TimeZoneInfo.TransitionTime.CreateFixedDateRule(time, 4, 1), TimeZoneInfo.TransitionTime.CreateFixedDateRule(time, 10, 1));
        return TimeZoneInfo.CreateCustomTimeZone("fuzz", offset, "fuzz", "fuzz", "fuzz", [rule]);
    }

    private static Transform? CreateTransform(int selector, byte options) => selector switch
    {
        1 => new BinTransform { Thresholds = BinThresholds.Scott },
        2 => new BinTransform { Thresholds = BinThresholds.FreedmanDiaconis },
        3 => new BinTransform { Count = options },
        4 => new StackTransform { Offset = (StackOffset)(options & 3), Order = (StackOrder)((options >> 2) & 3) },
        5 => new GroupTransform { Reducer = (GroupReducer)(options % 6) },
        6 => new CumulativeTransform(),
        7 => new CumulativeTransform { FromZero = true },
        8 => new WindowTransform { Size = 1 + (options & 7), Reducer = (GroupReducer)((options >> 2) % 6) },
        9 => new RegressionTransform { Degree = 1 + (options & 3), Samples = 10 },
        10 => new DensityTransform { Samples = 20 },
        _ => null,
    };

    private static void SetTransform(Mark mark, Transform transform)
    {
        switch (mark)
        {
            case BarMark<Row> bar:
                bar.Transform = transform;
                break;
            case LineMark<Row> line:
                line.Transform = transform;
                break;
            case AreaMark<Row> area:
                area.Transform = transform;
                break;
            case DotMark<Row> dot:
                dot.Transform = transform;
                break;
        }
    }

    /// <summary>
    /// The options byte: bit 0 adds a series channel (field 2), bit 1 a fill channel (field 2), bit 2 facets (field 3),
    /// bits 6-7 a transform for the marks that take one.
    /// </summary>
    private static IEnumerable<Mark> CreateMarks(PlotKind kind, List<Row> rows, byte options)
    {
        Func<Row, object?>? series = (options & 1) != 0 ? row => row[2] : null;
        Func<Row, object?>? fill = (options & 2) != 0 ? row => row[2] : null;
        Transform? transform = (options >> 6) switch
        {
            1 => new BinTransform(),
            2 => new StackTransform { Offset = (StackOffset)(options & 3) },
            3 => new GroupTransform { Reducer = (GroupReducer)((options >> 2) % 6) },
            _ => null,
        };

        Mark<Row> mark = kind switch
        {
            PlotKind.Bar => new BarMark<Row>(rows, row => row[0], row => row[1]) { Series = series, CornerRadius = (options & 4) != 0 ? 3 : 0, Transform = transform },
            PlotKind.Line => new LineMark<Row>(rows, row => row[0], row => row[1]) { Series = series, Curve = (Curve)(options % 6), MarkerRadius = (options & 4) != 0 ? 2 : 0, Transform = transform },
            PlotKind.Area => new AreaMark<Row>(rows, row => row[0], row => row[1]) { Series = series, Curve = (Curve)(options % 6), Transform = transform },
            PlotKind.Dot => new DotMark<Row>(rows, row => row[0], row => row[1]) { Size = (options & 4) != 0 ? row => row[3] : null, Symbol = (DotSymbol)(options % 5), Transform = transform },
            PlotKind.Text => new TextMark<Row>(rows, row => row.Text(2), row => row[0], row => row[1]) { Rotation = (options & 4) != 0 ? 45 : 0 },
            PlotKind.Tick => new TickMark<Row>(rows, row => row[0], (options & 4) != 0 ? row => row[1] : null),
            PlotKind.Rect => new RectMark<Row>(rows) { X1 = row => row[0], X2 = row => row[1], Y1 = row => row[2], Y2 = row => row[3], Text = row => row.Text(4) },
            PlotKind.RuleX => new RuleXMark<Row>(rows, row => row[0]) { Y = (options & 4) != 0 ? row => row[1] : null },
            PlotKind.RuleY => new RuleYMark<Row>(rows, row => row[0]) { X = (options & 4) != 0 ? row => row[1] : null },
            PlotKind.Box => new BoxMark<Row>(rows, row => row[0], row => row[1]),
            PlotKind.Violin => new ViolinMark<Row>(rows, row => row[0], row => row[1]) { ShowBox = (options & 4) != 0 },
            PlotKind.Ridgeline => new RidgelineMark<Row>(rows, row => row[0], row => row[1]),
            PlotKind.Contour => new ContourMark<Row>(rows, row => row[0], row => row[1]) { Filled = (options & 4) != 0 },
            PlotKind.Hexbin => new HexbinMark<Row>(rows, row => row[0], row => row[1]),
            PlotKind.Candlestick => new CandlestickMark<Row>(rows, row => row[0], row => row[1], row => row[2], row => row[3], row => row[4]),
            PlotKind.Waterfall => new WaterfallMark<Row>(rows, row => row[0], row => row[1]) { IsTotal = row => row.Text(2) is "total" },
            PlotKind.Funnel => new FunnelMark<Row>(rows, row => row[0], row => row[1]) { Label = row => row.Text(2) },
            PlotKind.Arc => new ArcMark<Row>(rows, row => row[1]) { Label = row => row.Text(0), Radius = (options & 4) != 0 ? row => row[2] : null },
            PlotKind.Annotation => new AnnotationMark<Row>(rows, row => row[0], row => row[1], row => row.Text(2)),
            PlotKind.Sankey => new SankeyMark<Row>(rows, row => row[0], row => row[1], row => row[2]) { Alignment = (SankeyAlignment)(options & 3) },
            PlotKind.Chord => new ChordMark<Row>(rows, row => row[0], row => row[1], row => row[2]),
            PlotKind.Network => new NetworkMark<Row>(rows, row => row[0], row => row[1]),
            PlotKind.ParallelCoordinates => new ParallelCoordinatesMark<Row>(rows, [.. Enumerable.Range(0, 1 + (options & 3)).Select(i => new ParallelDimension<Row>("d" + i.ToString(CultureInfo.InvariantCulture), row => row[i]))]),
            _ => new DotMark<Row>(rows, row => row[0], row => row[1]),
        };

        mark.Fill ??= fill;
        mark.Title = row => row.Text(0);
        mark.DataAttributes = row => [new("value", row[1]), new("index", row.Index)];
        if ((options & 4) != 0)
        {
            mark.FacetX = row => row[3];
        }

        yield return mark;

        if (kind is PlotKind.Layers)
        {
            // Several marks that share the scales, one on the secondary y scale
            yield return new LineMark<Row>(rows, row => row[0], row => row[2]) { UseSecondaryYScale = true, Series = series };
            yield return new BarMark<Row>(rows, row => row[0], row => row[3]) { Opacity = 0.5 };
            yield return new RuleYMark(0);
            yield return new RuleXMark(1);
        }
    }

    private static string CheckPlot(Plot plot, string description)
    {
        var scene = plot.CreateScene();
        CheckScene(scene, description);

        var svg = plot.ToSvg();
        FuzzAssert.Equal(svg, plot.ToSvg(), $"Drawing the {description} chart twice gives different outputs");
        FuzzAssert.Equal(svg, SvgSceneRenderer.Render(scene, new SvgRenderOptions { IdPrefix = "chart" }), $"The SVG of the {description} chart differs from the SVG of its scene");

        try
        {
            using var reader = XmlReader.Create(new StringReader(svg), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            reader.MoveToContent();
            FuzzAssert.Equal("svg", reader.LocalName, $"The root element of the {description} chart is not svg");
            while (reader.Read())
            {
            }
        }
        catch (XmlException ex)
        {
            FuzzAssert.Fail($"The SVG of the {description} chart is not well-formed XML: {ex.Message}");
        }

        return svg;
    }

    private static void CheckScene(Scene scene, string description)
    {
        var stack = new Stack<(SceneElement Element, string Path)>();
        stack.Push((scene.Root, "root"));
        while (stack.TryPop(out var item))
        {
            var (element, path) = item;
            path += "/" + element.GetType().Name + (element.CssClass is null ? "" : "." + element.CssClass);
            CheckFinite(element.Opacity, path, "opacity", description);
            switch (element)
            {
                case SceneGroup group:
                    if (group.Transform is { } transform)
                    {
                        CheckFinite(transform.A, path, "transform", description);
                        CheckFinite(transform.B, path, "transform", description);
                        CheckFinite(transform.C, path, "transform", description);
                        CheckFinite(transform.D, path, "transform", description);
                        CheckFinite(transform.E, path, "transform", description);
                        CheckFinite(transform.F, path, "transform", description);
                    }

                    foreach (var child in group.Children)
                    {
                        stack.Push((child, path));
                    }

                    break;

                case SceneRectangle rectangle:
                    CheckFinite(rectangle.X, path, "x", description);
                    CheckFinite(rectangle.Y, path, "y", description);
                    CheckFinite(rectangle.Width, path, "width", description);
                    CheckFinite(rectangle.Height, path, "height", description);
                    break;

                case SceneCircle circle:
                    CheckFinite(circle.CenterX, path, "cx", description);
                    CheckFinite(circle.CenterY, path, "cy", description);
                    CheckFinite(circle.Radius, path, "r", description);
                    break;

                case SceneLine line:
                    CheckFinite(line.X1, path, "x1", description);
                    CheckFinite(line.Y1, path, "y1", description);
                    CheckFinite(line.X2, path, "x2", description);
                    CheckFinite(line.Y2, path, "y2", description);
                    break;

                case ScenePath scenePath:
                    foreach (var command in scenePath.Data.Commands)
                    {
                        CheckFinite(command.X, path, "path", description);
                        CheckFinite(command.Y, path, "path", description);
                        CheckFinite(command.X1, path, "path", description);
                        CheckFinite(command.Y1, path, "path", description);
                        CheckFinite(command.X2, path, "path", description);
                        CheckFinite(command.Y2, path, "path", description);
                    }

                    break;

                case SceneText text:
                    CheckFinite(text.X, path, "x", description);
                    CheckFinite(text.Y, path, "y", description);
                    CheckFinite(text.Rotation, path, "rotation", description);
                    break;
            }
        }
    }

    private static void CheckFinite(double value, string path, string name, string description)
    {
        if (!double.IsFinite(value))
            FuzzAssert.Fail($"The {name} of {path} in the {description} chart is {value.ToString(CultureInfo.InvariantCulture)}");
    }

    private static (string Title, List<Row> Rows) ReadRows(string text)
    {
        var lines = text.Split('\n');
        var rows = new List<Row>();
        for (var i = 1; i < lines.Length && rows.Count < MaxRows; i++)
        {
            rows.Add(new Row(rows.Count, [.. lines[i].Split(',').Select(ParseField)]));
        }

        return (lines[0], rows);
    }

    private static object? ParseField(string field)
    {
        if (field.Length == 0)
            return null;

        if (field[0] is '@' && long.TryParse(field.AsSpan(1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var days) && days is >= -730_000 and <= 2_900_000)
            return TimeOrigin.AddDays(days);

        if (field[0] is '~' or '%' && double.TryParse(field.AsSpan(1), NumberStyles.Float, CultureInfo.InvariantCulture, out var milliseconds) && Math.Abs(milliseconds) < TimeSpan.MaxValue.TotalMilliseconds)
        {
            var duration = TimeSpan.FromTicks((long)(milliseconds * TimeSpan.TicksPerMillisecond));
            return field[0] is '~' ? duration : TimeOnly.FromTimeSpan(TimeSpan.FromTicks(Math.Abs(duration.Ticks) % TimeSpan.TicksPerDay));
        }

        // '$' and '^' select the other number types: a decimal floating-point (System.Decimal on .NET 10) and a 16-bit float
#if NET11_0_OR_GREATER
        if (field[0] is '$' && System.Numerics.Decimal64.TryParse(field.AsSpan(1), NumberStyles.Float, CultureInfo.InvariantCulture, out var decimal64))
            return decimal64;

        if (field[0] is '^' && System.Numerics.BFloat16.TryParse(field.AsSpan(1), NumberStyles.Float, CultureInfo.InvariantCulture, out var bfloat16))
            return bfloat16;
#else
        if (field[0] is '$' && decimal.TryParse(field.AsSpan(1), NumberStyles.Float, CultureInfo.InvariantCulture, out var decimalValue))
            return decimalValue;

        if (field[0] is '^' && Half.TryParse(field.AsSpan(1), NumberStyles.Float, CultureInfo.InvariantCulture, out var half))
            return half;
#endif

        if (double.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            return number;

        return field;
    }

    private static bool HasUnpairedSurrogate(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }
            else if (char.IsSurrogate(text[i]))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPlotSeeds()
    {
        const string Categories = "Sales\na,10,x,1,lbl\nb,20,y,2,lbl\nc,-5,x,1,lbl\nd,15.5,y,2,total\n";
        const string Numbers = "Numbers\n1,2,3,4,5\n2,4,1,3,6\n3,1,2,5,4\n4,8,6,2,3\n5,3,9,7,2\n6,5,4,4,8\n";
        const string Times = "Times\n@0,1,a,1\n@31,3,b,2\n@59,2,a,1\n@90,5,b,2\n@365,4,a,1\n";
        const string Flows = "Flows\na,b,5\na,c,3\nb,d,2\nc,d,4\nd,e,6\n";
        const string Specials = "Specials <&\"'>\nNaN,1,a,1\nInfinity,-Infinity,b,2\n1e308,-1e308,c,3\n5e-324,-0,d,4\n,,,\n\u00E9,\U0001F600,\uD800,\n";
        string[] texts = [Categories, Numbers, Times, Flows, Specials];
        for (var kind = 0; kind < PlotKinds.Length; kind++)
        {
            var text = PlotKinds[kind] is PlotKind.Sankey or PlotKind.Chord or PlotKind.Network ? Flows : texts[kind % texts.Length];
            yield return FuzzSeed.FromText(PlotKinds[kind].ToString(), [(byte)kind, 0, 0, 0], text);
            yield return FuzzSeed.FromText(PlotKinds[kind] + "-numbers", [(byte)kind, 0, 1, 0x11], Numbers);
        }

        // Scales, polar coordinates, transforms, facets and options
        yield return FuzzSeed.FromText("bar-log", [(byte)PlotKind.Bar, 2 << 3, 0, 0], Categories);
        yield return FuzzSeed.FromText("bar-stacked", [(byte)PlotKind.Bar, 0, 0x81, 0], Categories);
        yield return FuzzSeed.FromText("bar-histogram", [(byte)PlotKind.Bar, 0, 0x40, 0], Numbers);
        yield return FuzzSeed.FromText("bar-polar", [(byte)PlotKind.Bar, 0x40, 0, 0], Categories);
        yield return FuzzSeed.FromText("line-symlog", [(byte)PlotKind.Line, 3 | (4 << 3), 4, 0], Numbers);
        yield return FuzzSeed.FromText("line-time", [(byte)PlotKind.Line, 7, 1, 0], Times);
        yield return FuzzSeed.FromText("dot-specials", [(byte)PlotKind.Dot, 1 | (5 << 3), 0x1E, 0x23], Specials);
        yield return FuzzSeed.FromText("area-faceted", [(byte)PlotKind.Area, 0, 0x85, 0x45], Numbers);
        yield return FuzzSeed.FromText("layers-dark", [(byte)PlotKind.Layers, 0, 0x29, 0], Numbers);
        yield return FuzzSeed.FromText("arc-gauge", [(byte)PlotKind.Arc, 0xC0, 0, 0], Categories);
        yield return FuzzSeed.FromText("dot-number-types", [(byte)PlotKind.Dot, 0, 0, 0], "Number types\n$1.50,^2,a,1\n$-3.25,^0.5,b,2\n$NaN,^NaN,a,1\n$1E+300,^-Infinity,b,2\n");
        yield return FuzzSeed.FromText("bar-number-types", [(byte)PlotKind.Bar, 0, 0, 0], "Number types\na,$10.5\nb,$20\nc,^-5\n");
        yield return FuzzSeed.FromText("line-durations", [(byte)PlotKind.Line, 0, 0, 0], "Durations\n~60000,~1500\n~120000,~90000\n~600000,~250\n");
        yield return FuzzSeed.FromText("dot-times-of-day", [(byte)PlotKind.Dot, 0, 0, 0], "Times\n%21600000,1\n%43200000,2\n%64800000,3\n");
        yield return FuzzSeed.FromText("tiny", [(byte)PlotKind.Bar, 6 | (1 << 3), 0x3F, 0x22], Categories);
        yield return FuzzSeed.FromText("empty", [(byte)PlotKind.Line, 0, 0, 0], "");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetOptionsSeeds()
    {
        const string Places = "Places\n2.35,48.85,Paris,1,2\n-74,40.7,New York,2,5\n139.7,35.7,Tokyo,3,8\n151.2,-33.9,Sydney,1,3\n";
        const string FarPlaces = "Places\n2.35,48.85,Paris,1,2\n-1e308,40.7,New York,2,5\n5e307,35.7,Tokyo,3,8\n1e80,-33.9,Sydney,1,3\n";
        const string Numbers = "Numbers\n0,2.5,x,5,1\n1,2,x,3,2\n1,4,y,3,2\n2,1,x,2,3\n4,8,y,2,4\n4,3,y,9,5\n";
        const string FarNumbers = "Numbers\n2,2.5,x,5,1\n-3e305,2,x,3,2\n-1e305,4,y,3,2\n-1e80,1,x,2,3\n";
        for (var kind = 0; kind < PlotKinds.Length; kind++)
        {
            yield return FuzzSeed.FromText(PlotKinds[kind] + "-map", [(byte)kind, 0, 2, (byte)(4 | ((kind & 3) << 3))], Places);
            yield return FuzzSeed.FromText(PlotKinds[kind] + "-map-out-of-range", [(byte)kind, 0, 2, (byte)(4 | ((kind & 3) << 3))], FarPlaces);
            yield return FuzzSeed.FromText(PlotKinds[kind] + "-transposed", [(byte)kind, 0, 1, 1 << 5], Numbers);
            yield return FuzzSeed.FromText(PlotKinds[kind] + "-out-of-domain", [(byte)kind, 0, 8, 6 | (3 << 5)], FarNumbers);
            yield return FuzzSeed.FromText(PlotKinds[kind] + "-transposed-out-of-domain", [(byte)kind, 0, 8, 3 << 5], FarNumbers);
        }

        byte[] kinds = [(byte)PlotKind.Bar, (byte)PlotKind.Line, (byte)PlotKind.Area, (byte)PlotKind.Dot];
        for (var transform = 1; transform <= 10; transform++)
        {
            var name = "transform-" + transform.ToString(CultureInfo.InvariantCulture);
            yield return FuzzSeed.FromText(name, [kinds[transform & 3], (byte)transform, 2, 6], Numbers);
            yield return FuzzSeed.FromText(name + "-stacked", [kinds[transform % 3], (byte)(transform | (4 << 4)), 2, 6], Numbers);
        }

        yield return FuzzSeed.FromText("cumulative-histogram", [(byte)PlotKind.Bar, 3 | (7 << 4), 4, 6], Numbers);
        yield return FuzzSeed.FromText("log-ticks", [(byte)PlotKind.Dot, 0, 0, 6 | (2 << 5)], Numbers);
        yield return FuzzSeed.FromText("log-bound", [(byte)PlotKind.Bar, 4, 2, 6 | (4 << 5)], Numbers);
        yield return FuzzSeed.FromText("one-bound", [(byte)PlotKind.Line, 0, 8, 6 | (3 << 5)], Numbers);
        yield return FuzzSeed.FromText("time-zone", [(byte)PlotKind.Line, 0, 8, 6 | (5 << 5)], "Times\n@0,1\n@1,2\n@2,5\n");
        yield return FuzzSeed.FromText("time-zone-repeated-hour", [(byte)PlotKind.Line, 0, 8, 6 | (5 << 5)], "Times\n@273.8,1\n@274.4,2\n");
        yield return FuzzSeed.FromText("histogram-of-dates", [(byte)PlotKind.Bar, 2, 0, 6], "Times\n@0,1\n@1,2\n@2,5\n@30,1\n@400,1\n");
        yield return FuzzSeed.FromText("histogram-of-durations", [(byte)PlotKind.Bar, 1, 0, 6], "Durations\n~1000,1\n~60000,2\n~65000,5\n~3600000,1\n");
        yield return FuzzSeed.FromText("polar-transposed", [(byte)PlotKind.Bar, 4, 2, 3], Numbers);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPropertiesSeeds()
    {
        for (byte property = 0; property < 10; property++)
        {
            for (byte options = 0; options < 16; options++)
            {
                yield return (string.Create(CultureInfo.InvariantCulture, $"property-{property}-{options}"), [property, options, 1, 200, 35, 90, 7, 7, 18, 250, 66, 129, 255, 44]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetHierarchySeeds()
    {
        const string Paths = "Files\nsrc/app/main.cs,120\nsrc/app/util.cs,40\nsrc/lib/a.cs,60\ndocs/readme.md,10\ndocs/,5\ntests/t.cs,0\n";
        const string Ids = "Org\nceo,10,\ncto,5,ceo\ncfo,4,ceo\ndev,3,cto\nops,2,cto\nacc,1,cfo\n";
        const string Specials = "Specials\na/b,NaN\na/c,Infinity\na/c,1e-300\nb,-1\nc/d/e/f/g,1e308\nc/d/e/f/h,1e308\n\u00E9/\uD800,1\n<&>/\",2\n";
        for (var selector = 0; selector < 4; selector++)
        {
            yield return FuzzSeed.FromText("paths-" + selector.ToString(CultureInfo.InvariantCulture), [(byte)selector, 0, 0], Paths);
            yield return FuzzSeed.FromText("ids-" + selector.ToString(CultureInfo.InvariantCulture), [(byte)(0x10 | selector), 0x40, 0x11], Ids);
            yield return FuzzSeed.FromText("specials-" + selector.ToString(CultureInfo.InvariantCulture), [(byte)(selector | 4), 0xC8, 0x23], Specials);
            yield return FuzzSeed.FromText("polar-" + selector.ToString(CultureInfo.InvariantCulture), [(byte)(0x40 | selector), 0, 0], Paths);

            // The root of the chart is a node of a larger tree
            yield return FuzzSeed.FromText("paths-subtree-" + selector.ToString(CultureInfo.InvariantCulture), [(byte)selector, 1, 0], Paths);
            yield return FuzzSeed.FromText("paths-nested-subtree-" + selector.ToString(CultureInfo.InvariantCulture), [(byte)(0x40 | selector), 2, 0], Paths);
            yield return FuzzSeed.FromText("ids-subtree-" + selector.ToString(CultureInfo.InvariantCulture), [(byte)(0x14 | selector), 0x42, 0x11], Ids);
            yield return FuzzSeed.FromText("specials-subtree-" + selector.ToString(CultureInfo.InvariantCulture), [(byte)selector, 0xCD, 0x23], Specials);
        }

        yield return FuzzSeed.FromText("treemap-binary", [0x81, 0, 0], Paths);
        yield return FuzzSeed.FromText("treemap-slice-dice", [0x8D, 0, 0], Paths);
        yield return FuzzSeed.FromText("paths-too-deep", [2, 0, 0], "Deep\n" + string.Join('/', Enumerable.Repeat("a", 1001)) + ",1\n");
        yield return FuzzSeed.FromText("ids-cycle", [0x11, 0, 0], "Cycle\na,1,b\nb,1,a\n");
        yield return FuzzSeed.FromText("empty", [1, 0, 0], "");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTransformsSeeds()
    {
        yield return CreateSeed("regression-unix-seconds", 2 << 3, 1_000_000_000, [0, 1, 4]);
        yield return CreateSeed("regression-unix-milliseconds", 8, 1_767_225_600_000 % (1L << 40), [1, 5, 2, 8, 200]);
        yield return CreateSeed("regression-constant", 0, 12, [1, 5, 2]);
        yield return CreateSeed("window-middle", 1, int.MaxValue, [1, 2, 3]);
        yield return CreateSeed("window-end", 11, int.MaxValue - 7, [1, 2, 3]);
        yield return CreateSeed("window-start", 21, int.MaxValue - 7, [1, 2, 3]);
        yield return CreateSeed("times", 2, new DateTime(2026, 1, 1, 12, 0, 1, DateTimeKind.Utc).Ticks, [0, 1, 1, 250]);
        yield return CreateSeed("times-band", 12, new DateTime(2026, 1, 1, 12, 0, 1, DateTimeKind.Utc).Ticks + 1_234_561, [0, 1, 1, 250]);
        yield return CreateSeed("bin-large", 3, BitConverter.DoubleToInt64Bits(1e16), []);
        yield return CreateSeed("bin-small", 3, BitConverter.DoubleToInt64Bits(-5), []);
        yield return CreateSeed("bin-huge", 3, BitConverter.DoubleToInt64Bits(-1e300), []);
        yield return CreateSeed("log-smallest-base", 4, 0, [1, 10]);
        yield return CreateSeed("log-base-close-to-one", 4, 450_359, [1, 10]);
        yield return CreateSeed("log-base", 14, BitConverter.DoubleToInt64Bits(1e-10), [1, 10]);
        yield return CreateSeed("log-huge-base", 14, BitConverter.DoubleToInt64Bits(1e308), [1, 10]);

        static (string Name, byte[] Data) CreateSeed(string name, byte flags, long bits, byte[] values)
        {
            var bytes = new byte[9];
            bytes[0] = flags;
            System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(1), bits);
            return (name, (byte[])[.. bytes, .. values]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetGeoJsonSeeds()
    {
        string[] documents =
        [
            """{"type":"FeatureCollection","features":[{"type":"Feature","id":"a","properties":{"value":1},"geometry":{"type":"Polygon","coordinates":[[[0,0],[10,0],[10,10],[0,10],[0,0]]]}}]}""",
            """{"type":"Feature","properties":{"value":"x"},"geometry":{"type":"MultiPolygon","coordinates":[[[[-180,-90],[180,-90],[180,90],[-180,90],[-180,-90]]],[[[1,1],[2,1],[2,2],[1,1]]]]}}""",
            """{"type":"LineString","coordinates":[[-170,10],[170,10],[0,89.9]]}""",
            """{"type":"MultiPoint","coordinates":[[0,0],[1e308,1],[-0.5,90]]}""",
            """{"type":"GeometryCollection","geometries":[{"type":"Point","coordinates":[2.35,48.85]},{"type":"MultiLineString","coordinates":[[[0,0],[1,1]],[[2,2],[3,3,4]]]}]}""",
            """{"type":"Polygon","coordinates":[[[0,0],[0,0],[0,0]]]}""",
            """{"type":"Polygon","coordinates":[]}""",
            """{"type":"Feature","geometry":null}""",
            """{"type":"FeatureCollection","features":[]}""",
            """{"type":"Unknown"}""",
            """[1,2""",
        ];
        for (var i = 0; i < documents.Length; i++)
        {
            yield return FuzzSeed.FromText("geojson-" + i.ToString(CultureInfo.InvariantCulture), [(byte)(i | 0x20 | ((i & 1) << 4))], documents[i]);
        }

        // The extents that cross the 180th meridian, with each projection, the graticule and the outline
        for (var i = 0; i < 8; i++)
        {
            yield return FuzzSeed.FromText("extent-" + i.ToString(CultureInfo.InvariantCulture), [(byte)(0xCC | (i & 3) | ((i & 4) << 2))], """{"type":"MultiPolygon","coordinates":[[[[177,-19],[180,-19],[180,-16],[177,-16],[177,-19]]],[[[-180,-19],[-178,-19],[-178,-16],[-180,-16],[-180,-19]]],[[[0,0],[10,0],[10,10],[0,0]]]]}""");
        }
    }


    /// <summary>A row of the data: its fields, parsed as numbers, times or categories.</summary>
    private sealed class Row(int index, object?[] fields)
    {
        public int Index { get; } = index;

        public object? this[int field] => field < fields.Length ? fields[field] : null;

        public string? Text(int field) => this[field] switch
        {
            null => null,
            string text => text,
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            var value => value.ToString(),
        };

        public double Number(int field) => this[field] is double value ? value : 0;

        public override string ToString() => Text(0) ?? "";
    }
}
