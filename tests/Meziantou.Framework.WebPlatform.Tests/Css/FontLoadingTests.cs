extern alias MeziantouFramework;

using System.Diagnostics;
using MeziantouFramework::Meziantou.Framework.Diagnostics;
using Meziantou.Framework.WebPlatform.Css.Om;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Rendering;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Css;

/// <summary>The CSS Font Loading API (https://drafts.csswg.org/css-font-loading/): FontFace and document.fonts.</summary>
public sealed class FontLoadingTests : IDisposable
{
    private static readonly byte[] FontData = TestFonts.Ahem;

    private readonly BrowsingContextScope _contexts = new();
    private readonly List<DocumentRequest> _requests = [];

    public void Dispose() => _contexts.Dispose();

    private Document Load(string html)
    {
        var context = _contexts.Create(new BrowsingContextOptions { DocumentLoader = new FontLoader(this) });
        var document = context.Navigate("https://example.com/", _ => html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    /// <summary>Loads a document that is rendered (it has a rendering backend): the layout requests the font faces it needs.</summary>
    private Document LoadRendered(string html)
    {
        var context = _contexts.Create(new BrowsingContextOptions { DocumentLoader = new FontLoader(this), RenderingBackend = new NullBackend() });
        var document = context.Navigate("https://example.com/", _ => html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    private sealed class FontLoader(FontLoadingTests tests) : DocumentLoader
    {
        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            tests._requests.Add(request);

            // The fonts named slow*.woff are loaded when the test completes SlowFont
            if (request.Url.Contains("/slow", StringComparison.Ordinal))
                return new ValueTask<DocumentResource?>(tests.SlowFont.Task);

            return ValueTask.FromResult<DocumentResource?>(request.Url.EndsWith(".woff", StringComparison.Ordinal) ? new DocumentResource(FontData) : null);
        }
    }

    private TaskCompletionSource<DocumentResource?> SlowFont { get; } = new();

    /// <summary>A rendering backend without services: the documents of its browsing contexts are rendered.</summary>
    private sealed class NullBackend : RenderingBackend
    {
        internal override RenderingSurface? CreateSurface(int width, int height, RenderingSurfaceOptions options) => null;

        internal override RenderingImageDecoder? CreateImageDecoder(ReadOnlyMemory<byte> data, string? mimeType) => null;
    }

    [Fact]
    public void Fonts_ContainsTheCssConnectedFontFaces()
    {
        var document = Load("<style>@font-face { font-family: 'A'; src: url(a.woff); font-stretch: condensed } @media print { @font-face { font-family: B; src: url(b.woff) } }</style>");
        var faces = document.Fonts.ToList();
        Assert.Equal(["A", "B"], faces.Select(face => face.Family));
        Assert.Equal("condensed", faces[0].Stretch);

        // The CSS-connected font faces cannot be deleted (adding a font face of the set does nothing)
        Assert.Same(document.Fonts, document.Fonts.Add(faces[0]));
        Assert.False(document.Fonts.Delete(faces[0]));
        Assert.Equal(2, document.Fonts.Count);

        // The descriptors of the rule are reflected in both directions
        faces[0].Weight = "bold";
        Assert.Equal("bold", ((CssFontFaceRule)document.StyleSheets[0].CssRules[0]).Style.GetPropertyValue("font-weight"));

        // A removed rule is no longer CSS-connected
        document.QuerySelector("style")!.Remove();
        Assert.Empty(document.Fonts);
        Assert.Equal("A", faces[0].Family);
        Assert.Equal("bold", faces[0].Weight);
        Assert.True(document.Fonts.Add(faces[0]).Has(faces[0]));
    }

    [Fact]
    public async Task FontFace_Load_FetchesTheSources()
    {
        var document = Load("");
        var face = new FontFace("A", "local(Unknown), url(missing.ttf), url(font.woff) format(woff)", new FontFaceDescriptors { Weight = "700" });
        document.Fonts.Add(face);
        Assert.Equal(FontFaceLoadStatus.Unloaded, face.Status);

        var task = face.Load();
        Assert.Equal(FontFaceLoadStatus.Loading, face.Status);
        Assert.Equal(FontFaceSetLoadStatus.Loading, document.Fonts.Status);
        _contexts.EventLoop.RunUntilIdle();

        Assert.Equal(FontFaceLoadStatus.Loaded, face.Status);
        Assert.True(task.IsCompletedSuccessfully);
        Assert.Same(face, await task);
        Assert.Equal(FontFaceSetLoadStatus.Loaded, document.Fonts.Status);
        Assert.Equal(["https://example.com/missing.ttf", "https://example.com/font.woff"], _requests.Where(r => r.Destination == RequestDestination.Font).Select(r => r.Url));
    }

    [Fact]
    public void FontFace_Load_IsTraced()
    {
        using var listener = new ScopedActivityListener(new ScopedActivityListenerOptions
        {
            SourceNames = ["Meziantou.Framework.WebPlatform"],
            SamplingResult = ActivitySamplingResult.AllDataAndRecorded,
        });

        var document = Load("");
        var face = new FontFace("Traced", "url(missing.ttf), url(font.woff) format(woff)");
        var failing = new FontFace("Failing", "url(missing.ttf)");
        document.Fonts.Add(face);
        document.Fonts.Add(failing);
        _ = face.Load();
        _ = failing.Load();
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(FontFaceLoadStatus.Loaded, face.Status);

        // The load tries the sources in order: their fetches and the decoding of the font file are its children
        var load = Assert.Single(listener.Activities, activity => activity.OperationName == "webplatform.font.load" && Equals(activity.GetTagItem("webplatform.font.family"), "Traced"));
        Assert.Equal("opentype", load.GetTagItem("webplatform.font.format"));
        Assert.Equal(ActivityStatusCode.Unset, load.Status);
        Assert.Equal(["https://example.com/missing.ttf", "https://example.com/font.woff"], listener.Activities.Where(activity => activity.OperationName == "webplatform.fetch" && activity.ParentSpanId == load.SpanId).Select(activity => activity.GetTagItem("url.full")));
        var decode = Assert.Single(listener.Activities, activity => activity.OperationName == "webplatform.font.decode" && activity.ParentSpanId == load.SpanId);
        Assert.Equal("opentype", decode.GetTagItem("webplatform.font.format"));
        Assert.Equal(FontData.Length, decode.GetTagItem("webplatform.font.input_length"));

        var failed = Assert.Single(listener.Activities, activity => activity.OperationName == "webplatform.font.load" && Equals(activity.GetTagItem("webplatform.font.family"), "Failing"));
        Assert.Equal(ActivityStatusCode.Error, failed.Status);
        Assert.Equal("NetworkError", failed.GetTagItem("error.type"));
        Assert.Null(Activity.Current);
    }

    [Fact]
    public void FontFile_Load_InvalidData_IsTraced()
    {
        using var listener = new ScopedActivityListener(new ScopedActivityListenerOptions
        {
            SourceNames = ["Meziantou.Framework.WebPlatform"],
            SamplingResult = ActivitySamplingResult.AllDataAndRecorded,
        });

        Assert.Null(Meziantou.Framework.WebPlatform.Css.Fonts.FontFile.Load([0x77, 0x4F, 0x46, 0x32, 0, 0]));

        var decode = Assert.Single(listener.Activities, activity => activity.OperationName == "webplatform.font.decode");
        Assert.Equal(ActivityStatusCode.Error, decode.Status);
        Assert.Equal("invalid_font", decode.GetTagItem("error.type"));
        Assert.Null(decode.GetTagItem("webplatform.font.format"));
    }

    [Fact]
    public void FontFaces_WithTheSameDataShareTheirFontFile()
    {
        var document = Load("<iframe></iframe>");
        var frame = ((HtmlIFrameElement)document.QuerySelector("iframe")!).ContentDocument!;
        FontFace[] faces = [new("A", "url(font.woff)"), new("B", "url(data:font/woff;base64," + Convert.ToBase64String(FontData) + ")"), new("C", "url(font.woff)")];
        foreach (var face in faces)
        {
            (face == faces[^1] ? frame : document).Fonts.Add(face);
            _ = face.Load();
        }

        _contexts.EventLoop.RunUntilIdle();
        Assert.NotNull(faces[0].FontFile);
        foreach (var face in faces)
        {
            Assert.Equal(FontFaceLoadStatus.Loaded, face.Status);
            Assert.Same(faces[0].FontFile, face.FontFile);
        }
    }

    [Fact]
    public void FontFaces_DecodedDataIsLimited()
    {
        var document = Load("");
        var limit = 3 * (FontData.Length + 1);
        document.BrowsingContext!.WebFontFiles.MaxDecodedLength = limit;
        var faces = Create(0);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(3, faces.Count(face => face.Status == FontFaceLoadStatus.Loaded));
        Assert.Equal(7, faces.Count(face => face.Status == FontFaceLoadStatus.Error && face.Loaded.IsFaulted));

        // The data that is already loaded is not counted again
        var same = new FontFace("Same", CreateData(0));
        document.Fonts.Add(same);
        _ = same.Load();
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(FontFaceLoadStatus.Loaded, same.Status);

        // Different data of the same font
        static byte[] CreateData(int index) => [.. FontData, (byte)index];

        List<FontFace> Create(int start)
        {
            var result = new List<FontFace>();
            for (var i = start; i < start + 10; i++)
            {
                var face = new FontFace("F", $"url(data:font/ttf;base64,{Convert.ToBase64String(CreateData(i))})");
                document.Fonts.Add(face);
                _ = face.Load();
                result.Add(face);
            }

            return result;
        }
    }

    [Fact]
    public void FontFiles_NotUsedAreNotCounted()
    {
        var files = new Meziantou.Framework.WebPlatform.Css.Fonts.WebFontFileCache { MaxDecodedLength = 2 * (FontData.Length + 1) };
        for (var i = 0; i < 10; i++)
        {
            Load(i);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void Load(int index) => Assert.NotNull(files.Load([.. FontData, (byte)index]));
    }

    [Fact]
    public void FontFace_Load_FailsWithNetworkError()
    {
        var document = Load("");
        var face = new FontFace("A", "url(missing.ttf)");
        document.Fonts.Add(face);
        var events = new List<string>();
        document.Fonts.AddEventListener("loadingerror", e => events.Add(e.Type + ":" + string.Join(',', ((FontFaceSetLoadEvent)e).FontFaces.Select(f => f.Family))));

        _ = face.Load();
        _contexts.EventLoop.RunUntilIdle();

        Assert.Equal(FontFaceLoadStatus.Error, face.Status);
        Assert.Equal("NetworkError", Assert.IsType<DomException>(face.Loaded.Exception!.InnerException).Name);
        Assert.Equal(["loadingerror:A"], events);
    }

    [Fact]
    public void FontFace_Load_SkipsManySourcesWithoutRecursion()
    {
        // The sources that are not found are skipped in a loop: a long src list does not exhaust the stack
        var document = Load("");
        var face = new FontFace("A", string.Join(", ", Enumerable.Repeat("local(Unknown)", 30_000)) + ", url(font.woff) format(woff)");
        document.Fonts.Add(face);

        _ = face.Load();
        _contexts.EventLoop.RunUntilIdle();

        Assert.Equal(FontFaceLoadStatus.Loaded, face.Status);
        Assert.Equal(["https://example.com/font.woff"], _requests.Where(r => r.Destination == RequestDestination.Font).Select(r => r.Url));
    }

    [Fact]
    public void FontFace_Load_WithoutDocument_SkipsManyInvalidFontsWithoutRecursion()
    {
        // Without document, the data: URLs are loaded at once: the invalid fonts move to the next source in a loop
        var face = new FontFace("A", string.Join(", ", Enumerable.Repeat("url(data:,x)", 30_000)) + ", url(data:font/woff;base64," + Convert.ToBase64String(FontData) + ")");

        _ = face.Load();

        Assert.Equal(FontFaceLoadStatus.Loaded, face.Status);
        Assert.Equal("Ahem", face.FontFile!.Faces[0].FamilyName);
    }

    [Fact]
    public void FontFace_BinaryData()
    {
        var document = Load("");
        var face = new FontFace("A", FontData);
        var invalid = new FontFace("B", new byte[12]);

        // The data is validated by the font reader: a font signature is not enough
        var truncated = new FontFace("C", FontData.AsSpan(0, 1000));
        _contexts.EventLoop.RunUntilIdle();

        Assert.Equal(FontFaceLoadStatus.Loaded, face.Status);
        Assert.Equal("Ahem", face.FontFile!.Faces[0].FamilyName);
        Assert.Equal(FontFaceLoadStatus.Error, invalid.Status);
        Assert.Equal("SyntaxError", Assert.IsType<DomException>(invalid.Loaded.Exception!.InnerException).Name);
        Assert.Equal(FontFaceLoadStatus.Error, truncated.Status);
        Assert.Null(truncated.FontFile);
        Assert.NotNull(document);
    }

    [Theory]
    [InlineData("Ahem", "Ahem")]
    [InlineData("My Font", "My Font")]
    [InlineData("sans-serif", "\"sans-serif\"")]
    [InlineData("a  b", "\"a  b\"")]
    [InlineData("A, B", "\"A, B\"")]
    [InlineData("inherit", "\"inherit\"")]
    public void FontFace_Family(string family, string expected) => Assert.Equal(expected, new FontFace(family, "url(a.woff)").Family);

    [Fact]
    public void FontFace_InvalidDescriptors()
    {
        var face = new FontFace("A", "url(a.woff)", new FontFaceDescriptors { AscentOverride = "-10%" });
        Assert.Equal(FontFaceLoadStatus.Error, face.Status);
        Assert.Equal("", face.AscentOverride);
        Assert.Equal("SyntaxError", Assert.IsType<DomException>(face.Loaded.Exception!.InnerException).Name);

        var valid = new FontFace("A", "url(a.woff)", new FontFaceDescriptors { FeatureSettings = "'liga' 1", Width = "condensed", Stretch = "expanded" });
        Assert.Equal("\"liga\"", valid.FeatureSettings);
        Assert.Equal("condensed", valid.Stretch);
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => valid.Weight = "heavy").Name);

        Assert.Equal(FontFaceLoadStatus.Error, new FontFace("A", "font.woff").Status);
    }

    [Fact]
    public async Task FontFaceSet_LoadAndCheck()
    {
        var document = Load("<style>@font-face { font-family: A; src: url(a.woff) } @font-face { font-family: A; font-weight: bold; src: url(bold.woff) } @font-face { font-family: B; src: url(b.woff); unicode-range: U+0-7F }</style>");
        var faces = document.Fonts.ToList();
        Assert.False(document.Fonts.Check("10px A"));
        Assert.True(document.Fonts.Check("10px B", "一"));
        Assert.True(document.Fonts.Check("10px Unknown"));
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => document.Fonts.Check("inherit")).Name);

        var task = document.Fonts.Load("bold 10px A, B");
        _contexts.EventLoop.RunUntilIdle();

        Assert.True(task.IsCompletedSuccessfully);
        Assert.Equal([faces[1], faces[2]], await task);
        Assert.Equal(FontFaceLoadStatus.Unloaded, faces[0].Status);
        Assert.True(document.Fonts.Check("bold 10px A"));
        Assert.Equal("SyntaxError", Assert.IsType<DomException>(document.Fonts.Load("var(--x) A").Exception!.InnerException).Name);
    }

    [Fact]
    public async Task FontFaceSet_Load_TheFontFaceOfTheLastLayerWins()
    {
        var document = Load("<style>@layer base, override; @layer override { @font-face { font-family: A; src: url(a.woff) } } @layer base { @font-face { font-family: A; src: url(missing.woff2) } } @font-face { font-family: B; src: url(b.woff) } @layer { @font-face { font-family: B; src: url(missing.woff2) } }</style>");
        var faces = document.Fonts.ToList();
        var task = document.Fonts.Load("10px A, B");
        _contexts.EventLoop.RunUntilIdle();

        Assert.True(task.IsCompletedSuccessfully);
        Assert.Equal([faces[0], faces[2]], await task);
        Assert.Equal(FontFaceLoadStatus.Unloaded, faces[1].Status);
    }

    // The font faces of the same descriptors are compared once, and the faces of a family are matched once per style, not for each text
    [Fact(DisableParallelization = true)]
    public void FontFaceSet_Ready_ManyFontFacesAndTexts_InLinearTime()
    {
        const int FaceCount = 3000;
        var rules = string.Concat(Enumerable.Range(0, FaceCount).Select(i => $"@font-face {{ font-family: A; src: url(a{i}.woff) }}"));
        var (faces, isReady) = CpuTimeBudget.Run("Loading the font faces of many texts", TimeSpan.FromSeconds(5), () =>
        {
            var document = Load("<style>" + rules + " p { font-family: A }</style>" + string.Concat(Enumerable.Repeat("<p>Text</p>", 2000)));
            return (document.Fonts.ToList(), document.Fonts.Ready.IsCompletedSuccessfully);
        });

        Assert.Equal(FaceCount, faces.Count);

        // The last font face of the same descriptors wins
        Assert.True(isReady);
        Assert.Equal(FontFaceLoadStatus.Loaded, faces[^1].Status);
        Assert.Equal(FaceCount - 1, faces.Count(face => face.Status == FontFaceLoadStatus.Unloaded));
    }

    [Fact]
    public void FontFaceSet_Ready_LoadsTheFontFacesUsedByTheText()
    {
        var document = Load("<style>@font-face { font-family: A; src: url(a.woff) } @font-face { font-family: B; src: url(b.woff) } p { font-family: A, B }</style><p>Text</p>");
        var faces = document.Fonts.ToList();

        Assert.True(document.Fonts.Ready.IsCompletedSuccessfully);
        Assert.Equal(FontFaceLoadStatus.Loaded, faces[0].Status);
        Assert.Equal(FontFaceLoadStatus.Unloaded, faces[1].Status);
    }

    [Fact]
    public void FontFaceSet_Ready_WaitsForTheFontFacesRequestedByTheLayout()
    {
        // No text uses the font: only the layout knows that the ch unit needs the first available font. As in the browsers,
        // the layout of a rendered document requests it before the load event, which the font face delays
        var document = LoadRendered("<style>@font-face { font-family: A; src: url(slow.woff) } div { font: 20px A; width: 5ch; height: 10px }</style><div id=target></div>");
        var face = Assert.Single(document.Fonts);
        Assert.Equal(DocumentReadyState.Interactive, document.ReadyState);
        Assert.Equal(FontFaceLoadStatus.Loading, face.Status);
        Assert.Equal(FontFaceSetLoadStatus.Loading, document.Fonts.Status);
        var ready = document.Fonts.Ready;
        Assert.False(ready.IsCompleted);

        // The fallback font while the font loads: "0" is 0.5em wide
        Assert.Equal(50, document.GetElementById("target")!.GetBoundingClientRect().Width);

        SlowFont.SetResult(new DocumentResource(FontData));
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(DocumentReadyState.Complete, document.ReadyState);
        Assert.Equal(FontFaceLoadStatus.Loaded, face.Status);
        Assert.Equal(FontFaceSetLoadStatus.Loaded, document.Fonts.Status);
        Assert.True(ready.IsCompletedSuccessfully);

        // The glyphs of Ahem are 1em wide
        Assert.Equal(100, document.GetElementById("target")!.GetBoundingClientRect().Width);
    }

    [Fact]
    public void LocalFont_IsUsedWhileItsLoadIsPending()
    {
        // The text is rendered with the local() font of the next family at once while the first web font loads (WPT
        // css/css-fonts/fallback-url-to-local.html): the glyphs of Ahem are 1em wide
        var context = _contexts.Create(new BrowsingContextOptions { DocumentLoader = new FontLoader(this) });
        var document = context.Navigate("https://example.com/", _ => "<style>@font-face { font-family: A; src: url(slow.woff) } @font-face { font-family: L; src: local(Ahem) } span { font: 20px/1 A, L, monospace }</style><span id=target>00</span>");
        Assert.Equal(40, document.GetElementById("target")!.GetBoundingClientRect().Width);
        Assert.Equal(FontFaceLoadStatus.Loading, document.Fonts.Single(face => face.Family == "L").Status);
    }

    [Fact]
    public void FontFaces_UsedByTheText_DelayTheLoadEvent()
    {
        // As in the browsers, the font faces used by the text are loaded before the load event, which they delay: the load event
        // handlers see the text with its web font (WPT css/CSS2/visudet/line-height-204.html)
        var document = Load("<style>@font-face { font-family: A; src: url(slow.woff) } @font-face { font-family: B; src: url(b.woff) } p { font-family: A }</style><p>Text</p>");
        var faces = document.Fonts.ToList();
        Assert.Equal(DocumentReadyState.Interactive, document.ReadyState);
        Assert.Equal(FontFaceLoadStatus.Loading, faces[0].Status);
        Assert.Equal(FontFaceLoadStatus.Unloaded, faces[1].Status);

        SlowFont.SetResult(new DocumentResource(FontData));
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(DocumentReadyState.Complete, document.ReadyState);
        Assert.Equal(FontFaceLoadStatus.Loaded, faces[0].Status);
        Assert.Equal(FontFaceLoadStatus.Unloaded, faces[1].Status);
        Assert.True(document.Fonts.Ready.IsCompletedSuccessfully);
    }

    [Theory]
    // The block period of optional is 100ms, without swap period
    [InlineData("optional", 90, true)]
    [InlineData("optional", 110, false)]
    // The block and swap periods of fallback are 100ms and 3s
    [InlineData("fallback", 3000, true)]
    [InlineData("fallback", 3200, false)]
    // The swap period of the other values is infinite
    [InlineData("swap", 100_000, true)]
    [InlineData("block", 100_000, true)]
    [InlineData("auto", 100_000, true)]
    public void FontDisplay_AFontLoadedInTheFailurePeriodIsNotUsed(string display, int milliseconds, bool used)
    {
        var clock = new FakeTimeProvider();
        var context = _contexts.Create(new BrowsingContextOptions { DocumentLoader = new FontLoader(this), TimeProvider = clock });
        var document = context.Navigate("https://example.com/", _ => $"<style>@font-face {{ font-family: A; src: url(slow.woff); font-display: {display} }} span {{ font: 20px A, Arial }}</style><span>iiii</span>");
        _contexts.EventLoop.RunUntilIdle();
        var span = document.QuerySelector("span")!;
        var fallbackWidth = span.GetBoundingClientRect().Width;
        Assert.NotEqual(80, fallbackWidth);

        clock.Advance(TimeSpan.FromMilliseconds(milliseconds));
        SlowFont.SetResult(new DocumentResource(FontData));
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(FontFaceLoadStatus.Loaded, document.Fonts.First().Status);
        Assert.Equal(used ? 80 : fallbackWidth, span.GetBoundingClientRect().Width);
    }

    [Fact]
    public void FontFaceSet_Ready_WaitsForTheNextFamilyWhenAFontFaceFails()
    {
        // The first family fails to load: the layout that depends on it requests the font face of the next family before
        // the set is loaded
        var document = LoadRendered("<style>@font-face { font-family: A; src: url(missing.ttf) } @font-face { font-family: B; src: url(slow.woff) } p { font-family: A, B }</style><p>Text</p>");
        var faces = document.Fonts.ToList();
        Assert.Equal(FontFaceLoadStatus.Error, faces[0].Status);
        Assert.Equal(FontFaceLoadStatus.Loading, faces[1].Status);
        Assert.Equal(FontFaceSetLoadStatus.Loading, document.Fonts.Status);
        Assert.False(document.Fonts.Ready.IsCompleted);

        SlowFont.SetResult(new DocumentResource(FontData));
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(FontFaceLoadStatus.Loaded, faces[1].Status);
        Assert.Equal(FontFaceSetLoadStatus.Loaded, document.Fonts.Status);
        Assert.True(document.Fonts.Ready.IsCompletedSuccessfully);
    }

    [Fact]
    public void FontFaceSet_Ready_UpdatesTheLayoutWhenItIsRead()
    {
        var document = LoadRendered("<style>@font-face { font-family: A; src: url(slow.woff) }</style><div id=target style='width: 5ch'></div>");
        var face = Assert.Single(document.Fonts);
        Assert.Equal(FontFaceLoadStatus.Unloaded, face.Status);
        Assert.Equal(FontFaceSetLoadStatus.Loaded, document.Fonts.Status);
        Assert.True(document.Fonts.Ready.IsCompletedSuccessfully);

        // A style change makes the layout need the font: as in Blink, reading the promise updates the layout, and the font
        // face it requests replaces the promise
        ((HtmlElement)document.GetElementById("target")!).Style.SetProperty("font-family", "A");
        var ready = document.Fonts.Ready;
        Assert.Equal(FontFaceLoadStatus.Loading, face.Status);
        Assert.False(ready.IsCompleted);

        SlowFont.SetResult(new DocumentResource(FontData));
        _contexts.EventLoop.RunUntilIdle();
        Assert.True(ready.IsCompletedSuccessfully);
    }

    [Fact]
    public void FontFaceSet_Ready_DoesNotUpdateTheLayoutOfADocumentThatIsNotRendered()
    {
        // Without rendering backend, the layout is computed on demand only: the font faces that no text uses are not loaded,
        // and the set is loaded with the document
        var document = Load("<style>@font-face { font-family: A; src: url(a.woff) } div { font: 20px A; width: 5ch }</style><div id=target></div>");
        var face = Assert.Single(document.Fonts);
        Assert.Null(document.LayoutEngineOrNull);
        Assert.Equal(FontFaceLoadStatus.Unloaded, face.Status);
        Assert.True(document.Fonts.Ready.IsCompletedSuccessfully);
        Assert.Null(document.LayoutEngineOrNull);

        // A rendered document without font face that is not loaded is not laid out either
        document = LoadRendered("<style>@font-face { font-family: A; src: url(a.woff) } p { font-family: A }</style><p>Text</p><div style='width: 5ch'></div>");
        Assert.Equal(FontFaceLoadStatus.Loaded, Assert.Single(document.Fonts).Status);
        Assert.True(document.Fonts.Ready.IsCompletedSuccessfully);
    }
}
