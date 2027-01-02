using Meziantou.Framework.WebPlatform.XPath;

namespace Meziantou.Framework.WebPlatform.Tests.XPath;

public sealed class XPathExpressionRewriterTests
{
    private const string H = XPathExpressionRewriter.HtmlPrefix + ":";
    private const string F = XPathExpressionRewriter.FunctionPrefix + ":";
    private const string AttributeMatch = XPathExpressionRewriter.FunctionPrefix + ":" + XPathExpressionRewriter.AttributeFunctionName;

    [Theory]
    // Element name tests use the HTML namespace and are lowercased
    [InlineData("div", H + "div")]
    [InlineData("DIV", H + "div")]
    [InlineData("//Div/Span", "//" + H + "div/" + H + "span")]
    [InlineData("/html/body", "/" + H + "html/" + H + "body")]
    [InlineData("child::p", "child::" + H + "p")]
    [InlineData("descendant-or-self::P", "descendant-or-self::" + H + "p")]
    [InlineData("following-sibling :: p", "following-sibling :: " + H + "p")]
    [InlineData("ancestor::div[1]", "ancestor::" + H + "div[1]")]
    [InlineData("self::div", "self::" + H + "div")]
    [InlineData("a|b", H + "a|" + H + "b")]
    [InlineData("count(//li)", "count(//" + H + "li)")]
    [InlineData("string-length(a)", "string-length(" + H + "a)")]
    [InlineData("concat(a, b)", F + "concat(" + H + "a, " + H + "b)")]
    [InlineData("//ul[li]", "//" + H + "ul[" + H + "li]")]
    [InlineData("//x-foo", "//" + H + "x-foo")]
    [InlineData("//a.b", "//" + H + "a.b")]
    [InlineData("//caf\U000000E9", "//" + H + "caf\U000000E9")]
    public void ElementNameTests(string expression, string expected) => Assert.Equal(expected, XPathExpressionRewriter.Rewrite(expression));

    [Theory]
    // Lowercase attribute names keep their meaning; others use the case-insensitive function
    [InlineData("@id", "@id")]
    [InlineData("attribute::id", "attribute::id")]
    [InlineData("@ID", "@*[" + AttributeMatch + "('ID')]")]
    [InlineData("attribute::viewBox", "attribute::*[" + AttributeMatch + "('viewBox')]")]
    [InlineData("attribute :: Title", "attribute :: *[" + AttributeMatch + "('Title')]")]
    [InlineData("//div[@Title='x']", "//" + H + "div[@*[" + AttributeMatch + "('Title')]='x']")]
    [InlineData("@*", "@*")]
    public void AttributeNameTests(string expression, string expected) => Assert.Equal(expected, XPathExpressionRewriter.Rewrite(expression));

    [Theory]
    // Prefixed name tests, node type tests, function names and namespace axis are not rewritten
    [InlineData("//svg:path")]
    [InlineData("//svg:*")]
    [InlineData("@xlink:href")]
    [InlineData("//*")]
    [InlineData("text()")]
    [InlineData("node()")]
    [InlineData("comment()")]
    [InlineData("processing-instruction('x')")]
    [InlineData("//text() | //comment()")]
    [InlineData("namespace::svg")]
    [InlineData("string-length('abc')")]
    [InlineData("normalize-space( 'abc' )")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("../*")]
    [InlineData("1 + 2")]
    [InlineData("1.5 * .5")]
    [InlineData("$var")]
    [InlineData("$p:var")]
    public void UnchangedExpressions(string expression) => Assert.Equal(expression, XPathExpressionRewriter.Rewrite(expression));

    [Theory]
    // Literals are not rewritten
    [InlineData("'div'")]
    [InlineData("\"DIV\"")]
    [InlineData("starts-with('a b', \"c'd\")")]
    [InlineData("'unterminated")]
    public void Literals(string expression) => Assert.Equal(expression, XPathExpressionRewriter.Rewrite(expression));

    [Theory]
    // An NCName after an operand is an operator name; after an operator it is a name test
    [InlineData("div div div", H + "div div " + H + "div")]
    [InlineData("mod mod mod", H + "mod mod " + H + "mod")]
    [InlineData("and and or", H + "and and " + H + "or")]
    [InlineData("1 div 2", "1 div 2")]
    [InlineData("5 mod 2", "5 mod 2")]
    [InlineData("//a[@b and @c or @d]", "//" + H + "a[@b and @c or @d]")]
    [InlineData("//a[1] | //b", "//" + H + "a[1] | //" + H + "b")]
    [InlineData("count(a) div count(b)", "count(" + H + "a) div count(" + H + "b)")]
    [InlineData("(a)[1]", "(" + H + "a)[1]")]
    [InlineData("a/../b", H + "a/../" + H + "b")]
    [InlineData("a = b", H + "a = " + H + "b")]
    [InlineData("a != b", H + "a != " + H + "b")]
    [InlineData("a<=b", H + "a<=" + H + "b")]
    [InlineData("-a", "-" + H + "a")]
    public void OperatorNames(string expression, string expected) => Assert.Equal(expected, XPathExpressionRewriter.Rewrite(expression));

    [Theory]
    // '*' is a name test after an operator, and the multiply operator after an operand
    [InlineData("* * *")]
    [InlineData("2 * 3")]
    [InlineData("count(*) * 2")]
    [InlineData("@* | *")]
    public void Star(string expression) => Assert.Equal(expression, XPathExpressionRewriter.Rewrite(expression));

    [Fact]
    public void MultiplyFollowedByNameTest() => Assert.Equal("2 * " + H + "a", XPathExpressionRewriter.Rewrite("2 * a"));

    [Theory]
    [InlineData("concat ('a', translate(b, 'c', 'd'))", F + "concat ('a', " + F + "translate(b, 'c', 'd'))")]
    [InlineData("//a[contains(@b, 'c')]", "//a[boolean(" + F + "contains(@b, 'c'))]")]
    [InlineData("//a[ substring-before(@b, '(]') ][1]", "//a[ string(" + F + "substring-before(@b, '(]')) ][1]")]
    [InlineData("a[1 = 1 and contains(@b, 'c')]", "a[1 = 1 and " + F + "contains(@b, 'c')]")]
    [InlineData("concat | contains/translate", "concat | contains/translate")]
    [InlineData("starts-with(a, normalize-space(b))", "starts-with(a, normalize-space(b))")]
    public void StringFunctions(string expression, string expected) => Assert.Equal(expected, XPathExpressionRewriter.Rewrite(expression, isHtml: false));

    [Theory]
    [InlineData("following-sibling::p[1]", F + "following-sibling-at(.,1,'p')/self::node()")]
    [InlineData("//h2 / following-sibling :: * [ 2 ] [self::p]/a", F + "following-sibling-at(//h2 ,2,'*')/self::node() [self::p]/a")]
    [InlineData("//h2//preceding-sibling::text()[1]", F + "preceding-sibling-at(//h2//.,1,'text()')/self::node()")]
    [InlineData("1 + count(a[b]/following-sibling::p[1]) + b", "1 + count(" + F + "following-sibling-at(a[b],1,'p')/self::node()) + b")]
    [InlineData("a | (b)[1]/following-sibling::p[1]/following-sibling::node ( ) [1]", "a | " + F + "following-sibling-at(" + F + "following-sibling-at((b)[1],1,'p')/self::node(),1,'node()')/self::node()")]
    [InlineData("a[following-sibling::p[1]/b]/following-sibling::c[1]", F + "following-sibling-at(a[" + F + "following-sibling-at(.,1,'p')/self::node()/b],1,'c')/self::node()")]
    [InlineData("/following-sibling::p[1]", "/following-sibling::p[1]")]
    [InlineData("//following-sibling::p[1]", F + "following-sibling-at(//.,1,'p')/self::node()")]
    [InlineData("1 div/a/following-sibling::p[1]", "1 div " + F + "following-sibling-at(/a,1,'p')/self::node()")]
    [InlineData("a/following-sibling::p", "a/following-sibling::p")]
    [InlineData("a/following-sibling::p[b]", "a/following-sibling::p[b]")]
    [InlineData("a/following-sibling::p[1 + 1]", "a/following-sibling::p[1 + 1]")]
    [InlineData("a/following-sibling::p[1.5]", "a/following-sibling::p[1.5]")]
    [InlineData("a/following-sibling::x:p[1]", "a/following-sibling::x:p[1]")]
    [InlineData("a/following-sibling::x:*[1]", "a/following-sibling::x:*[1]")]
    [InlineData("a/following::p[1]", "a/following::p[1]")]
    public void SiblingPositions(string expression, string expected) => Assert.Equal(expected, XPathExpressionRewriter.Rewrite(expression, isHtml: false));

    [Fact]
    public void SiblingPosition_OfAnHtmlElementName() => Assert.Equal(F + "preceding-html-sibling-at(" + H + "a,1,'p')/self::node()", XPathExpressionRewriter.Rewrite("A/preceding-sibling::P[1]"));

    [Theory]
    [InlineData("//a//b", F + "descendants(//a,'b')")]
    [InlineData("//a // * / c", F + "descendants(//a ,'*')/ c")]
    [InlineData("//a//b//text()", F + "descendants(" + F + "descendants(//a,'b'),'text()')")]
    [InlineData("//a/b//c | //d", F + "descendants(//a/b,'c')| //d")]
    [InlineData("1 div//a//b", "1 div " + F + "descendants(//a,'b')")]
    [InlineData("(//a)[1]//b", F + "descendants((//a)[1],'b')")]
    [InlineData("a/ancestor::*//b", F + "descendants(a/ancestor::*,'b')")]
    [InlineData("//a//b[@c]", F + "descendants(//a,'b')/self::node()[@c]")]
    [InlineData("//a//b[@c = ']'] [not(d)]/e", F + "descendants(//a,'b')/self::node()[@c = ']'] [not(d)]/e")]
    [InlineData("//a//b[starts-with(@c, 'x)')][text() = 'd']", F + "descendants(//a,'b')/self::node()[starts-with(@c, 'x)')][text() = 'd']")]
    [InlineData("a[.//b//c]", "a[" + F + "descendants(.//b,'c')/self::node()]")]
    [InlineData("//a//@b", F + "descendants-or-self(//a)/@b")]
    [InlineData("//a//..", F + "descendants-or-self(//a)/..")]
    [InlineData("//a//b[1]", F + "descendants-or-self(//a)/b[1]")]
    [InlineData("//a//b[ last() ]", F + "descendants-or-self(//a)/b[ last() ]")]
    // The nodes are not inside each other
    [InlineData("a//b", "a//b")]
    [InlineData("/a/b//c", "/a/b//c")]
    [InlineData(".//a", ".//a")]
    // The predicates may depend on the position
    [InlineData("//a//b[@c + 1]", "//a//b[@c + 1]")]
    [InlineData("//a//b[@c][1]", "//a//b[@c][1]")]
    [InlineData("//a//b[string-length(@c)]", "//a//b[string-length(@c)]")]
    [InlineData("//a//b[not(position() = 1)]", "//a//b[not(position() = 1)]")]
    [InlineData("//a//b[.-1]", "//a//b[.-1]")]
    [InlineData("//a//b[c -1]", "//a//b[c -1]")]
    [InlineData("//a//b[-c]", "//a//b[-c]")]
    [InlineData("//a//b[--1]", "//a//b[--1]")]
    [InlineData("//a//b[c-d]", F + "descendants(//a,'b')/self::node()[c-d]")]
    [InlineData("//a//b[.]", F + "descendants(//a,'b')/self::node()[.]")]
    [InlineData("//a//b[@c", "//a//b[@c")]
    // The namespaces are resolved when the expression is compiled, and the other axes are not replaced
    [InlineData("//a//x:b", "//a//x:b")]
    [InlineData("//a//x:*", "//a//x:*")]
    [InlineData("//a//descendant::b", "//a//descendant::b")]
    [InlineData("//a//descendant ::b", "//a//descendant ::b")]
    [InlineData("//a//b [1]", F + "descendants-or-self(//a)/b [1]")]
    public void Descendants(string expression, string expected) => Assert.Equal(expected, XPathExpressionRewriter.Rewrite(expression, isHtml: false));

    [Fact]
    public void Descendants_OfAnHtmlElementName() => Assert.Equal(F + "html-descendants(//" + H + "a,'b')", XPathExpressionRewriter.Rewrite("//A//B"));

    [Theory]
    [InlineData("count(preceding-sibling::p)", F + "count-preceding-siblings('p')")]
    [InlineData("a[count ( following-sibling :: node ( ) ) = 1]", "a[" + F + "count-following-siblings('node()') = 1]")]
    [InlineData("a[count(preceding-sibling::*)]", "a[number(" + F + "count-preceding-siblings('*'))]")]
    [InlineData("a[(count(preceding-sibling::*))][b]", "a[(number(" + F + "count-preceding-siblings('*')))][b]")]
    [InlineData("count(preceding-sibling::p[1])", "count(" + F + "preceding-sibling-at(.,1,'p')/self::node())")]
    [InlineData("count(preceding-sibling::p[a])", "count(preceding-sibling::p[a])")]
    [InlineData("count(preceding-sibling::p/a)", "count(preceding-sibling::p/a)")]
    [InlineData("count(preceding-sibling::p | a)", "count(preceding-sibling::p | a)")]
    [InlineData("count(preceding-sibling::x:p)", "count(preceding-sibling::x:p)")]
    [InlineData("count(../preceding-sibling::p)", "count(../preceding-sibling::p)")]
    [InlineData("count(preceding::p)", "count(preceding::p)")]
    [InlineData("sum(preceding-sibling::p)", "sum(preceding-sibling::p)")]
    public void SiblingCounts(string expression, string expected) => Assert.Equal(expected, XPathExpressionRewriter.Rewrite(expression, isHtml: false));

    [Fact]
    public void SiblingCount_OfAnHtmlElementName() => Assert.Equal(H + "a[" + F + "count-following-html-siblings('p') < 2]", XPathExpressionRewriter.Rewrite("A[count(following-sibling::P) < 2]"));

    // The location steps of a pattern of XSLT cannot be functions
    [Theory]
    [InlineData("//a//b")]
    [InlineData("a[count(preceding-sibling::p) = 1]")]
    public void Patterns_KeepTheLocationSteps(string expression) => Assert.Equal(expression, XPathExpressionRewriter.Rewrite(expression, isHtml: false, replaceSiblingSteps: false));

    [Fact]
    public void WhitespaceIsPreserved() => Assert.Equal("\t//" + H + "a\r\n[ @b ]", XPathExpressionRewriter.Rewrite("\t//a\r\n[ @b ]"));

    [Fact]
    public void FunctionNameFollowedByWhitespace() => Assert.Equal("count (//" + H + "a)", XPathExpressionRewriter.Rewrite("count (//a)"));

    [Theory]
    [InlineData("//a[//b]", "//a[boolean(" + F + "constant(0))]", "boolean(//b)")]
    [InlineData("//a[@x and//b or c]", "//a[@x and boolean(" + F + "constant(0))or c]", "boolean(//b)")]
    [InlineData("//a[count( //b )=1]", "//a[" + F + "constant(0)=1]", "count( //b )")]
    [InlineData("//a[not(//b)]", "//a[boolean(" + F + "constant(0))]", "not(//b)")]
    [InlineData("//a[starts-with(., //b)]", "//a[starts-with(., " + F + "constant(0))]", "string(//b)")]
    [InlineData("//a[. = //b[last()]]", "//a[. = " + F + "constant(0)]", "//b[last()]")]
    [InlineData("//a[//b[//c]]", "//a[boolean(" + F + "constant(1))]", "boolean(//c)", "boolean(//b[boolean(" + F + "constant(0))])")]
    [InlineData("//a[//b//c]", "//a[boolean(" + F + "constant(0))]", "boolean(" + F + "descendants(//b,'c')/self::node())")]
    [InlineData("//a[. = //b]", "//a[. = //b]")]
    [InlineData("//a[count(b | //b) = 1]", "//a[count(b | //b) = 1]")]
    [InlineData("count(//a)", "count(//a)")]
    [InlineData("//a/b[c/d]", "//a/b[c/d]")]
    public void Constants(string expression, string expected, params string[] constants)
    {
        var rewritten = XPathExpressionRewriter.RewriteWithNamespaces(expression, isHtml: false, replaceConstants: true);
        Assert.Equal(expected, rewritten.Expression);
        Assert.Equal(constants, rewritten.Constants);
    }
}
