namespace Meziantou.Framework.Charts.Tests;

public sealed class HierarchyChartTests
{
    [Fact]
    public void PackedCircles()
    {
        #region Charts_PackedCircles
        FileEntry[] files =
        [
            new("src/app/main.cs", 120), new("src/app/view.cs", 80), new("src/app/model.cs", 60),
            new("src/core/parser.cs", 140), new("src/core/lexer.cs", 90), new("src/core/ast.cs", 45),
            new("tests/app.tests.cs", 70), new("tests/core.tests.cs", 85),
            new("docs/readme.md", 40), new("docs/guide.md", 55),
        ];

        var root = Hierarchy.FromPaths(files, file => file.Path, value: file => file.Size).SortByValue();
        var plot = new Plot { Title = "Size of the files", Width = 480, Height = 520 };
        plot.Add(new PackMark<FileEntry?>(root));
        #endregion

        ChartAssert.Svg(plot, "PackedCircles");
    }

    [Fact]
    public void Treemap()
    {
        #region Charts_Treemap
        var root = Hierarchy.FromPaths(SampleData.Files, file => file.Path, value: file => file.Size).SortByValue();
        var plot = new Plot { Title = "Size of the files" };
        plot.Add(new TreemapMark<FileEntry?>(root) { PaddingTop = 18, PaddingOuter = 2, PaddingInner = 2 });
        plot.Legend.Visible = false;
        #endregion

        ChartAssert.Svg(plot, "Treemap");
    }

    [Fact]
    public void Treemap_DataAttributes()
    {
        var root = Hierarchy.FromPaths(SampleData.Files, file => file.Path, value: file => file.Size).SortByValue();
        var plot = new Plot();
        plot.Add(new TreemapMark<FileEntry?>(root) { DataAttributes = node => [new("depth", node.Depth), new("path", node.Data?.Path)] });

        var files = SampleData.Files.Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
        var leaves = ChartAssert.DataAttributes(plot.ToSvg()).Where(item => item.Attributes.Contains(";path=", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(leaves);
        Assert.All(leaves, leaf => files.Contains(leaf.Attributes.Split(';')[1]["path=".Length..]));
    }

    [Fact]
    public void Treemap_ValueFormat()
    {
        var root = Hierarchy.FromPaths([("a/b", 1234567.891), ("a/c", 1000000.0)], row => row.Item1, value: row => row.Item2).SortByValue();
        var plot = new Plot { Width = 400, Height = 300 };
        plot.Add(new TreemapMark<(string, double)>(root) { ValueFormat = value => value.ToString("N3", System.Globalization.CultureInfo.InvariantCulture) });
        var svg = plot.ToSvg();
        Assert.Contains(">1,234,567.891<", svg, StringComparison.Ordinal);
        Assert.Contains(">1,000,000.000<", svg, StringComparison.Ordinal);

        plot.Marks.Clear();
        plot.Add(new TreemapMark<(string, double)>(root));
        Assert.DoesNotContain("1,234,567.891", plot.ToSvg(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(TreemapTiling.Binary)]
    [InlineData(TreemapTiling.Slice)]
    [InlineData(TreemapTiling.Dice)]
    [InlineData(TreemapTiling.SliceDice)]
    public void TreemapTilings(TreemapTiling tiling)
    {
        var root = Hierarchy.FromPaths(SampleData.Files, file => file.Path, value: file => file.Size).SortByValue();
        var plot = new Plot { Width = 400, Height = 300 };
        plot.Add(new TreemapMark<FileEntry?>(root) { Tiling = tiling, ShowValues = false, Fill = node => node.Depth });
        Snapshot(plot, tiling.ToString());
    }

    [Fact]
    public void Sunburst()
    {
        #region Charts_Sunburst
        var root = Hierarchy.FromPaths(SampleData.Files, file => file.Path, value: file => file.Size).SortByValue();
        var plot = new Plot
        {
            Title = "Size of the files",
            Width = 480,
            Height = 480,
            Coordinates = new PolarCoordinates { InnerRadius = 0.2 },
        };
        plot.Add(new PartitionMark<FileEntry?>(root));
        #endregion

        ChartAssert.Svg(plot, "Sunburst");
    }

    [Fact]
    public void Icicle()
    {
        #region Charts_Icicle
        var root = Hierarchy.FromPaths(SampleData.Files, file => file.Path, value: file => file.Size).SortByValue();
        var plot = new Plot { Title = "Size of the files", Coordinates = new CartesianCoordinates { Transposed = true } };
        plot.Add(new PartitionMark<FileEntry?>(root) { ShowRoot = true, Label = node => node.Depth is 0 ? "all" : node.Name });
        plot.Legend.Visible = false;
        #endregion

        ChartAssert.Svg(plot, "Icicle");
    }

    [Fact]
    public void VerticalIcicleWithSingleColor()
    {
        var root = Hierarchy.FromPaths(SampleData.Files, file => file.Path, value: file => file.Size);
        var plot = new Plot { Height = 300 };
        plot.Add(new PartitionMark<FileEntry?>(root) { FillColor = "steelblue", Title = node => node.Path });
        ChartAssert.Svg(plot);
    }

    [Fact]
    public void HierarchyFromObjects()
    {
        #region Charts_HierarchyFromTree
        var tree = new Department("Company", 0,
        [
            new("Engineering", 0, [new("Platform", 12, []), new("Product", 18, []), new("Data", 7, [])]),
            new("Sales", 0, [new("Europe", 9, []), new("Americas", 11, [])]),
            new("Support", 6, []),
        ]);

        var root = Hierarchy.FromTree(tree, children: department => department.Teams, name: department => department.Name, value: department => department.People);
        Assert.Equal(63, root.Value);

        var plot = new Plot { Title = "People by team", Width = 400, Height = 440 };
        plot.Add(new PackMark<Department>(root) { Padding = 4 });
        #endregion

        ChartAssert.Svg(plot);
    }

    [Fact]
    public void TreeDiagram()
    {
        #region Charts_TreeDiagram
        var root = Hierarchy.FromPaths(SampleData.Files, file => file.Path);
        var plot = new Plot { Title = "Files of the repository", Height = 420, Coordinates = new CartesianCoordinates { Transposed = true } };
        plot.Add(new TreeMark<FileEntry?>(root) { Label = node => node.Depth is 0 ? "repository" : node.Name });
        plot.Legend.Visible = false;
        #endregion

        ChartAssert.Svg(plot, "TreeDiagram");
    }

    [Fact]
    public void RadialDendrogram()
    {
        #region Charts_RadialDendrogram
        var root = Hierarchy.FromPaths(SampleData.Files, file => file.Path);
        var plot = new Plot { Title = "Files of the repository", Width = 520, Height = 520, Coordinates = new PolarCoordinates() };
        plot.Add(new TreeMark<FileEntry?>(root) { Layout = TreeLayoutKind.Cluster });
        plot.Legend.Visible = false;
        #endregion

        ChartAssert.Svg(plot, "RadialDendrogram");
    }

    [Fact]
    public void VerticalTree()
    {
        var root = Hierarchy.FromTree(new Department("CEO", 1, [new("CTO", 1, [new("Platform", 1, []), new("Data", 1, [])]), new("CFO", 1, [new("Accounting", 1, [])]), new("COO", 1, [])]), department => department.Teams, department => department.Name);
        var plot = new Plot { Height = 300, Theme = ChartTheme.Dark };
        plot.Add(new TreeMark<Department>(root) { NodeRadius = 5, Fill = node => node.Depth });
        plot.Add(new TreeMark<Department>(root) { Layout = TreeLayoutKind.Cluster, Label = _ => null, NodeRadius = 2, Opacity = 0.3 });
        ChartAssert.Svg(plot);
    }

    [Fact]
    public void PackWithCustomLabelsAndColors()
    {
        var root = Hierarchy.FromPaths(SampleData.Files, file => file.Path, value: file => file.Size).SortByValue();
        var plot = new Plot { Width = 360, Height = 360, Theme = ChartTheme.Dark };
        plot.Add(new PackMark<FileEntry?>(root) { Padding = 1, Fill = node => node.Value, Label = node => node.IsLeaf ? node.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : null });
        plot.ColorScale = new SequentialColorScale { Scheme = ColorScheme.Magma };
        ChartAssert.Svg(plot);
    }

    [Theory]
    [InlineData("tree")]
    [InlineData("cluster")]
    [InlineData("partition")]
    [InlineData("partition-root")]
    [InlineData("treemap")]
    [InlineData("pack")]
    public void NodeOfALargerTree(string kind)
    {
        // The subtree of a node is drawn as the same tree built alone, in every kind of coordinates
        var department = new Department("Engineering", 2, [new("Platform", 3, [new("Cloud", 5, []), new("Tools", 4, [])]), new("Product", 18, []), new("Data", 7, [new("Science", 6, [])])]);
        var company = new Department("Company", 0, [new("Sales", 9, []), new("Research", 0, [new("Design", 3, []), department])]);
        var subtree = CreateTree(company).Children[1].Children[1];
        var alone = CreateTree(department);
        Assert.Equal(2, subtree.Depth);

        foreach (var coordinates in new Coordinates?[] { null, new CartesianCoordinates { Transposed = true }, new PolarCoordinates() })
        {
            Assert.Equal(CreatePlot(alone, coordinates).ToSvg(), CreatePlot(subtree, coordinates).ToSvg());
        }

        // The shapes: a node each, apart from the root of a treemap and of a partition
        var shapes = GetNodeShapes(CreatePlot(subtree, coordinates: null));
        Assert.HasCount(kind is "partition" or "treemap" ? 6 : 7, shapes);

        static HierarchyNode<Department> CreateTree(Department root) => Hierarchy.FromTree(root, node => node.Teams, node => node.Name, node => node.People);

        static List<SceneElement> GetNodeShapes(Plot plot) => [.. plot.CreateScene().Root.Children.OfType<SceneGroup>().Single(group => group.CssClass is "marks").Children.OfType<SceneGroup>().SelectMany(group => group.Children).Where(element => element is SceneRectangle or SceneCircle)];

        Plot CreatePlot(HierarchyNode<Department> root, Coordinates? coordinates)
        {
            HierarchyMark<Department> mark = kind switch
            {
                "tree" => new TreeMark<Department>(root),
                "cluster" => new TreeMark<Department>(root) { Layout = TreeLayoutKind.Cluster },
                "partition" => new PartitionMark<Department>(root),
                "partition-root" => new PartitionMark<Department>(root) { ShowRoot = true },
                "treemap" => new TreemapMark<Department>(root),
                _ => new PackMark<Department>(root),
            };

            // The default colors and tooltips come from the whole tree
            mark.FillColor = "#4269d0";
            mark.Title = node => node.Name;
            var plot = new Plot { Coordinates = coordinates };
            plot.Add(mark);
            return plot;
        }
    }

    private static void Snapshot(Plot plot, string name, [System.Runtime.CompilerServices.CallerFilePath] string? filePath = null, [System.Runtime.CompilerServices.CallerMemberName] string? memberName = null)
        => ChartAssert.Svg(plot, documentationImage: null, filePath, -1, memberName + "_" + name);
}
