using Microsoft.CodeAnalysis;
using ChangeValueTagCodeFixProviderType = Meziantou.Framework.TaggedValues.CodeFix.ChangeValueTagCodeFixProvider;

namespace Meziantou.Framework.Tests;

public sealed class MissingReturnTagRuleTests : TaggedValuesAnalyzerTestBase
{
    [Fact]
    public async Task ReportDiagnostic_WhenEveryReturnedValueHasTheSameTag()
    {
        await VerifyAsync("""
            class Order
            {
                [ValueTag("OrderId")] Guid _id;
                [ValueTag("OrderId")] Guid _parentId;

                Guid {|MFTV0008:GetId|}() => _id;

                Guid {|MFTV0008:GetIdOrParentId|}(bool parent)
                {
                    if (parent)
                        return _parentId;

                    return _id;
                }

                Guid {|MFTV0008:Id|} => _id;

                Guid {|MFTV0008:IdWithGetter|}
                {
                    get { return _id; }
                    set { }
                }

                Guid {|MFTV0008:this|}[int index] => _id;
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForLocalFunctionsAsyncMethodsAndIterators()
    {
        await VerifyAsync("""
            class Order
            {
                [ValueTag("OrderId")] Guid _id;

                async Task<Guid> {|MFTV0008:GetIdAsync|}()
                {
                    await Task.Yield();
                    return _id;
                }

                IEnumerable<Guid> {|MFTV0008:GetIds|}()
                {
                    yield return _id;
                    yield break;
                }

                void M()
                {
                    Guid {|MFTV0008:Local|}() => _id;
                    Func<Guid> lambda = () => _id;
                }
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_WithUnionsAndDictionaries()
    {
        await VerifyAsync("""
            class Order
            {
                [ValueTag("OrderId", "ProjectId")] Guid _id;
                [ValueTag(Key = "OrderId", Value = "ProjectId")] Dictionary<Guid, Guid> _map = [];

                Guid {|MFTV0008:GetId|}() => _id;

                Dictionary<Guid, Guid> {|MFTV0008:GetMap|}() => _map;
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_WhenReturnedValuesDifferOrAreNotTagged()
    {
        await VerifyAsync("""
            class Order
            {
                [ValueTag("OrderId")] Guid _id;
                [ValueTag("ProjectId")] Guid _projectId;
                [ValueTag("OrderId", "ProjectId")] Guid _anyId;

                Guid GetIdOrEmpty(bool empty)
                {
                    if (empty)
                        return Guid.Empty;

                    return _id;
                }

                Guid GetIdOrProjectId(bool project)
                {
                    if (project)
                        return _projectId;

                    return _id;
                }

                Guid GetIdOrAnyId(bool any)
                {
                    if (any)
                        return _anyId;

                    return _id;
                }

                Guid GetNewId() => Guid.NewGuid();

                Guid Throw() => throw new InvalidOperationException();

                void M() { }
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_WhenTheReturnValueIsAlreadyTagged()
    {
        await VerifyAsync("""
            interface IOrder
            {
                [return: ValueTag("OrderId")]
                Guid GetId();
            }

            class Order : IOrder
            {
                [ValueTag("OrderId")] Guid _id;

                public Guid GetId() => _id;

                [return: ValueTag("OrderId")]
                Guid GetOtherId() => _id;

                [ValueTag("OrderId")]
                Guid Id => _id;
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_WhenTheTagIsInferredFromANamingConvention()
    {
        await VerifyAsync("""
            class Order
            {
                Guid _orderId;

                Guid GetId() => _orderId;
            }
            """, inferTagsFromNames: true);
    }

    [Fact]
    public async Task CodeFix_TagsTheReturnValue()
    {
        await VerifyCodeFixAsync<ChangeValueTagCodeFixProviderType>(
            """
            class Order
            {
                [ValueTag("OrderId")] Guid _id;

                [Obsolete]
                Guid {|MFTV0008:GetId|}() => _id;

                void M()
                {
                    Guid {|MFTV0008:Local|}() => _id;
                }
            }
            """,
            """
            class Order
            {
                [ValueTag("OrderId")] Guid _id;

                [Obsolete]
                [return: ValueTag("OrderId")]
                Guid GetId() => _id;

                void M()
                {
                    [return: ValueTag("OrderId")]
                    Guid Local() => _id;
                }
            }
            """);
    }

    [Fact]
    public async Task CodeFix_TagsTheProperty()
    {
        await VerifyCodeFixAsync<ChangeValueTagCodeFixProviderType>(
            """
            class Order
            {
                [ValueTag(Key = "OrderId", Value = "ProjectId")] Dictionary<Guid, Guid> _map = [];

                public Dictionary<Guid, Guid> {|MFTV0008:Map|} => _map;
            }
            """,
            """
            class Order
            {
                [ValueTag(Key = "OrderId", Value = "ProjectId")] Dictionary<Guid, Guid> _map = [];

                [ValueTag(Key = "OrderId", Value = "ProjectId")]
                public Dictionary<Guid, Guid> Map => _map;
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_ForOverridesAndImplementations()
    {
        await VerifyAsync("""
            interface IHasCode
            {
                string Code { get; }

                string GetCode();
            }

            class Sample : IHasCode
            {
                [ValueTag("OrderCode")] string _code = "";

                public string Code => _code;

                public string GetCode() => _code;

                public override string ToString() => _code;
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_WhenTheTagsDoNotFitTheReturnType()
    {
        await VerifyAsync("""
            class Sample
            {
                [ValueTag(Key = "OrderId")] public Dictionary<Guid, string> Names = [];

                object GetObject() => Names;
                System.Collections.IEnumerable GetEnumerable() => Names;
                object Property => Names;
                IReadOnlyDictionary<Guid, string> {|#0:GetDictionary|}() => Names;
            }
            """, inferTagsFromNames: false, Diagnostic("MFTV0008").WithSeverity(DiagnosticSeverity.Info).WithLocation(0).WithLocation(0).WithArguments("method 'Sample.GetDictionary'", "[ValueTag(Key = \"OrderId\")]", "[return: ValueTag(Key = \"OrderId\")]"));
    }

    [Fact]
    public async Task LongBinaryExpressionsDoNotOverflowTheStack()
    {
        // Roslyn compiles these left-nested expressions with an explicit stack
        var expression = string.Concat(Enumerable.Repeat(" + value", 20_000));
        await VerifyAsync($$"""
            class Sample
            {
                string _value = "";

                string Method(string value) => ""{{expression}};

                string Property { get { var value = _value; return ""{{expression}}; } }

                void M(List<string> values)
                {
                    _ = values.Select(value => ""{{expression}});

                    string Local(string value) => ""{{expression}};
                }
            }
            """);
    }
}
