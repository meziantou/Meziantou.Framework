namespace Meziantou.Framework.Diagrams.Tests;

public sealed class PacketDiagramTests
{
    [Fact]
    public void PacketDiagram()
    {
        #region Diagrams_PacketDiagram
        var diagram = new PacketDiagram { Title = "UDP packet" };
        diagram.AddField(16, "Source port");
        diagram.AddField(16, "Destination port");
        diagram.AddField(16, "Length");
        diagram.AddField(16, "Checksum");
        diagram.AddField(64, "Data (variable length)");
        #endregion

        Assert.Equal([0, 16, 32, 48, 64], diagram.Fields.Select(field => field.Start));
        Assert.Equal(127, diagram.Fields[^1].End);
        DiagramAssert.Svg(diagram, "PacketDiagram");
    }

    [Fact]
    public void OptionsAndSplitFields()
    {
        var diagram = new PacketDiagram { BitsPerRow = 16, BitWidth = 24, RowHeight = 40, DescendingBitOrder = true, Theme = DiagramTheme.Dark };
        diagram.AddField(4, "Version");
        diagram.AddField(20, "Field across two rows");
        diagram.AddField(1, "F");
        DiagramAssert.Svg(diagram);
    }

    [Fact]
    public void WithoutBits()
    {
        var diagram = new PacketDiagram { ShowBits = false };
        diagram.AddField(8, "Type");
        diagram.AddField(8, "Code");
        DiagramAssert.Svg(diagram);
    }

    [Fact]
    public void FieldsAreValid()
    {
        Assert.Throws<ArgumentOutOfRangeException>("bits", () => new PacketDiagram().AddField(0, "x"));
        Assert.Throws<ArgumentOutOfRangeException>("end", () => new PacketField(4, 3, "x"));
        Assert.Throws<ArgumentOutOfRangeException>("start", () => new PacketField(-1, 3, "x"));
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new PacketDiagram { BitsPerRow = 0 });
    }

    [Fact]
    public void FieldAfterTheLastBitIsRejected()
    {
        var diagram = new PacketDiagram();
        diagram.Fields.Add(new PacketField(0, int.MaxValue, "a"));
        Assert.Throws<ArgumentOutOfRangeException>("bits", () => diagram.AddField(8, "b"));
        Assert.Single(diagram.Fields);
        Assert.Throws<InvalidOperationException>(() => diagram.ToSvg());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(1024)]
    public void FieldAtTheLastPossibleBitIsNotDrawn(int bitsPerRow)
    {
        var diagram = new PacketDiagram { BitsPerRow = bitsPerRow };
        diagram.Fields.Add(new PacketField(int.MaxValue, int.MaxValue, "a"));
        var exception = Assert.Throws<InvalidOperationException>(() => diagram.CreateScene());
        Assert.Contains($"{(int.MaxValue / bitsPerRow) + 1L} rows", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LabelsWiderThanTheirFieldAreInTheScene()
    {
        // The first field is narrow, and its label is centered in it
        var diagram = new PacketDiagram();
        diagram.AddField(1, "A long label for a single bit");
        diagram.AddField(30, "b");
        diagram.AddField(1, "Another long label for a single bit");
        var scene = new SceneInspector(diagram.CreateScene());

        Assert.Null(scene.FindElementOutsideOfScene());
        var fields = scene.Shapes.Where(shape => shape.HasClass("packet-block")).ToList();
        Assert.HasCount(3, fields);
        foreach (var text in scene.Texts.Where(text => text.Text.Any(char.IsLetter)))
        {
            Assert.Contains(fields, field => text.Bounds.Y >= field.Bounds.Y && text.Bounds.Bottom <= field.Bounds.Bottom);
        }
    }
}
