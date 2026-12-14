using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Html;

namespace Meziantou.Framework.WebPlatform.Fuzz;

// The safe methods of the HTML Sanitizer API (https://wicg.github.io/sanitizer-api/): whatever the configuration, setHTML()
// removes the content that runs scripts, so the sanitized tree has no script element and no event handler content attribute
public static partial class WebPlatformFuzzTargets
{
    /// <summary>The tokens of the sanitizer target: the elements and attributes that run scripts.</summary>
    private static string[] SanitizerTokens =>
    [
        "<svg>", "</svg>", "<math>", "</math>", "<template>", "</template>", "<template shadowrootmode=open>", "<script>", "</script>", "<iframe>", "<object>", "<embed>",
        "<animate ", "<set ", "<animateMotion ", "<animateTransform ", "<use ", "<a ", "<img ", "<foreignObject>", "<noscript>", "<style>", "<xmp>", "<plaintext>",
        "onbegin=", "onend=", "onrepeat=", "onclick=", "onerror=", "onload=", "onencrypted=", "onwaitingforkey=", "onafterprint=", "onfocus=", "on=", "one=",
        "href=", "xlink:href=", "attributeName=href", "to=", "values=", "dur=1s", "javascript:", "=\"", "\"", "'", ">", "/>", "<!--", "-->",
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetSanitizerSeeds()
    {
        string[] inputs =
        [
            "<p>Hello<script>alert(1)</script></p>",
            "<img src=x onerror=alert(1)>",
            "<a href='javascript:alert(1)' title=t>x</a>",
            "<svg><use href='#a'/><circle r=1 onclick=x /></svg>",
            "<p onclick=x>a<script>b</script><em>c</em></p>",
            "<svg><animate onbegin=\"alert(1)\" dur=\"1s\"></animate></svg>",
            "<svg><set onbegin=\"alert(1)\" onend=\"alert(2)\" onrepeat=\"alert(3)\" to=\"1\"></set></svg>",
            "<svg><animateMotion onend=\"alert(1)\" dur=\"1s\"></animateMotion><animateTransform onrepeat=\"alert(1)\" dur=\"1s\"></animateTransform></svg>",
            "<video onencrypted=x onwaitingforkey=y></video><body onafterprint=z>",
            "<template><svg><animate onbegin=x></animate></svg><script>a</script></template>",
            "<div><template shadowrootmode=open><svg><set onbegin=x to=1></set></svg></template></div>",
        ];

        return inputs.Select((input, index) => ($"sanitizer-{index}", Encoding.UTF8.GetBytes(input)));
    }

    /// <summary>Sanitizes the input with the safe methods (the default configuration, an empty one, and one that allows every attribute of the input) and checks that no script remains.</summary>
    [FuzzTarget("webplatform-sanitizer")]
    [FuzzSeedSource(nameof(GetSanitizerSeeds))]
    [FuzzDictionary(nameof(SanitizerTokens))]
    public static void Sanitizer(string input)
    {
        var document = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><div></div>");
        var container = document.QuerySelector("div")!;

        container.SetHtml(input);
        CheckSanitized(container);

        container.SetHtml(input, new SetHtmlOptions { Sanitizer = new SanitizerConfig() });
        CheckSanitized(container);

        // An allowlist that names the event handler content attributes: the safe methods remove them anyway
        var unsafeDocument = HtmlDocumentParser.ParseDocument("<!DOCTYPE html><div></div>");
        var unsafeContainer = unsafeDocument.QuerySelector("div")!;
        unsafeContainer.SetHtmlUnsafe(input);
        var attributes = new HashSet<string>(StringComparer.Ordinal) { "onbegin", "onend", "onrepeat", "onclick" };
        CollectAttributeNames(unsafeContainer, attributes);
        container.SetHtml(input, new SetHtmlOptions { Sanitizer = new SanitizerConfig { Attributes = [.. attributes.Select(name => (SanitizerAttribute)name)] } });
        CheckSanitized(container);
    }

    private static void CollectAttributeNames(Node node, HashSet<string> names)
    {
        if (node is Element element)
        {
            foreach (var attribute in element.Attributes)
            {
                if (attribute.NamespaceUri is null)
                {
                    names.Add(attribute.LocalName);
                }
            }
        }

        if (node is HtmlTemplateElement template)
        {
            CollectAttributeNames(template.Content, names);
        }

        foreach (var child in node.ChildNodes)
        {
            CollectAttributeNames(child, names);
        }
    }

    private static void CheckSanitized(Node node)
    {
        if (node is Element element)
        {
            FuzzAssert.False(element.LocalName is "script" && element.NamespaceUri is "http://www.w3.org/1999/xhtml" or "http://www.w3.org/2000/svg", "The safe sanitizer keeps no script element");
            foreach (var attribute in element.Attributes)
            {
                FuzzAssert.False(attribute.NamespaceUri is null && EventHandlerContentAttributes.IsEventHandlerContentAttribute(attribute.LocalName), $"The safe sanitizer keeps no event handler content attribute ({attribute.LocalName} on {element.LocalName})");
            }
        }

        if (node is HtmlTemplateElement template)
        {
            CheckSanitized(template.Content);
        }

        if (node is Element { ShadowRoot: { } shadowRoot })
        {
            CheckSanitized(shadowRoot);
        }

        foreach (var child in node.ChildNodes)
        {
            CheckSanitized(child);
        }
    }
}
