using System.Globalization;
using System.Text;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Tests.Scripting;

namespace Meziantou.Framework.WebPlatform.Tests.Html;

/// <summary>https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#form-submission-algorithm</summary>
public sealed class FormSubmissionTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly RecordingLoader _loader = new();

    public void Dispose() => _contexts.Dispose();

    private Document Load(string html)
    {
        var context = _contexts.Create(new BrowsingContextOptions { DocumentLoader = _loader });
        var document = context.Navigate("https://example.com/dir/page.html", _ => html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    private DocumentRequest LastDocumentRequest => _loader.Requests.Last(r => r.Mode == RequestMode.Navigate);

    [Fact]
    public void Get_NavigatesTheTargetWithTheQuery()
    {
        var document = Load("<iframe name=target></iframe><form action=result.html target=target><input name=a value='b c'><input name=é value=&amp;></form>");
        ((HtmlFormElement)document.QuerySelector("form")!).Submit();
        _contexts.EventLoop.RunUntilIdle();

        var request = LastDocumentRequest;
        Assert.Equal("https://example.com/dir/result.html?a=b+c&%C3%A9=%26", request.Url);
        Assert.Equal("GET", request.Method);
        Assert.Null(request.Body);
    }

    [Fact]
    public void RadioButton_FormOwnerChangedByAnIdOrADisconnection_UnchecksItsNewGroup()
    {
        var document = Load("<form id=a></form><form id=b><input type=radio name=g id=other></form><div id=subtree><form id=ancestor><input type=radio name=g id=destination><input type=radio name=g form=a id=moving></form></div>");
        var other = (HtmlInputElement)document.GetElementById("other")!;
        var destination = (HtmlInputElement)document.GetElementById("destination")!;
        var moving = (HtmlInputElement)document.GetElementById("moving")!;
        var ancestor = document.GetElementById("ancestor")!;
        other.Checked = true;
        destination.Checked = true;
        moving.Checked = true;

        // The form owner of the radio button becomes the form whose ID is now "a"
        document.GetElementById("a")!.Id = "x";
        document.GetElementById("b")!.Id = "a";
        Assert.Same(document.GetElementById("a"), moving.Form);
        Assert.True(moving.Checked);
        Assert.False(other.Checked);
        Assert.True(destination.Checked);

        // The form attribute does not apply to a disconnected element: its form owner becomes its ancestor form
        document.GetElementById("subtree")!.Remove();
        Assert.Same(ancestor, moving.Form);
        Assert.True(moving.Checked);
        Assert.False(destination.Checked);
    }

    [Fact]
    public void RadioButton_ManyCheckedRadioButtons_AllocateInLinearTime()
    {
        // A visit of the document for each radio button, with a list of its group, would allocate 700 MB
        const int Count = 8_000;
        var html = "<!DOCTYPE html>" + string.Concat(Enumerable.Repeat("<input type=radio name=a checked>", Count)) + "<p id=text>x</p>";
        Document document = null!;
        Assert.InRange(MeasureAllocations(() => document = new HtmlDocumentParser().Parse(html)), 0, 40_000_000);

        var radios = document.QuerySelectorAll("input").Cast<HtmlInputElement>().ToList();
        Assert.Equal(radios[^1], Assert.Single(radios, radio => radio.Checked));
        var allocations = MeasureAllocations(() =>
        {
            foreach (var radio in radios)
            {
                radio.Checked = true;
                Assert.False(radios[0].Validity.ValueMissing);
            }

            radios[^1].Checked = false;
            radios[1].Required = true;
            foreach (var radio in radios)
            {
                Assert.True(radio.Validity.ValueMissing);
            }
        });
        Assert.InRange(allocations, 0, 40_000_000);

        static long MeasureAllocations(Action action)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            action();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    [Theory(DisableParallelization = true)]
    [InlineData("<form id=f{0}><input type=radio name=a checked></form>")]
    [InlineData("<form id=f{0}></form><input type=radio name=a form=f{0} checked>")]
    [InlineData("<table><form id=f{0}><tr><td><input type=radio name=a checked></td></tr></form></table>")]
    public void RadioButton_ManyFormsAndControlsOutsideOfTheirForm_FindTheGroupsByForm(string form)
    {
        // The visit of the radio buttons with the same name for each one would check their form owners 600 million times
        const int Count = 25_000;
        var html = new StringBuilder("<!DOCTYPE html><form id=other></form><input form=other>");
        for (var i = 0; i < Count; i++)
        {
            html.AppendFormat(CultureInfo.InvariantCulture, form, i);
        }

        var document = CpuTimeBudget.Run("Parsing many forms with a radio button", TimeSpan.FromSeconds(5), () => Load(html.ToString()));
        Assert.Equal((uint)Count, document.QuerySelectorAll("input:checked").Length);
    }

    [Fact]
    public void RadioButton_FormOwnerChanges_FindTheGroupOfTheNewFormOwner()
    {
        var document = Load("""
            <form id=f1></form><form id=f2></form>
            <input type=radio name=a id=a checked form=f1><input type=radio name=a id=b checked form=f2><input type=radio name=a id=c>
            <table><form id=f3><tr><td><input type=radio name=a id=d checked></td></tr></form></table>
            """);
        var (a, b, c, d) = (GetInput("a"), GetInput("b"), GetInput("c"), GetInput("d"));
        Assert.Equal([true, true, false, true], GetCheckedness());
        Assert.True(c.Matches(":indeterminate"));

        // The form of the parser is removed: the radio button has no form owner anymore
        document.GetElementById("f3")!.Remove();
        Assert.Null(d.Form);
        Assert.False(c.Matches(":indeterminate"));
        c.Checked = true;
        Assert.Equal([true, true, true, false], GetCheckedness());

        // The id of the form owner changes: the radio buttons with a form attribute get the form, or none
        document.GetElementById("f2")!.Id = "f4";
        Assert.Null(b.Form);
        Assert.Equal([true, true, false, false], GetCheckedness());
        b.SetAttribute("form", "f1");
        Assert.Equal([false, true, false, false], GetCheckedness());

        // The form attribute does not apply to a disconnected tree
        var tree = document.CreateElement("form");
        tree.Append(a, b, c);
        a.Checked = true;
        Assert.Equal([true, false, false, false], GetCheckedness());
        c.Checked = true;
        Assert.Equal([false, false, true, false], GetCheckedness());

        HtmlInputElement GetInput(string id) => (HtmlInputElement)document.GetElementById(id)!;
        bool[] GetCheckedness() => [a.Checked, b.Checked, c.Checked, d.Checked];
    }

    [Fact]
    public void RadioButton_CheckedRadioButtonsOfAnInsertedTree_AreUncheckedByTheFirstOne()
    {
        // The radio buttons without form owner of a disconnected tree are not in the same group until they are connected
        var document = Load("<div id=host><input type=radio name=g id=other checked></div><form id=form></form>");
        var tree = document.CreateElement("div");
        tree.InnerHtml = "<input type=radio name=g id=a checked><input type=radio name=g id=b checked><input type=radio name=h id=c checked>";
        var other = (HtmlInputElement)document.GetElementById("other")!;
        var radios = tree.Children.Cast<HtmlInputElement>().ToList();
        Assert.All(radios, radio => Assert.True(radio.Checked));

        document.GetElementById("host")!.AppendChild(tree);
        Assert.Equal([true, false, true, false], [.. radios.Select(radio => radio.Checked), other.Checked]);

        // The groups of the form are other groups
        document.GetElementById("form")!.AppendChild(radios[0]);
        other.Checked = true;
        Assert.True(radios[0].Checked);
        radios[1].Checked = true;
        Assert.False(other.Checked);
        Assert.True(radios[0].Checked);

        // The name and the type change the group
        radios[2].Name = "g";
        Assert.False(radios[1].Checked);
        radios[2].Type = "checkbox";
        other.Checked = true;
        Assert.True(radios[2].Checked);
        radios[2].Type = "radio";
        Assert.False(other.Checked);
    }

    [Fact]
    public void RadioButton_RootOfADisconnectedTree_IsInTheGroup()
    {
        var document = Load("");
        var root = (HtmlInputElement)document.CreateElement("input");
        root.Type = "radio";
        root.Name = "g";
        root.Checked = true;
        root.InnerHtml = "<input type=radio name=g>";
        var child = (HtmlInputElement)root.FirstChild!;
        Assert.False(child.Matches(":indeterminate"));
        child.Checked = true;
        Assert.False(root.Checked);
        root.Checked = true;
        Assert.False(child.Checked);
    }

    [Fact]
    public void RadioButton_FormAttributeChangedBackAndThenTheIdChanges_UnchecksItsNewGroup()
    {
        var document = Load("<form id=x><input type=radio name=g id=other></form><input type=radio name=g form=a id=moving>");
        var other = (HtmlInputElement)document.GetElementById("other")!;
        var moving = (HtmlInputElement)document.GetElementById("moving")!;
        moving.SetAttribute("form", "b");
        moving.SetAttribute("form", "a");
        other.Checked = true;
        moving.Checked = true;
        Assert.True(other.Checked);

        // The ID of the form becomes the value of the form attribute: the form owner of the radio button changes
        document.GetElementById("x")!.Id = "a";
        Assert.Same(document.GetElementById("a"), moving.Form);
        Assert.True(moving.Checked);
        Assert.False(other.Checked);
    }

    [Fact(Timeout = 60_000)]
    public async Task ManyElementsWithAFormAttributeAndManyIds_ParsesInLinearTime()
    {
        await Task.Yield();
        const int Count = 50_000;
        var html = new StringBuilder();
        html.Append("<form id=f></form>");
        html.Insert(html.Length, "<input form=f>", Count);
        for (var i = 0; i < Count; i++)
        {
            html.Append("<div id=d").Append(i).Append("></div>");
        }

        var document = Load(html.ToString());
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        var form = (HtmlFormElement)document.GetElementById("f")!;
        Assert.Equal((uint)Count, form.Elements.Length);
    }

    [Theory]
    [InlineData("application/x-www-form-urlencoded", "application/x-www-form-urlencoded", "a=1&b=x%0D%0Ay")]
    [InlineData("text/plain", "text/plain", "a=1\r\nb=x\r\ny\r\n")]
    public void Post_SendsTheEncodedBody(string enctype, string contentType, string body)
    {
        var document = Load($"<iframe name=target></iframe><form method=post enctype={enctype} action=post target=target><input name=a value=1><textarea name=b>x\ny</textarea></form>");
        ((HtmlFormElement)document.QuerySelector("form")!).RequestSubmit();
        _contexts.EventLoop.RunUntilIdle();

        var request = LastDocumentRequest;
        Assert.Equal("POST", request.Method);
        Assert.Equal(contentType, request.BodyContentType);
        Assert.Equal(body, Encoding.UTF8.GetString(request.Body!.Value.Span));
    }

    [Fact]
    public void Post_Multipart()
    {
        var document = Load("<iframe name=target></iframe><form method=post enctype=multipart/form-data action=post target=target><input name='a\"b' value=1></form>");
        ((HtmlFormElement)document.QuerySelector("form")!).Submit();
        _contexts.EventLoop.RunUntilIdle();

        var request = LastDocumentRequest;
        Assert.StartsWith("multipart/form-data; boundary=", request.BodyContentType, StringComparison.Ordinal);
        var boundary = request.BodyContentType!["multipart/form-data; boundary=".Length..];
        Assert.Equal($"--{boundary}\r\nContent-Disposition: form-data; name=\"a%22b\"\r\n\r\n1\r\n--{boundary}--\r\n", Encoding.UTF8.GetString(request.Body!.Value.Span));
    }

    [Fact]
    public void Post_Multipart_FileInputWithoutSelectedFile()
    {
        var document = Load("<iframe name=target></iframe><form method=post enctype=multipart/form-data action=post target=target><input type=file name=f></form>");
        ((HtmlFormElement)document.QuerySelector("form")!).Submit();
        _contexts.EventLoop.RunUntilIdle();

        var request = LastDocumentRequest;
        var boundary = request.BodyContentType!["multipart/form-data; boundary=".Length..];
        Assert.Equal($"--{boundary}\r\nContent-Disposition: form-data; name=\"f\"; filename=\"\"\r\nContent-Type: application/octet-stream\r\n\r\n\r\n--{boundary}--\r\n", Encoding.UTF8.GetString(request.Body!.Value.Span));
    }

    [Fact]
    public void SubmitterAttributes_OverrideTheFormAttributes()
    {
        var document = Load("<iframe name=other></iframe><form action=a.html method=post><button formaction=b.html formmethod=get formtarget=other name=x value=y>submit</button></form>");
        ((HtmlFormElement)document.QuerySelector("form")!).RequestSubmit((HtmlElement)document.QuerySelector("button")!);
        _contexts.EventLoop.RunUntilIdle();

        var request = LastDocumentRequest;
        Assert.Equal("https://example.com/dir/b.html?x=y", request.Url);
        Assert.Equal("GET", request.Method);
    }

    [Fact]
    public void DialogMethod_ClosesTheDialogWithTheValueOfTheSubmitter()
    {
        var document = Load("<dialog open><form method=dialog><button value=ok>ok</button></form></dialog>");
        var dialog = (HtmlDialogElement)document.QuerySelector("dialog")!;
        ((HtmlElement)document.QuerySelector("button")!).Click();
        Assert.False(dialog.Open);
        Assert.Equal("ok", dialog.ReturnValue);
    }

    [Fact]
    public void DialogMethod_SubmitMethodClosesTheDialogWithAnEmptyReturnValue()
    {
        var document = Load("<dialog open><form method=dialog><input type=image alt=ok></form></dialog>");
        var dialog = (HtmlDialogElement)document.QuerySelector("dialog")!;
        dialog.ReturnValue = "initial";
        ((HtmlFormElement)document.QuerySelector("form")!).Submit();
        Assert.False(dialog.Open);
        Assert.Equal("", dialog.ReturnValue);

        // An image button activated without a pointing device selects the (0,0) coordinate
        dialog.Show();
        ((HtmlElement)document.QuerySelector("input")!).Click();
        Assert.False(dialog.Open);
        Assert.Equal("0,0", dialog.ReturnValue);
    }

    [Fact]
    public void SubmitEventCanceled_DoesNotNavigate()
    {
        var document = Load("<iframe name=target></iframe><form action=result.html target=target></form>");
        var form = (HtmlFormElement)document.QuerySelector("form")!;
        form.AddEventListener("submit", e => e.PreventDefault());
        var requests = _loader.Requests.Count;
        form.RequestSubmit();
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(requests, _loader.Requests.Count);
    }

    [Theory]
    [InlineData("<iframe sandbox srcdoc=\"<iframe srcdoc='<form action=result.html><input name=a value=1></form>'></iframe>\"></iframe>", false)]
    [InlineData("<iframe sandbox=allow-forms srcdoc=\"<iframe srcdoc='<form action=result.html><input name=a value=1></form>'></iframe>\"></iframe>", true)]
    [InlineData("<iframe src=csp.html></iframe>", false)]
    [InlineData("<iframe src=csp-allow-forms.html></iframe>", true)]
    public void SandboxedFormsFlag_InheritedOrFromTheContentSecurityPolicy_PreventsTheSubmission(string html, bool submitted)
    {
        _loader.Resources["https://example.com/dir/csp.html"] = new DocumentResource("<form action=result.html><input name=a value=1></form>") { Headers = [new("Content-Security-Policy", "sandbox allow-scripts")] };
        _loader.Resources["https://example.com/dir/csp-allow-forms.html"] = new DocumentResource("<form action=result.html><input name=a value=1></form>") { Headers = [new("Content-Security-Policy", "sandbox allow-scripts allow-forms")] };
        var document = Load(html);

        // The document of the form is the innermost one; its own iframe has no sandbox attribute
        var context = document.BrowsingContext!;
        while (context.Children.Count > 0)
        {
            context = context.Children[0];
        }

        ((HtmlFormElement)context.Document.QuerySelector("form")!).Submit();
        _contexts.EventLoop.RunUntilIdle();

        Assert.Equal(submitted, _loader.Requests.Exists(r => r.Url == "https://example.com/dir/result.html?a=1"));
    }

    [Fact]
    public void PlannedNavigation_IsReplacedByTheNextSubmission()
    {
        var document = Load("<iframe name=target></iframe><form action=result.html target=target><input name=a></form>");
        var form = (HtmlFormElement)document.QuerySelector("form")!;
        var input = (HtmlInputElement)document.QuerySelector("input")!;
        input.Value = "1";
        form.Submit();
        input.Value = "2";
        form.Submit();
        _contexts.EventLoop.RunUntilIdle();

        Assert.Single(_loader.Requests, r => r.Url.Contains("result.html", StringComparison.Ordinal));
        Assert.Equal("https://example.com/dir/result.html?a=2", LastDocumentRequest.Url);
    }

    [Fact]
    public void PlannedNavigation_IsNotReplacedBySubmitToAnotherTarget()
    {
        var document = Load("<iframe name=a></iframe><iframe name=b></iframe><form action=result.html><input name=a></form>");
        var form = (HtmlFormElement)document.QuerySelector("form")!;
        form.Target = "a";
        form.Submit();
        form.Target = "b";
        form.Submit();
        _contexts.EventLoop.RunUntilIdle();

        Assert.Equal(2, _loader.Requests.Count(r => r.Url.Contains("result.html", StringComparison.Ordinal)));
    }

    [Fact]
    public void ImplicitSubmission_ClicksTheDefaultButton()
    {
        var document = Load("<iframe name=target></iframe><form action=result.html target=target><input name=q><button name=b value=1>go</button></form>");
        var input = (HtmlInputElement)document.QuerySelector("input")!;
        input.Value = "text";
        var keydown = new KeyboardEvent("keydown", new KeyboardEventInit { Key = "Enter", Bubbles = true, Cancelable = true }) { IsTrusted = true };
        EventDispatcher.Dispatch(keydown, input);
        _contexts.EventLoop.RunUntilIdle();

        Assert.Equal("https://example.com/dir/result.html?q=text&b=1", LastDocumentRequest.Url);
    }
}
