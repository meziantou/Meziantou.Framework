namespace Meziantou.Framework.SnapshotTesting.Tests;

public sealed class SnapshotTypeTests
{
    [Fact]
    public void Create_NullOrEmpty_ReturnsDefault()
    {
        Assert.Equal(SnapshotType.Default, SnapshotType.Create(null));
        Assert.Equal(SnapshotType.Default, SnapshotType.Create(""));
    }

    [Fact]
    public void Create_KnownType_ReturnsWellKnownInstance()
    {
        Assert.Equal(SnapshotType.Default, SnapshotType.Create("txt"));
        Assert.Equal(SnapshotType.Png, SnapshotType.Create("png"));
        Assert.Equal(SnapshotType.Jpeg, SnapshotType.Create("jpeg"));
        Assert.Equal(SnapshotType.Jpeg, SnapshotType.Create("jpg"));
        Assert.Equal(SnapshotType.Tiff, SnapshotType.Create("tiff"));
        Assert.Equal(SnapshotType.Tiff, SnapshotType.Create("tif"));
        Assert.Equal(SnapshotType.Gif, SnapshotType.Create("gif"));
        Assert.Equal(SnapshotType.Ico, SnapshotType.Create("ico"));
        Assert.Equal(SnapshotType.Avif, SnapshotType.Create("avif"));
        Assert.Equal(SnapshotType.Heic, SnapshotType.Create("heic"));
        Assert.Equal(SnapshotType.JpegXl, SnapshotType.Create("jxl"));
        Assert.Equal(SnapshotType.Jpeg2000, SnapshotType.Create("jp2"));
        Assert.Equal(SnapshotType.JpegXr, SnapshotType.Create("jxr"));
        Assert.Equal(SnapshotType.Pdf, SnapshotType.Create("pdf"));
        Assert.Equal("application/pdf", SnapshotType.Create("PDF").MimeType);
        Assert.Equal("image/jxl", SnapshotType.Create("JXL").MimeType);
    }

    [Fact]
    public void Create_KnownType_IsCaseInsensitive()
    {
        Assert.Equal(SnapshotType.Default, SnapshotType.Create("TXT"));
        Assert.Equal(SnapshotType.Png, SnapshotType.Create("PNG"));
        Assert.Equal(SnapshotType.Jpeg, SnapshotType.Create("JPEG"));
        Assert.Equal(SnapshotType.Jpeg, SnapshotType.Create("JPG"));
        Assert.Equal(SnapshotType.Tiff, SnapshotType.Create("TIFF"));
        Assert.Equal(SnapshotType.Tiff, SnapshotType.Create("TIF"));
        Assert.Equal(SnapshotType.Gif, SnapshotType.Create("GIF"));
        Assert.Equal(SnapshotType.Ico, SnapshotType.Create("ICO"));
    }

    [Fact]
    public void Create_WithLeadingDot_StripsIt()
    {
        Assert.Equal(SnapshotType.Default, SnapshotType.Create(".txt"));
        Assert.Equal(SnapshotType.Png, SnapshotType.Create(".png"));
        Assert.Equal(SnapshotType.Jpeg, SnapshotType.Create(".jpeg"));
        Assert.Equal(SnapshotType.Jpeg, SnapshotType.Create(".jpg"));
        Assert.Equal(SnapshotType.Tiff, SnapshotType.Create(".tiff"));
        Assert.Equal(SnapshotType.Tiff, SnapshotType.Create(".tif"));
        Assert.Equal(SnapshotType.Gif, SnapshotType.Create(".gif"));
        Assert.Equal(SnapshotType.Ico, SnapshotType.Create(".ico"));
    }

    [Fact]
    public void Create_UnknownType_ReturnsNewInstance()
    {
        var result = SnapshotType.Create("json");
        Assert.Equal("json", result.Type);
        Assert.Null(result.MimeType);
        Assert.Null(result.DisplayName);
        Assert.Equal(".json", result.FileExtension);
    }

    [Fact]
    public void Create_UnknownTypeWithLeadingDot_StripsItAndReturnsNewInstance()
    {
        var result = SnapshotType.Create(".json");
        Assert.Equal("json", result.Type);
    }

    [Fact]
    public void Equals_UnknownType_IsCaseInsensitive()
    {
        Assert.Equal(SnapshotType.Create("json"), SnapshotType.Create("JSON"));
        Assert.Equal(SnapshotType.Create("json").GetHashCode(), SnapshotType.Create("JSON").GetHashCode());
        Assert.True(SnapshotType.Create("json") == SnapshotType.Create(".Json"));
    }

    [Fact]
    public void Comparers_Get_FindsAComparerRegisteredWithADifferentCase()
    {
        var comparers = new SnapshotComparerCollection();
        var comparer = TextSnapshotComparer.Instance;
        comparers.Set(SnapshotType.Create("JSON"), comparer);

        Assert.Same(comparer, comparers.Get(SnapshotType.Create("json")));
    }

    [Fact]
    public void Create_WithMetadata_SetsAllProperties()
    {
        var result = SnapshotType.Create("json", "application/json", "JSON");
        Assert.Equal("json", result.Type);
        Assert.Equal("application/json", result.MimeType);
        Assert.Equal("JSON", result.DisplayName);
        Assert.Equal(".json", result.FileExtension);
    }
}
