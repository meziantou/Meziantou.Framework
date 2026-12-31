using Microsoft.CodeAnalysis.Testing;
using RemoveValueTagCodeFixProviderType = Meziantou.Framework.TaggedValues.CodeFix.RemoveValueTagCodeFixProvider;

namespace Meziantou.Framework.Tests;

public sealed class InvalidAnnotationRuleTests : TaggedValuesAnalyzerTestBase
{
    [Fact]
    public async Task ReportDiagnostic_ForEmptyTags()
    {
        await VerifyAsync("""
            class Sample
            {
                [{|MFTV0005:ValueTag("")|}] public Guid A { get; set; }
                [{|MFTV0005:ValueTag("OrderId", " ")|}] public Guid B { get; set; }
                [{|MFTV0005:ValueTag|}] public Guid C { get; set; }
                [{|MFTV0005:ValueTag(Key = "")|}] public Dictionary<Guid, Guid> D { get; set; } = [];
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForTheWrongAttributeForm()
    {
        await VerifyAsync("""
            [assembly: {|MFTV0005:ValueTag("OrderId")|}]

            class Sample
            {
                [{|MFTV0005:ValueTag(typeof(Sample), "Id", "OrderId")|}] public Guid Id { get; set; }
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_WhenTheExternalMemberDoesNotExist()
    {
        await VerifyAsync("""
            [assembly: ValueTag(typeof(System.Diagnostics.Process), nameof(System.Diagnostics.Process.Id), "ProcessId")]
            [assembly: {|MFTV0005:ValueTag(typeof(System.Diagnostics.Process), "ProcessId", "ProcessId")|}]
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForKeyAndValueMisuse()
    {
        await VerifyAsync("""
            class Sample
            {
                [{|MFTV0005:ValueTag(Key = "OrderId")|}] public Guid A { get; set; }
                [{|MFTV0005:ValueTag("OrderId")|}] public Dictionary<Guid, Guid> B { get; set; } = [];
                [{|MFTV0005:ValueTag("OrderId", Value = "ProjectId")|}] public Dictionary<Guid, Guid> C { get; set; } = [];
                [ValueTag(Key = "OrderId", Value = "ProjectId")] public IReadOnlyDictionary<Guid, Guid> D { get; set; } = null!;
                [ValueTag(Value = "ProjectId")] public Task<Dictionary<string, Guid>> E { get; set; } = null!;

                [return: {|MFTV0005:ValueTag(Key = "OrderId")|}]
                public Guid M() => Guid.Empty;
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForInvalidOrMisplacedComments()
    {
        await VerifyAsync("""
            class Sample
            {
                Guid {|MFTV0005:/* ValueTag=OrderId */|} _field;

                void M()
                {
                    Guid {|MFTV0005:/* ValueTag= */|} a = Guid.Empty;
                    Guid {|MFTV0005:/* ValueTag OrderId */|} b = Guid.Empty;
                    Guid {|MFTV0005:/* ValueTag Key=A Other=B */|} c = Guid.Empty;
                    Guid d = {|MFTV0005:/* ValueTag=OrderId */|} Guid.Empty;
                    Guid /* ValueTag=OrderId */ e = Guid.Empty;
                    var f = new Tuple<{|MFTV0005:/* ValueTag=OrderId */|} Guid, Guid>(Guid.Empty, Guid.Empty);
                }
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForInvalidOrMisplacedLineComments()
    {
        await VerifyAsync("""
            class Sample
            {
                {|MFTV0005:// ValueTag=OrderId|}
                Guid _field;

                void M()
                {
                    {|MFTV0005:// ValueTag=|}
                    var a = Guid.Empty;
                    {|MFTV0005:// ValueTag=OrderId because it is an order|}
                    var b = Guid.Empty;
                    var c = Guid.Empty; {|MFTV0005:// ValueTag=OrderId|}
                    {|MFTV0005:// ValueTag=OrderId|}
                    Console.WriteLine();
                }
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_OncePerComment_AndNotForTextThatIsNotAComment()
    {
        await VerifyAsync("""
            class ValueTagSample
            {
                const string ValueTagText = "/* ValueTag= */ // ValueTag=";
                Guid {|MFTV0005:/* ValueTag= ValueTag= */|} _field;

                /// <summary>ValueTag=OrderId</summary>
                void M()
                {
                    #region ValueTag=OrderId
                    #endregion
            #if VALUETAG_UNDEFINED
                    Guid /* ValueTag= */ a = Guid.Empty;
            #endif
                }
            }

            {|MFTV0005:// ValueTag=OrderId|}
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForInvalidTypeArgumentComments()
    {
        await VerifyAsync("""
            class Sample
            {
                Dictionary<{|MFTV0005:/* ValueTag=OrderId */|} Guid, Guid> _field = new Dictionary</* ValueTag=OrderId */ Guid, Guid>();

                void M(List<{|MFTV0005:/* ValueTag=OrderId */|} Guid> ids)
                {
                    var a = new Tuple<{|MFTV0005:/* ValueTag=OrderId */|} Guid>(Guid.Empty);
                    var b = new Dictionary<{|MFTV0005:/* ValueTag Key=OrderId */|} Guid, Guid>();
                    var c = Enumerable.Empty<{|MFTV0005:/* ValueTag=OrderId */|} Guid>();
                    var d = new Tuple<Guid, List<{|MFTV0005:/* ValueTag=OrderId */|} Guid>>(Guid.Empty, []);
                    var e = new Dictionary<Guid, List</* ValueTag=OrderId */ Guid>>();
                }
            }
            """);
    }

    [Fact]
    public async Task CodeFix_RemovesTheAttribute()
    {
        await VerifyCodeFixAsync<RemoveValueTagCodeFixProviderType>(
            """
            class Sample
            {
                [{|MFTV0005:ValueTag("")|}]
                public Guid A { get; set; }

                [Obsolete, {|MFTV0005:ValueTag("")|}]
                public Guid B { get; set; }
            }
            """,
            """
            class Sample
            {
                public Guid A { get; set; }

                [Obsolete]
                public Guid B { get; set; }
            }
            """);
    }

    [Fact]
    public async Task CodeFix_RemovesTheComment()
    {
        await VerifyCodeFixAsync<RemoveValueTagCodeFixProviderType>(
            """
            class Sample
            {
                void M()
                {
                    Guid {|MFTV0005:/* ValueTag= */|} a = Guid.Empty;
                }
            }
            """,
            """
            class Sample
            {
                void M()
                {
                    Guid a = Guid.Empty;
                }
            }
            """);
    }

    [Fact]
    public async Task CodeFix_RemovesTheLineComment()
    {
        await VerifyCodeFixAsync<RemoveValueTagCodeFixProviderType>(
            """
            class Sample
            {
                void M()
                {
                    {|MFTV0005:// ValueTag=|}
                    var a = Guid.Empty;
                    var b = Guid.Empty; {|MFTV0005:// ValueTag=OrderId|}
                    var c = Guid.Empty;
                }
            }
            """,
            """
            class Sample
            {
                void M()
                {
                    var a = Guid.Empty;
                    var b = Guid.Empty;
                    var c = Guid.Empty;
                }
            }
            """);
    }

    [Fact]
    public async Task CodeFix_RemovesTheTypeArgumentComment()
    {
        await VerifyCodeFixAsync<RemoveValueTagCodeFixProviderType>(
            """
            class Sample
            {
                void M()
                {
                    var a = new Tuple<Guid, {|MFTV0005:/* ValueTag=OrderId */|} Guid>(Guid.Empty, Guid.Empty);
                }
            }
            """,
            """
            class Sample
            {
                void M()
                {
                    var a = new Tuple<Guid, Guid>(Guid.Empty, Guid.Empty);
                }
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_ForAnInternalAttributeWithTheSameName()
    {
        var test = CreateAnalyzerTest("""
            class Sample
            {
                bool M([Meziantou.Framework.TaggedValues.ValueTag("OrderId")] Guid orderId, [Meziantou.Framework.TaggedValues.ValueTag("ProjectId")] Guid projectId) => {|MFTV0001:orderId == projectId|};
            }
            """);

        // The package reference is replaced by an internal copy of the attribute
        test.TestState.AdditionalReferences.Clear();
        test.TestState.Sources.Add("""
            namespace Meziantou.Framework.TaggedValues
            {
                [System.AttributeUsage(System.AttributeTargets.All, AllowMultiple = true)]
                internal sealed class ValueTagAttribute : System.Attribute
                {
                    public ValueTagAttribute(params string[] tags) { }
                    public string? Key { get; set; }
                    public string? Value { get; set; }
                }
            }
            """);
        test.CompilerDiagnostics = CompilerDiagnostics.None;
        await test.RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task ReportDiagnostic_ForARepeatedKeyInAComment()
    {
        await VerifyAsync("""
            class Sample
            {
                void M()
                {
                    var {|MFTV0005:/* ValueTag Key=OrderId Key=ProjectId */|} map = new Dictionary<Guid, Guid>();
                }
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForKeyAndValueOnTheAssembly()
    {
        await VerifyAsync("""
            [assembly: {|MFTV0005:ValueTag(typeof(System.Diagnostics.Process), nameof(System.Diagnostics.Process.Id), "ProcessId", Key = "ProcessId")|}]
            """);
    }

    // The compiler keeps the order of the source for the arguments of an attribute that does not compile, so the first one is an array
    [Fact]
    public async Task NoException_WhenReorderedArgumentsDoNotCompile()
    {
        var test = CreateAnalyzerTest("""
            [assembly: {|MFTV0005:ValueTag(tags: new[] { "OrderId" }, type: typeof(External), memberName: "Id\ ")|}]

            class External { public Guid Id; }

            class Sample
            {
                [ValueTag("ProjectId")] public Guid ProjectId;

                void M(External external)
                {
                    _ = external.Id == ProjectId;
                }
            }
            """);
        test.CompilerDiagnostics = CompilerDiagnostics.None;
        await test.RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task ReportDiagnostic_ForKeyAndValueOnIndexers()
    {
        await VerifyAsync("""
            class Sample
            {
                [{|MFTV0005:ValueTag(Key = "OrderId")|}]
                public Guid this[int index] => Guid.Empty;
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_WhenTheCompilationDoesNotReferenceTheAttribute()
    {
        var test = CreateAnalyzerTest("""
            class Sample
            {
                void M()
                {
                    Guid /* ValueTag= */ id = Guid.Empty;
                }
            }
            """);

        // Without the package, the using directive of the test does not compile
        test.TestState.AdditionalReferences.Clear();
        test.CompilerDiagnostics = CompilerDiagnostics.None;
        await test.RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task NoCodeFix_WhenTheAnnotationCannotBeRemoved()
    {
        await VerifyCodeFixAsync<RemoveValueTagCodeFixProviderType>(
            """
            [assembly: {|MFTV0005:ValueTag(typeof(System.Diagnostics.Process), "ProcessId", "ProcessId")|}]
            """,
            """
            [assembly: {|MFTV0005:ValueTag(typeof(System.Diagnostics.Process), "ProcessId", "ProcessId")|}]
            """);
    }

    [Theory]
    [InlineData("/* ValueTag */")]
    [InlineData("/* ValueTag Key */")]
    [InlineData("/* ValueTag Key=OrderId, Value= */")]
    public async Task ReportDiagnostic_ForIncompleteComments(string comment)
    {
        await VerifyAsync($$"""
            class Sample
            {
                void M()
                {
                    var {|MFTV0005:{{comment}}|} map = new Dictionary<Guid, Guid>();
                }
            }
            """);
    }

    [Fact]
    public async Task CodeFix_RemovesTheCommentAtTheEndOfALine()
    {
        await VerifyCodeFixAsync<RemoveValueTagCodeFixProviderType>(
            """
            class Sample
            {
                void M()
                {
                    var id = Guid.Empty; {|MFTV0005:/* ValueTag=OrderId */|}
                }
            }
            """,
            """
            class Sample
            {
                void M()
                {
                    var id = Guid.Empty;
                }
            }
            """);
    }

    [Theory]
    [InlineData("// ValueTag is not used here because the id comes from another system")]
    [InlineData("/* ValueTag attributes cannot be applied to locals */")]
    public async Task NoDiagnostic_ForProseThatStartsWithValueTag(string comment)
    {
        await VerifyAsync($$"""
            class Sample
            {
                void M()
                {
                    {{comment}}
                    var id = Guid.Empty;
                }
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForTheFieldTargetOfAProperty()
    {
        await VerifyAsync("""
            class Sample
            {
                [field: {|MFTV0005:ValueTag("OrderId")|}]
                public Guid Id { get; set; }
            }

            record Order([field: {|MFTV0005:ValueTag("OrderId")|}] Guid Id);
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForCommentsThatAnotherCommentOverrides()
    {
        await VerifyAsync("""
            class Sample
            {
                void M()
                {
                    /* ValueTag=OrderId */ Guid {|MFTV0005:/* ValueTag=ProjectId */|} a = Guid.Empty;
                    /* ValueTag=OrderId */ Guid /* ValueTag=OrderId */ b = Guid.Empty;
                    {|MFTV0005:// ValueTag=OrderId|}
                    Guid c /* ValueTag=ProjectId */ = Guid.Empty;
                    // ValueTag=OrderId
                    Guid d = Guid.Empty, e /* ValueTag=ProjectId */ = Guid.Empty;
                }
            }
            """);
    }

    [Fact]
    public async Task CodeFix_RemovesAdjacentCommentsInOnePass()
    {
        await VerifyCodeFixAsync<RemoveValueTagCodeFixProviderType>(
            """
            class Sample
            {
                void M()
                {
                    {|MFTV0005:// ValueTag=A B|}
                    {|MFTV0005:// ValueTag=C D|}
                    Guid a = Guid.Empty;
                }
            }
            """,
            """
            class Sample
            {
                void M()
                {
                    Guid a = Guid.Empty;
                }
            }
            """);
    }

    [Fact]
    public async Task CodeFix_RemovesABlockCommentOnItsOwnLine()
    {
        await VerifyCodeFixAsync<RemoveValueTagCodeFixProviderType>(
            """
            class Sample
            {
                void M()
                {
                    {|MFTV0005:/* ValueTag=A B */|}
                    Guid a = Guid.Empty;
                }
            }
            """,
            """
            class Sample
            {
                void M()
                {
                    Guid a = Guid.Empty;
                }
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_ForTagsInACollectionExpression()
    {
        await VerifyAsync("""
            [assembly: ValueTag(typeof(External), "Id", ["OrderId"])]
            [assembly: ValueTag(tags: new[] { "OrderId" }, type: typeof(External), memberName: "Other")]
            [assembly: {|MFTV0005:ValueTag(tags: new[] { "OrderId" }, type: typeof(External), memberName: "Missing")|}]

            class External { public Guid Id; public Guid Other; }

            class Sample
            {
                [ValueTag(["OrderId"])] public Guid OrderId;
                [ValueTag(tags: ["OrderId", "InvoiceId"])] public Guid Either;
                [ValueTag("ProjectId")] public Guid ProjectId;
                [{|MFTV0005:ValueTag([])|}] public Guid Empty;
                [{|MFTV0005:ValueTag([""])|}] public Guid Blank;

                void M(External external)
                {
                    _ = {|MFTV0001:OrderId == ProjectId|};
                    _ = {|MFTV0001:Either == ProjectId|};
                    _ = {|MFTV0001:external.Id == ProjectId|};
                    _ = {|MFTV0001:external.Other == ProjectId|};
                }
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForTheAttributesOfAnAccessor()
    {
        await VerifyAsync("""
            class Sample
            {
                public Guid OrderId { [return: {|MFTV0005:ValueTag("OrderId")|}] get; [param: {|MFTV0005:ValueTag("OrderId")|}] set; }

                public Guid this[int index] { [return: {|MFTV0005:ValueTag("OrderId")|}] get => Guid.Empty; }
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForKeyAndValueMisuse_OnEveryReturnValue()
    {
        await VerifyAsync("""
            [return: {|MFTV0005:ValueTag(Key = "OrderId")|}]
            delegate Guid Loader();

            [return: ValueTag(Key = "OrderId")]
            delegate Dictionary<Guid, string> MapLoader();

            class Sample
            {
                [return: {|MFTV0005:ValueTag(Key = "OrderId")|}]
                public static Sample operator +(Sample left, Sample right) => left;

                [return: {|MFTV0005:ValueTag(Key = "OrderId")|}]
                public static explicit operator int(Sample value) => 0;

                void M()
                {
                    [return: {|MFTV0005:ValueTag(Key = "OrderId")|}] Guid Local() => Guid.Empty;
                    [return: ValueTag(Key = "OrderId")] Dictionary<Guid, string> Map() => [];
                    _ = Local();
                    _ = Map();

                    var lambda = [return: {|MFTV0005:ValueTag(Key = "OrderId")|}] () => Guid.Empty;
                }
            }
            """);
    }

    [Fact]
    public async Task BlockCommentsOnTheLineOfTheStatementTagTheVariables()
    {
        await VerifyAsync("""
            class Sample
            {
                void Braces([ValueTag("ProjectId")] Guid projectId) { /* ValueTag=OrderId */ Guid id = Guid.NewGuid(); _ = {|MFTV0001:id == projectId|}; }

                void Statements([ValueTag("ProjectId")] Guid projectId, int value)
                {
                    _ = projectId; /* ValueTag=OrderId */ Guid a = Guid.NewGuid(), b = Guid.NewGuid();
                    _ = {|MFTV0001:a == projectId|};
                    _ = {|MFTV0001:b == projectId|};

                    switch (value)
                    {
                        case 1: /* ValueTag=OrderId */ var c = Guid.NewGuid();
                            _ = {|MFTV0001:c == projectId|};
                            break;
                    }

                    _ = projectId; {|MFTV0005:/* ValueTag=OrderId */|}
                    Guid d = Guid.NewGuid();
                    _ = d == projectId;

                    _ = projectId; {|MFTV0005:/* ValueTag=OrderId */|} _ = projectId;
                    _ = projectId; {|MFTV0005:/* ValueTag=OrderId */|} // comment
                    Guid e = Guid.NewGuid();
                    _ = e == projectId;
                }
            }
            """);
    }

    [Fact]
    public async Task CodeFix_KeepsTheDocumentationAndTheCommentsOfTheMember()
    {
        await VerifyCodeFixAsync<RemoveValueTagCodeFixProviderType>(
            """
            public class Order
            {
                /// <summary>Gets the customer of the order.</summary>
                [{|MFTV0005:ValueTag("")|}]
                public Guid CustomerId { get; set; }

                // Do not rename, used by the import tool
                [{|MFTV0005:ValueTag("")|}] // see the import page
                public Guid Reference { get; set; }

                // Comment
                [{|MFTV0005:ValueTag("")|}] /* kept */ public Guid SameLine { get; set; }

                [Obsolete]
                // Between
                [{|MFTV0005:ValueTag("")|}]
                // After
                public Guid Between { get; set; }

                #region Ids
                [{|MFTV0005:ValueTag("")|}]
                #endregion
                [Obsolete] [{|MFTV0005:ValueTag("")|}]
                public Guid Region { get; set; }

                /// <summary>Two attributes.</summary>
                [{|MFTV0005:ValueTag("")|}]
                // First
                [{|MFTV0005:ValueTag("")|}] // Second
                public Guid Two { get; set; }

                [Obsolete, /* a */ {|MFTV0005:ValueTag("")|}]
                public Guid List { get; set; }

                [{|MFTV0005:ValueTag("")|}, Obsolete]
                public Guid First { get; set; }

                void Load([{|MFTV0005:ValueTag("")|}] Guid a, /* b */ [{|MFTV0005:ValueTag("")|}] Guid b) { }
            }
            """,
            """
            public class Order
            {
                /// <summary>Gets the customer of the order.</summary>
                public Guid CustomerId { get; set; }

                // Do not rename, used by the import tool
                // see the import page
                public Guid Reference { get; set; }

                // Comment
                /* kept */ public Guid SameLine { get; set; }

                [Obsolete]
                // Between
                // After
                public Guid Between { get; set; }

                #region Ids
                #endregion
                [Obsolete]
                public Guid Region { get; set; }

                /// <summary>Two attributes.</summary>
                // First
                // Second
                public Guid Two { get; set; }

                [Obsolete /* a */]
                public Guid List { get; set; }

                [Obsolete]
                public Guid First { get; set; }

                void Load(Guid a, /* b */ Guid b) { }
            }
            """);
    }

    [Fact]
    public async Task CodeFix_KeepsTheDocumentationWhenTheAttributeIsRedundant()
    {
        await VerifyCodeFixAsync<RemoveValueTagCodeFixProviderType>(
            """
            public class Order
            {
                /// <summary>Gets the customer of the order.</summary>
                [{|MFTV0007:ValueTag("CustomerId")|}]
                public Guid CustomerId { get; set; }

                /// <summary>Gets the project of the order.</summary>
                [{|MFTV0007:ValueTag("ProjectId")|}]
                public Guid ProjectId { get; set; }
            }
            """,
            """
            public class Order
            {
                /// <summary>Gets the customer of the order.</summary>
                public Guid CustomerId { get; set; }

                /// <summary>Gets the project of the order.</summary>
                public Guid ProjectId { get; set; }
            }
            """, inferTagsFromNames: true);
    }

    [Fact]
    public async Task CodeFix_DoesNotJoinTheTokensAroundTheComment()
    {
        await VerifyCodeFixAsync<RemoveValueTagCodeFixProviderType>(
            """
            class Sample
            {
                Guid{|MFTV0005:/* ValueTag=A */|}_field;

                int M(int x)
                {
                    if (x is 0)
                        return {|MFTV0005:/* ValueTag=A */|}x;

                    x = x -{|MFTV0005:/* ValueTag=A */|}-x;
                    x = {|MFTV0005:/* ValueTag=A */|}(x);
                    return{|MFTV0005:/* ValueTag=A */|}{|MFTV0005:/* ValueTag=B */|}x;
                }
            }
            """,
            """
            class Sample
            {
                Guid _field;

                int M(int x)
                {
                    if (x is 0)
                        return x;

                    x = x - -x;
                    x = (x);
                    return x;
                }
            }
            """);
    }

        [Fact]
        public async Task CodeFix_KeepsTheLayoutAroundTheRemovedAnnotation()
        {
            await VerifyCodeFixAsync<RemoveValueTagCodeFixProviderType>(
                """
                public class Order
                {
                    [
                        {|MFTV0005:ValueTag("")|}, // First
                        Obsolete
                    ]
                    public Guid First { get; set; }

                    [Obsolete, {|MFTV0005:ValueTag("")|}, System.ComponentModel.DataAnnotations.Key]
                    public Guid Middle { get; set; }

                    [Obsolete,
                #if true
                    {|MFTV0005:ValueTag("")|}
                #endif
                    ]
                    public Guid Directives { get; set; }

                    {|MFTV0005:/* ValueTag=A */|}Guid _indented;

                    Guid _beforePunctuation {|MFTV0005:/* ValueTag=A */|}{|MFTV0005:/* ValueTag=B */|};
                }
                """,
                """
                public class Order
                {
                    [
                        // First
                        Obsolete
                    ]
                    public Guid First { get; set; }

                    [Obsolete, System.ComponentModel.DataAnnotations.Key]
                    public Guid Middle { get; set; }

                    [Obsolete
                #if true
                #endif
                    ]
                    public Guid Directives { get; set; }

                    Guid _indented;

                    Guid _beforePunctuation;
                }
                """);
        }

    [Fact]
    public async Task ReportDiagnostic_ForTheReceiverOfAnExtensionBlock()
    {
        await VerifyAsync("""
            static class Extensions
            {
                extension([{|MFTV0005:ValueTag("")|}] Guid id) { public void Load1() { } }
                extension([{|MFTV0005:ValueTag(Key = "OrderId")|}] Guid id) { public void Load2() { } }
                extension([{|MFTV0005:ValueTag("OrderId")|}] Dictionary<Guid, string> names) { public void Load3() { } }
                extension([ValueTag("OrderId")] Guid id) { public void Load4() { } }
                extension([ValueTag(Key = "OrderId")] Dictionary<Guid, string> names) { public void Load5() { } }
            }
            """);
    }

    [Fact]
    public async Task CodeFix_KeepsTheCommentsAndTheLayoutOfAListWithATrailingComma()
    {
        await VerifyCodeFixAsync<RemoveValueTagCodeFixProviderType>(
            """
            public class Order
            {
                [
                    {|MFTV0005:ValueTag("")|}, // removed
                    Obsolete, // keep me
                ]
                public Guid First { get; set; }

                [
                    Obsolete, // keep 1
                    {|MFTV0005:ValueTag("")|}, // keep 2
                ]
                public Guid Last { get; set; }

                [
                    Obsolete, // keep 1
                    // keep 2
                    {|MFTV0005:ValueTag("")|}, // keep 3
                    System.ComponentModel.DataAnnotations.Key, // keep 4
                ]
                public Guid Middle { get; set; }

                [
                    Obsolete,
                    {|MFTV0005:ValueTag("")|},
                    System.ComponentModel.DataAnnotations.Key,
                ]
                public Guid NoComment { get; set; }

                [
                    Obsolete,
                    {|MFTV0005:ValueTag("")|},
                ]
                public Guid NoCommentLast { get; set; }

                [
                    {|MFTV0005:ValueTag("")|},
                ]
                public Guid Only { get; set; }

                [Obsolete, {|MFTV0005:ValueTag("")|},]
                public Guid SameLine { get; set; }

                [Obsolete, {|MFTV0005:ValueTag("")|} /* a */, System.ComponentModel.DataAnnotations.Key,]
                public Guid SameLineMiddle { get; set; }

                [Obsolete,
            #if true
                {|MFTV0005:ValueTag("")|},
            #endif
                ]
                public Guid Directives { get; set; }
            }
            """,
            """
            public class Order
            {
                [
                    // removed
                    Obsolete, // keep me
                ]
                public Guid First { get; set; }

                [
                    Obsolete, // keep 1
                    // keep 2
                ]
                public Guid Last { get; set; }

                [
                    Obsolete, // keep 1
                    // keep 2
                    // keep 3
                    System.ComponentModel.DataAnnotations.Key, // keep 4
                ]
                public Guid Middle { get; set; }

                [
                    Obsolete,
                    System.ComponentModel.DataAnnotations.Key,
                ]
                public Guid NoComment { get; set; }

                [
                    Obsolete,
                ]
                public Guid NoCommentLast { get; set; }

                public Guid Only { get; set; }

                [Obsolete,]
                public Guid SameLine { get; set; }

                [Obsolete, /* a */ System.ComponentModel.DataAnnotations.Key,]
                public Guid SameLineMiddle { get; set; }

                [Obsolete,
            #if true
            #endif
                ]
                public Guid Directives { get; set; }
            }
            """);
    }
}
