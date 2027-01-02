using System.Buffers;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.XPath;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Language.Xml;

namespace Meziantou.Framework.Language.Fuzz;

/// <summary>
/// XML documents: the shared invariants (the parser has no depth limit, it keeps its own stack), and the agreement with
/// System.Xml, which the library documents: a document System.Xml reads produces no diagnostic, with known exceptions.
/// The formatter must be idempotent and change nothing but the layout. XPath must agree with the tree at any depth, and
/// with System.Xml on the documents it reads.
/// </summary>
public static class XmlFuzzTargets
{
    private static readonly XmlReaderSettings ReaderSettings = new()
    {
        DtdProcessing = DtdProcessing.Parse,
        XmlResolver = null,

        // An entity expansion bomb is rejected quickly rather than expanded
        MaxCharactersFromEntities = 1_000_000,
    };

    /// <summary>The non-ASCII characters both System.Xml and the Fifth Edition accept in a name, but not at its start.</summary>
    private static readonly char[] NameOnlyCharacters = [.. Enumerable.Range(0x80, 0xD800 - 0x80)
        .Select(value => (char)value)
        .Where(value => XmlConvert.IsNCNameChar(value) && !XmlConvert.IsStartNCNameChar(value) && SyntaxFacts.IsNameCharacter(new Rune(value)) && !SyntaxFacts.IsNameStartCharacter(new Rune(value)))];

    /// <summary>Each option at least once: the elements a pass leaves as they are must be left as they are by the next one.</summary>
    private static readonly XmlFormattingOptions[] FormattingOptions =
    [
        XmlFormattingOptions.Default,
        new() { MaxDepth = 2 },
        new() { PreserveSingleLineElements = true, SpaceBeforeSelfClosingSlash = false },
        new() { AttributeWrapping = true, SpaceAroundEquals = true, UseTabs = true, NewLine = "\r\n" },
    ];

    private static readonly string[] XPathExpressions = ["//node() | //@*", "/node()", "//*[1]/namespace::*"];

    private static readonly string[] Tokens =
    [
        "<", ">", "</", "/>", "<a>", "</a>", "<a/>", "<?xml version=\"1.0\"?>", "<?xml version='1.1' encoding='UTF-8' standalone='yes'?>", "<?xml", "?>", "<?pi data?>", "<!--", "-->", "--",
        "<![CDATA[", "]]>", "<!DOCTYPE a [", "<!DOCTYPE a SYSTEM \"a.dtd\">", "<!ENTITY e \"x\">", "<!ENTITY % p \"y\">", "%p;", "<!ELEMENT a ANY>", "<!ATTLIST a b CDATA #IMPLIED>", "<!NOTATION n PUBLIC 'n'>", " [", "]", "]>", "SYSTEM", "PUBLIC",
        "&e;", "&amp;", "&lt;", "&gt;", "&quot;", "&apos;", "&#x41;", "&#65;", "&#x10FFFF;", "&#0;", "&#xD800;", "&",
        "xmlns=\"urn:a\"", "xmlns:p=\"urn:p\"", "xmlns:p=\"\"", "p:", "xml:lang=\"en\"", "xmlns:xml=", "xmlns:xml=\"http://www.w3.org/XML/1998/namespace\"", "xmlns:", "=", "\"", "'", " a=\"1\"", " b='2'",
        "\n", "\t", "\r\n", "\r", " ", "\uFEFF", "\u0001", "\uFFFE",
    ];

    [FuzzTarget("language-xml", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Parse(string text)
    {
        var tree = XmlSyntaxTree.ParseText(text);
        var shape = SyntaxTreeInvariants.Check(tree, text, "XML", diagnosticsOnNodes: true, diagnosticsInSourceOrder: true);
        var root = tree.GetRoot();
        FuzzAssert.Equal(text, root.Nodes.ToFullString() + root.EndOfFileToken.ToFullString(), "The nodes and the end of the file do not reproduce the text");

        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case XmlAttributeSyntax attribute:
                    _ = attribute.Name;
                    _ = attribute.Value;
                    break;

                case XmlTextSyntax value:
                    _ = value.Value;
                    break;

                case XmlDocumentTypeSyntax documentType:
                    _ = documentType.Name;
                    _ = documentType.Value;
                    break;
            }
        }

        var sameTree = XmlSyntaxTree.ParseText(text);
        SyntaxTreeInvariants.CheckEquivalence(expected: true, tree.IsEquivalentTo(sameTree), tree, sameTree, "the same document");

        CheckAgainstSystemXml(tree, text);
        CheckValue(text);

        var walker = new CountingWalker();
        try
        {
            walker.Visit(root);
            SyntaxTreeInvariants.CheckWalker(shape, walker.TokenCount, walker.TriviaCount);
        }
        catch (InsufficientExecutionStackException)
        {
            // Documented by the walker for a tree nested too deeply to walk: the parser does not limit the depth
        }
    }

    /// <summary>Any text without a character XML forbids can be written as text and as an attribute value, and read back.</summary>
    private static void CheckValue(string value)
    {
        string text;
        try
        {
            text = SyntaxFactory.XmlElement("a", [SyntaxFactory.XmlAttribute("b", value)], [SyntaxFactory.XmlTextValue(value)]).ToFullString();
        }
        catch (ArgumentException)
        {
            FuzzAssert.False(HasOnlyXmlCharacters(value), $"The factories reject the value {FuzzAssert.Format(value)}");
            return;
        }

        FuzzAssert.True(HasOnlyXmlCharacters(value), $"The factories accept the value {FuzzAssert.Format(value)}");

        var tree = XmlSyntaxTree.ParseText(text);
        FuzzAssert.True(tree.GetDiagnostics().Length == 0, $"The value {FuzzAssert.Format(value)} is written with diagnostics: {Describe(tree.GetDiagnostics())}");
        var element = (XmlElementSyntax)tree.GetRoot().Nodes[0];
        FuzzAssert.Equal(value, element.Attributes[0].Value, "The value of an attribute is not read back");
        FuzzAssert.Equal(value, string.Concat(element.Content.OfType<XmlTextSyntax>().Select(node => node.Value)), "The value of a text is not read back");

        static bool HasOnlyXmlCharacters(string value)
        {
            for (var i = 0; i < value.Length; i++)
            {
                if (XmlConvert.IsXmlChar(value[i]))
                    continue;

                if (i + 1 >= value.Length || !XmlConvert.IsXmlSurrogatePair(value[i + 1], value[i]))
                    return false;

                i++;
            }

            return true;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPassingFormatSeeds() => KnownIssueSeeds.Exclude("language-xml-format", GetSeeds());

    [FuzzTarget("language-xml-format", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetPassingFormatSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Format(string text)
    {
        var tree = XmlSyntaxTree.ParseText(text);

        // A document with a diagnostic is returned as it is
        if (tree.GetDiagnostics().Length > 0)
        {
            FuzzAssert.True(ReferenceEquals(Formatter.Format(tree), tree.GetRoot()), "The formatter changes a document that has diagnostics");
            return;
        }

        foreach (var options in FormattingOptions)
        {
            var formatted = Formatter.Format(tree.GetRoot(), options);
            var formattedText = formatted.ToFullString();
            var formattedTree = (XmlSyntaxTree)formatted.SyntaxTree!;
            SyntaxTreeInvariants.Check(formattedTree, formattedText, "XML", diagnosticsOnNodes: true, diagnosticsInSourceOrder: true);

            var reparsed = XmlSyntaxTree.ParseText(formattedText);
            FuzzAssert.True(reparsed.GetDiagnostics().Length == 0, $"The formatted document {FuzzAssert.Format(formattedText)} has diagnostics: {Describe(reparsed.GetDiagnostics())}");
            FuzzAssert.True(reparsed.GetRoot().IsEquivalentTo(formatted), $"The formatted tree is not the one its text {FuzzAssert.Format(formattedText)} reads as");
            SyntaxTreeInvariants.CheckEquivalence(expected: true, tree.IsEquivalentTo(formattedTree), tree, formattedTree, "the formatted document");
            FuzzAssert.Equal(formattedText, Formatter.Format(formatted, options).ToFullString(), "Formatting the formatted document changes it");
        }
    }

    /// <summary>
    /// XPath sees every element of the tree, in document order, and the value of the document is the text of its text
    /// nodes. A rewriter that changes nothing returns the tree it was given. Neither depends on how deeply the elements
    /// nest: the navigator keeps its own stack, and the rewriter throws the exception it documents.
    /// </summary>
    [FuzzTarget("language-xml-xpath", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void XPath(string text)
    {
        var root = XmlSyntaxTree.ParseText(text).GetRoot();

        var expected = root.DescendantNodes().Where(node => node is XmlElementSyntax or XmlEmptyElementSyntax).ToList();
        var elements = root.SelectSyntaxNodes("//*").ToList();
        FuzzAssert.True(elements.Count == expected.Count && elements.Zip(expected).All(pair => ReferenceEquals(pair.First, pair.Second)), $"//* selects {elements.Count} nodes, not the {expected.Count} elements of the tree in document order");

        var textValue = string.Concat(root.SelectNodes("//text()").Select(node => node.Value));
        FuzzAssert.Equal(textValue, root.CreateNavigator().Value, "The value of the document is not the text of its text nodes");

        foreach (var element in expected.Take(10))
        {
            FuzzAssert.True(ReferenceEquals(element, ((XmlSyntaxNode)element).SelectSingleSyntaxNode(".")), "A query on an element does not start from it");
            CheckNamespacePositions(((XmlSyntaxNode)element).CreateNavigator());
        }

        CheckXPathAgainstSystemXml(root, text);

        if (expected.Count > 0)
        {
            FuzzAssert.True(ReferenceEquals(expected[^1], root.SelectSingleSyntaxNode("(//*)[last()]")), "(//*)[last()] does not select the last element");
            FuzzAssert.Equal(text, root.ReplaceNode("(//*)[last()]", static node => node).ToFullString(), "Replacing the last element with itself changes the text");
        }

        try
        {
            FuzzAssert.True(ReferenceEquals(root, new XmlSyntaxRewriter().Visit(root)), "A rewriter that changes nothing returns a new tree");
        }
        catch (InsufficientExecutionStackException)
        {
            // Documented by the rewriter for a tree nested too deeply to rewrite: the parser does not limit the depth
        }
    }

    /// <summary>The namespace nodes of an element compare in the order it lists them, whichever of them it lists.</summary>
    private static void CheckNamespacePositions(XPathNavigator element)
    {
        var all = GetNamespaces(element, XPathNamespaceScope.All);
        var local = GetNamespaces(element, XPathNamespaceScope.Local);
        CheckOrder(all);
        CheckOrder(local);
        foreach (var left in all.Take(20))
        {
            foreach (var right in local.Take(20))
            {
                FuzzAssert.Equal(left.IsSamePosition(right), left.ComparePosition(right) == XmlNodeOrder.Same, $"The namespace nodes '{left.Name}' and '{right.Name}' of <{element.Name}> do not compare as they should");
            }
        }

        // Going on with a wider scope lists the local nodes it has, then the others
        foreach (var declared in local.Take(20))
        {
            var navigator = declared.Clone();
            var index = all.FindIndex(node => node.IsSamePosition(declared));
            var expectedIndex = index >= 0 ? index + 1 : all.Count(node => local.Exists(other => other.IsSamePosition(node)) && node.Name != "xml");
            var found = navigator.MoveToNextNamespace(XPathNamespaceScope.All);
            FuzzAssert.Equal(expectedIndex < all.Count, found, $"Going on with all the namespaces after '{declared.Name}' of <{element.Name}> does not find the next one");
            FuzzAssert.True(!found || navigator.IsSamePosition(all[expectedIndex]), $"Going on with all the namespaces after '{declared.Name}' of <{element.Name}> skips to '{navigator.Name}'");
        }

        foreach (var node in all.Take(20).Concat(local.Where(node => node.Value.Length == 0 && !all.Exists(other => other.Name == node.Name)).Take(20)))
        {
            var navigator = element.Clone();
            FuzzAssert.True(navigator.MoveToNamespace(node.LocalName) && navigator.IsSamePosition(node), $"The namespace '{node.Name}' of <{element.Name}> is not found by its name");
        }

        static List<XPathNavigator> GetNamespaces(XPathNavigator element, XPathNamespaceScope scope)
        {
            var result = new List<XPathNavigator>();
            var navigator = element.Clone();
            for (var found = navigator.MoveToFirstNamespace(scope); found; found = navigator.MoveToNextNamespace(scope))
            {
                result.Add(navigator.Clone());
            }

            return result;
        }

        static void CheckOrder(List<XPathNavigator> nodes)
        {
            for (var i = 1; i < nodes.Count; i++)
            {
                FuzzAssert.True(nodes[i - 1].ComparePosition(nodes[i]) == XmlNodeOrder.Before, $"The namespace node '{nodes[i - 1].Name}' is not before '{nodes[i].Name}', which is listed after it");
            }
        }
    }

    /// <summary>The nodes of a well-formed document are those of an XPathDocument, in the same order.</summary>
    private static void CheckXPathAgainstSystemXml(XmlDocumentSyntax root, string text)
    {
        // The entities and the default attributes of a document type declaration are not resolved. The namespace xmlns="" is
        // not a node in XPath 1.0, but it is one for XPathDocument.
        if (root.ContainsDiagnostics || root.Nodes.Any(node => node is XmlDocumentTypeSyntax) || root.DescendantNodes().Any(node => node is XmlAttributeSyntax { Name: "xmlns", Value: "" }))
            return;

        XPathNavigator expected;
        try
        {
            using var reader = XmlReader.Create(new StringReader(text.TrimStart('\uFEFF')), ReaderSettings);
            expected = new XPathDocument(reader, XmlSpace.Preserve).CreateNavigator();
        }
        catch (XmlException)
        {
            // A name or a version only this library accepts, which CheckAgainstSystemXml covers
            return;
        }

        var actual = root.CreateNavigator();
        var declaresXmlNamespace = root.DescendantNodes().Any(node => node is XmlAttributeSyntax { Name: "xmlns:xml" });
        foreach (var xpath in XPathExpressions)
        {
            // System.Xml lists the xml namespace where it is declared, and the navigator always last
            if (declaresXmlNamespace && xpath.Contains("namespace::", StringComparison.Ordinal))
                continue;

            FuzzAssert.Equal(DescribeNodes(expected.Select(xpath)), DescribeNodes(actual.Select(xpath)), $"{xpath} does not select the nodes System.Xml selects");
        }

        foreach (var (expectedElement, actualElement) in expected.Select("//*").Cast<XPathNavigator>().Zip(actual.Select("//*").Cast<XPathNavigator>()).Take(20))
        {
            FuzzAssert.Equal(DescribeLocalNamespaces(expectedElement), DescribeLocalNamespaces(actualElement), $"<{expectedElement.Name}> does not declare the namespaces System.Xml lists");
        }

        static string DescribeLocalNamespaces(XPathNavigator element)
            => string.Join(", ", element.GetNamespacesInScope(XmlNamespaceScope.Local).Select(pair => $"{pair.Key}={pair.Value}").Order(StringComparer.Ordinal));
    }

    private static string DescribeNodes(XPathNodeIterator nodes)
    {
        var result = new StringBuilder();
        foreach (XPathNavigator node in nodes)
        {
            // An XPathDocument has other types for a text made of whitespace only, which XPath does not
            var type = node.NodeType is XPathNodeType.Whitespace or XPathNodeType.SignificantWhitespace ? XPathNodeType.Text : node.NodeType;
            var isEmptyElement = type is XPathNodeType.Element && node.IsEmptyElement;
            result.Append(CultureInfo.InvariantCulture, $"{type} {node.Name} {{{node.NamespaceURI}}} {isEmptyElement} {node.XmlLang}");
            if (type is not XPathNodeType.Element)
            {
                result.Append(CultureInfo.InvariantCulture, $" '{node.Value}'");
            }

            result.AppendLine();
        }

        return result.ToString();
    }

    /// <summary>A document System.Xml reads produces no diagnostic, and a document without diagnostics is one System.Xml reads.</summary>
    private static void CheckAgainstSystemXml(XmlSyntaxTree tree, string text)
    {
        // A byte order mark is the encoding signature of the document, which the parser ignores, but XmlReader reads it
        // as a character when it reads a string
        if (text.StartsWith('\uFEFF', StringComparison.Ordinal))
        {
            text = text[1..];
        }

        // A document using more of the name characters System.Xml does not know than there are characters to stand in for
        // them cannot be compared
        if (ReplaceFifthEditionNameCharacters(text) is not { } comparableText)
            return;

        var error = ReadWithXmlReader(comparableText);
        var diagnostics = tree.GetDiagnostics();
        if (error is null)
        {
            var unexpected = diagnostics.Where(diagnostic => !IsKnownDivergence(diagnostic)).ToList();
            FuzzAssert.True(unexpected.Count == 0, $"System.Xml reads the document but the parser reports {Describe(unexpected)}");
            return;
        }

        if (diagnostics.Length > 0)
            return;

        // The parser does not check the content of the markup declarations of the internal subset, nor the replacement text
        // of the entities, so the errors inside them are System.Xml's alone
        if (tree.GetRoot().DescendantNodes().Any(node => node is XmlDocumentTypeSyntax))
            return;

        // XML 1.0 (Fifth Edition) allows any 1.x version, which System.Xml rejects
        if (error.Contains("Version number", StringComparison.Ordinal))
            return;

        // XML 1.0 (section 2.10) lets a processor ignore a value of xml:space other than default and preserve
        if (error.Contains("is an invalid xml:space value", StringComparison.Ordinal))
            return;

        FuzzAssert.Fail($"System.Xml rejects the document ({error}) but the parser reports nothing");
    }

    /// <summary>
    /// The places where the parser follows the specifications and System.Xml does not, as the readme of the library and
    /// XmlSyntaxTreeTests.MalformedDocumentsSystemXmlAccepts list them: System.Xml reading a string never looks at the
    /// encoding name, and accepts an element name with the <c>xmlns</c> prefix. It also accepts a version that only starts
    /// like <c>1.0</c>, such as <c>version="1.0  x"</c>, where XML 1.0 requires <c>1.</c> followed by digits.
    /// </summary>
    private static bool IsKnownDivergence(Diagnostic diagnostic)
        => diagnostic.Message.EndsWith("is not a valid encoding name.", StringComparison.Ordinal)
        || diagnostic.Message.EndsWith("is not a valid XML version.", StringComparison.Ordinal)
        || diagnostic.Message.Equals("An element name cannot use the 'xmlns' prefix.", StringComparison.Ordinal);

    /// <summary>
    /// System.Xml reads names with the character classes of XML 1.0 (Fourth Edition) and none outside the basic plane, but
    /// the parser follows the <c>NameStartChar</c> and <c>NameChar</c> productions of the Fifth Edition, which accept more:
    /// <c>&lt;a&#x7DE;/&gt;</c> is a well-formed document that System.Xml rejects. Each character only the Fifth Edition
    /// accepts is replaced, wherever it appears, by one of the same production that both accept and that the text does not
    /// use. The replacement is one-to-one, so names that differ still differ, and outside a name both are character data,
    /// so System.Xml still judges everything else in the document.
    /// </summary>
    /// <returns>The text to give System.Xml, or <see langword="null"/> when there are not enough characters to stand in.</returns>
    private static string? ReplaceFifthEditionNameCharacters(string text)
    {
        StringBuilder? result = null;
        Dictionary<Rune, char>? replacements = null;
        HashSet<char>? usedCharacters = null;
        var nextStartCharacter = 0x4E00; // The CJK ideographs are name start characters in both editions
        var nextNameCharacter = 0;

        var index = 0;
        while (index < text.Length)
        {
            if (Rune.DecodeFromUtf16(text.AsSpan(index), out var rune, out var length) is not OperationStatus.Done || rune.Value < 0x80 || !IsFifthEditionOnly(rune, out var isStartCharacter))
            {
                result?.Append(text, index, length);
                index += length;
                continue;
            }

            result ??= new StringBuilder(text.Length).Append(text, 0, index);
            replacements ??= [];
            usedCharacters ??= [.. text];
            if (!replacements.TryGetValue(rune, out var replacement))
            {
                if (isStartCharacter)
                {
                    while (nextStartCharacter <= 0xFFFF && (usedCharacters.Contains((char)nextStartCharacter) || !IsNameStartCharacterInBothEditions((char)nextStartCharacter)))
                    {
                        nextStartCharacter++;
                    }

                    if (nextStartCharacter > 0xFFFF)
                        return null;

                    replacement = (char)nextStartCharacter++;
                }
                else
                {
                    while (nextNameCharacter < NameOnlyCharacters.Length && usedCharacters.Contains(NameOnlyCharacters[nextNameCharacter]))
                    {
                        nextNameCharacter++;
                    }

                    if (nextNameCharacter == NameOnlyCharacters.Length)
                        return null;

                    replacement = NameOnlyCharacters[nextNameCharacter++];
                }

                replacements.Add(rune, replacement);
            }

            result.Append(replacement);
            index += length;
        }

        return result?.ToString() ?? text;

        static bool IsFifthEditionOnly(Rune rune, out bool isStartCharacter)
        {
            isStartCharacter = SyntaxFacts.IsNameStartCharacter(rune);
            if (isStartCharacter)
                return !rune.IsBmp || !IsNameStartCharacterInBothEditions((char)rune.Value);

            return SyntaxFacts.IsNameCharacter(rune) && (!rune.IsBmp || !XmlConvert.IsNCNameChar((char)rune.Value));
        }
    }

    private static bool IsNameStartCharacterInBothEditions(char value) => XmlConvert.IsStartNCNameChar(value) && SyntaxFacts.IsNameStartCharacter(new Rune(value));

    private static string? ReadWithXmlReader(string text)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(text), ReaderSettings);
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    _ = reader.MoveToFirstAttribute();
                }
            }

            return null;
        }
        catch (XmlException ex)
        {
            return ex.Message;
        }
    }

    private static string Describe(IEnumerable<Diagnostic> diagnostics)
        => string.Join(", ", diagnostics.Select(diagnostic => $"{diagnostic.Id} at {diagnostic.Location.SourceSpan}: {diagnostic.Message}"));

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        string[] documents =
        [
            "<root><item version='1.0.0' /></root>",
            "<?xml version=\"1.0\" encoding=\"utf-8\" standalone=\"yes\"?>\n<!-- comment -->\n<root>\n  <book id = '1' lang=\"en\">Title &amp; &lt;more&gt; &#x41;&#66;</book>\n  <![CDATA[ <raw> & ]]>\n  <?pi some data?>\n</root>\n",
            "<root xmlns:pkg='urn:test' xmlns='urn:default'><pkg:item pkg:version='1.0.0' xml:lang='en' /></root>",
            "<!DOCTYPE root [\n  <!ELEMENT root ANY>\n  <!ATTLIST root a CDATA #IMPLIED>\n  <!ENTITY e \"entity text\">\n  <!ENTITY % p \"x\">\n]>\n<root a='&e;'>&e;</root>",
            "<!DOCTYPE html SYSTEM \"about:legacy-compat\"><html><body/></html>",
            "<root>\n  <item>\n</root>",
            "<a><b></a></b>",
            "<a b='1' b='2' c=\"<\" d=unquoted e></a>",
            "<a>&undeclared; & &#0; &#xFFFE; ]]></a>",
            "<?xml version=\"1.1\"?><a/>",
            "<?xml version=\"1.0\" encoding=\"8bit\"?><a/>",
            "<xmlns:a/>",
            "<p:a xmlns:p='urn:p' xmlns:q='urn:p' p:x='1' q:x='2'/>",
            "",
            "text<a/>",
            "<a/><b/>",
            "<!-- a -- b --><a/>",
            "<a><!-- unterminated",
            "<a><![CDATA[ unterminated",
            "<?xml version=\"1.0\"?><?xml version=\"1.0\"?><a/>",
            "\uFEFF<a>\r\n\t<b attr=\"line\nbreak\">&#x10FFFF;</b>\r</a>",
            "<a><b><c><d><e><f><g><h><i><j>deep</j></i></h></g></f></e></d></c></b></a>",
            "<a><b c=1/><d></a>",
            "<!DOCTYPE r [<!ENTITY e SYSTEM 'chapter1.xml'><!ENTITY a \"<b/>\"><!ATTLIST i k CDATA 'def'>]><r t='&a;'><p>1 &a; 2</p><i/>&e;</r>",
            "<!DOCTYPE a SYSTEM 'x\"y'><a><b/></a>",
            "<xs:s xmlns:xs='u' xmlns='u'><xs:e type='xs:string' xs:x='1'/><p:c xmlns:p='u'/></xs:s>",
            "<a>&#32;<c/>&#160;</a>",
            "<a>&#10;<?p d?><!--c--></a>",
            "<a xml:lang='en' xmlns:p='u' xmlns='v' x='1'>x<![CDATA[y]]>z<b></b><c xml:space='preserve'> <d/></c></a>",
            "<?xml version='1.0' encoding='iso-8859-1'?>\n<a>1</a>\n",
            "<!DOCTYPE a SYSTEM \"x><root b=\"1\">1</root>",
            "<!DOCTYPE a [ <!ENTITY e 'x'> ><root>1</root>",
            "<!DOCTYPE a [garbage<!FOO><!-- a -- b --><?p:q d?>%p;] foo><a/>",
            "<!DOCTYPE a:b:c PUBLIC '{' 'y' 'z'><a/>",
            "<r xmlns:xml='http://www.w3.org/XML/1998/namespace' xmlns:p='u'><a xmlns:xml=\"http://www.w3.org/XML/1998/namespace\"/></r>",
            "<a xmlns='u' xmlns:p='v'><b xmlns='' xmlns:q='w'/></a>",
            "<a xmlns:p='u'><p:a xmlns:q='u'><b xmlns:p='v' p:x='1' q:x='2'/></b></p:a><p:c/></a>",

            // Deeper than a recursive walk of a small stack can go, with a namespace declared at the top and used at the bottom
            "<a xmlns:p='urn:p'>" + string.Concat(Enumerable.Repeat("<a>", 999)) + "<p:b>deep</p:b>" + string.Concat(Enumerable.Repeat("</a>", 1_000)),
        ];

        for (var i = 0; i < documents.Length; i++)
        {
            yield return FuzzSeed.FromText(FormattableString.Invariant($"document-{i}"), documents[i]);
        }
    }

    private sealed class CountingWalker() : XmlSyntaxWalker(SyntaxWalkerDepth.Trivia)
    {
        public int TokenCount { get; private set; }

        public int TriviaCount { get; private set; }

        public override void VisitToken(SyntaxToken token)
        {
            TokenCount++;
            base.VisitToken(token);
        }

        public override void VisitTrivia(SyntaxTrivia trivia) => TriviaCount++;
    }
}
