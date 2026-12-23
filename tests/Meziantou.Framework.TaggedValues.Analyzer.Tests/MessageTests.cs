namespace Meziantou.Framework.Tests;

public sealed class MessageTests : TaggedValuesAnalyzerTestBase
{
    [Fact]
    public async Task ComparedValuesMessage()
    {
        await VerifyAsync(
            """
            class Sample
            {
                bool M([ValueTag("OrderId")] Guid orderId, [ValueTag("ProjectId", "CustomerId")] Guid id) => {|#0:orderId == id|};
            }
            """,
            inferTagsFromNames: false,
            Diagnostic("MFTV0001").WithLocation(0).WithMessage("parameter 'orderId' of 'Sample.M' is [ValueTag(\"OrderId\")] and is compared with parameter 'id' of 'Sample.M', which is [ValueTag(\"CustomerId\", \"ProjectId\")]"));
    }

    [Fact]
    public async Task FlowMismatchMessage()
    {
        await VerifyAsync(
            """
            class Order
            {
                [ValueTag("ProjectId")] public Guid ProjectId { get; set; }

                static void Load(
                    [ValueTag("OrderId")] Guid orderId) { }

                void M() => Load({|#0:ProjectId|});
            }
            """,
            inferTagsFromNames: false,
            Diagnostic("MFTV0002").WithLocation(0).WithLocation(11, 36).WithMessage("property 'Order.ProjectId' is [ValueTag(\"ProjectId\")] and flows to parameter 'orderId' of 'Order.Load' (line 11), which is [ValueTag(\"OrderId\")]"));
    }

    [Fact]
    public async Task FlowMismatchMessage_ForDictionaries()
    {
        await VerifyAsync(
            """
            class Sample
            {
                [ValueTag(Key = "OrderId", Value = "ProjectId")] Dictionary<Guid, Guid> _projectIdByOrderId = [];
                [ValueTag(Key = "OrderId", Value = "CustomerId")] Dictionary<Guid, Guid> _customerIdByOrderId = [];

                void M() => _projectIdByOrderId = {|#0:_customerIdByOrderId|};
            }
            """,
            inferTagsFromNames: false,
            Diagnostic("MFTV0002").WithLocation(0).WithLocation(8, 77).WithMessage("field 'Sample._customerIdByOrderId' is [ValueTag(Key = \"OrderId\", Value = \"CustomerId\")] and flows to field 'Sample._projectIdByOrderId' (line 8), which is [ValueTag(Key = \"OrderId\", Value = \"ProjectId\")]"));
    }

    [Fact]
    public async Task FlowMismatchMessage_ForIdParameterConvention()
    {
        await VerifyAsync(
            """
            class Bar { }

            class Sample
            {
                [ValueTag("ProjectId")] Bar _projectBar = new();

                static void LoadBar(Bar id) { }

                void M() => LoadBar({|#0:_projectBar|});
            }
            """,
            inferTagsFromNames: true,
            Diagnostic("MFTV0002").WithLocation(0).WithLocation(12, 29).WithMessage("field 'Sample._projectBar' is [ValueTag(\"ProjectId\")] and flows to parameter 'id' of 'Sample.LoadBar' (line 12), which is [ValueTag(\"BarId\")]"));
    }

    [Fact]
    public async Task CombinedValuesMessage()
    {
        await VerifyAsync(
            """
            class Sample
            {
                Guid M(bool condition, [ValueTag("OrderId")] Guid orderId, [ValueTag("ProjectId")] Guid projectId) => condition ? orderId : {|#0:projectId|};
            }
            """,
            inferTagsFromNames: false,
            Diagnostic("MFTV0003").WithLocation(0).WithMessage("parameter 'projectId' of 'Sample.M' is [ValueTag(\"ProjectId\")] but parameter 'orderId' of 'Sample.M' is [ValueTag(\"OrderId\")]"));
    }

    [Fact]
    public async Task InheritedTagMismatchMessage()
    {
        await VerifyAsync(
            """
            interface IRepository
            {
                void Load([ValueTag("OrderId")] Guid id);
            }

            class Repository : IRepository
            {
                public void Load([ValueTag("ProjectId")] Guid {|#0:id|}) { }
            }
            """,
            inferTagsFromNames: false,
            Diagnostic("MFTV0004").WithLocation(0).WithLocation(0).WithMessage("parameter 'id' of 'Repository.Load' is [ValueTag(\"ProjectId\")] but parameter 'id' of 'IRepository.Load' (line 8) is [ValueTag(\"OrderId\")]"));
    }

    [Fact]
    public async Task MissingReturnTagMessage()
    {
        await VerifyAsync(
            """
            class Order
            {
                [ValueTag("OrderId")] Guid _id;

                Guid {|#0:GetId|}() => _id;

                Guid {|#1:Id|} => _id;
            }
            """,
            inferTagsFromNames: false,
            Diagnostic("MFTV0008").WithSeverity(Microsoft.CodeAnalysis.DiagnosticSeverity.Info).WithLocation(0).WithLocation(0).WithMessage("Every value returned by method 'Order.GetId' is [ValueTag(\"OrderId\")]; add [return: ValueTag(\"OrderId\")] so the tag flows to the callers"),
            Diagnostic("MFTV0008").WithSeverity(Microsoft.CodeAnalysis.DiagnosticSeverity.Info).WithLocation(1).WithLocation(1).WithMessage("Every value returned by property 'Order.Id' is [ValueTag(\"OrderId\")]; add [ValueTag(\"OrderId\")] so the tag flows to the callers"));
    }

    [Fact]
    public async Task UntaggedValueMessage_ForComparisons()
    {
        var test = CreateAnalyzerTest(
            """
            class Sample
            {
                bool M([ValueTag("OrderId")] Guid orderId) => {|#0:orderId == Guid.NewGuid()|};
            }
            """,
            strict: true);
        test.ExpectedDiagnostics.Add(Diagnostic("MFTV0009").WithLocation(0).WithMessage("parameter 'orderId' of 'Sample.M' is [ValueTag(\"OrderId\")] and is compared with the return value of 'Guid.NewGuid', which is not tagged"));
        await test.RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task UntaggedValueMessage_ForUntaggedValuesFlowingToTaggedDeclarations()
    {
        var test = CreateAnalyzerTest(
            """
            class Sample
            {
                static void Load([ValueTag("OrderId")] Guid orderId) { }

                void M(Guid {|#1:other|}) => Load({|#0:other|});
            }
            """,
            strict: true);
        test.ExpectedDiagnostics.Add(Diagnostic("MFTV0009").WithLocation(0).WithLocation(1).WithMessage("parameter 'other' of 'Sample.M' is not tagged and flows to parameter 'orderId' of 'Sample.Load' (line 8), which is [ValueTag(\"OrderId\")]"));
        await test.RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task UntaggedValueMessage_ForTaggedValuesFlowingToUntaggedDeclarations()
    {
        var test = CreateAnalyzerTest(
            """
            class Sample
            {
                static void Load(Guid {|#1:id|}) { }

                void M([ValueTag("OrderId")] Guid orderId) => Load({|#0:orderId|});
            }
            """,
            strict: true);
        test.ExpectedDiagnostics.Add(Diagnostic("MFTV0009").WithLocation(0).WithLocation(1).WithMessage("parameter 'orderId' of 'Sample.M' is [ValueTag(\"OrderId\")] and flows to parameter 'id' of 'Sample.Load' (line 8), which is not tagged"));
        await test.RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task AmbiguousConventionMessage()
    {
        await VerifyAsync(
            """
            namespace Sales { class Order { public Guid {|#0:Id|} { get; set; } } }
            namespace Billing { class Order { public Guid {|#1:Id|} { get; set; } } }
            """,
            inferTagsFromNames: true,
            Diagnostic("MFTV0006").WithLocation(0).WithMessage("property 'Sales.Order.Id' and property 'Billing.Order.Id' both infer the tag 'OrderId' from their type name; add an explicit [ValueTag] with a distinct tag to at least one of them"),
            Diagnostic("MFTV0006").WithLocation(1).WithMessage("property 'Billing.Order.Id' and property 'Sales.Order.Id' both infer the tag 'OrderId' from their type name; add an explicit [ValueTag] with a distinct tag to at least one of them"));
    }

    [Fact]
    public async Task FlowMismatchMessage_ForADeclarationInAnotherFile()
    {
        var test = CreateAnalyzerTest("""
            class Sample
            {
                void M([ValueTag("ProjectId")] Guid projectId) => Repository.Load({|#0:projectId|});
            }
            """);
        test.TestState.Sources.Add(("/0/Data/Repository.cs", """
            using System;
            using Meziantou.Framework.TaggedValues;

            static class Repository
            {
                public static void Load([ValueTag("OrderId")] Guid orderId) { }
            }
            """));
        test.ExpectedDiagnostics.Add(Diagnostic("MFTV0002").WithLocation(0).WithLocation("/0/Data/Repository.cs", 6, 56).WithMessage("parameter 'projectId' of 'Sample.M' is [ValueTag(\"ProjectId\")] and flows to parameter 'orderId' of 'Repository.Load' (Repository.cs:6), which is [ValueTag(\"OrderId\")]"));
        await test.RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task ComparedValuesMessage_ForALongExpressionAndATagWithQuotes()
    {
        await VerifyAsync(
            """
            class Sample
            {
                bool M([ValueTag("Order\"Id")] int orderId, [ValueTag("ProjectId")] int projectId) => {|#0:orderId + orderId + orderId + orderId + orderId + orderId + orderId + 1 == projectId|};
            }
            """,
            inferTagsFromNames: false,
            Diagnostic("MFTV0001").WithLocation(0).WithMessage("the value is [ValueTag(\"Order\\\"Id\")] and is compared with parameter 'projectId' of 'Sample.M', which is [ValueTag(\"ProjectId\")]"));
    }

    [Fact]
    public async Task ComparisonMessage_NamesTheExpressionWhenTheTagsComeFromTheReceiver()
    {
        await VerifyAsync("""
            class Sample
            {
                [ValueTag("OrderId")] List<Guid> _orderIds = [];
                [ValueTag("ProjectId")] List<Guid> _projectIds = [];

                bool M() => {|#0:_orderIds[0] == _projectIds.First()|};
            }
            """,
            inferTagsFromNames: false,
            Diagnostic("MFTV0001").WithLocation(0).WithMessage("'_orderIds[0]' is [ValueTag(\"OrderId\")] and is compared with '_projectIds.First()', which is [ValueTag(\"ProjectId\")]"));
    }

    [Fact]
    public async Task FlowMismatchMessage_ForAParamsArgument()
    {
        await VerifyAsync("""
            class Sample
            {
                static void Delete([ValueTag("OrderId")] params Guid[] ids) { }

                void M([ValueTag("ProjectId")] Guid projectId) => Delete(Guid.Empty, {|#0:projectId|});
            }
            """,
            inferTagsFromNames: false,
            Diagnostic("MFTV0002").WithLocation(0).WithLocation(8, 60).WithMessage("parameter 'projectId' of 'Sample.M' is [ValueTag(\"ProjectId\")] and flows to parameter 'ids' of 'Sample.Delete' (line 8), which is [ValueTag(\"OrderId\")]"));
    }

    [Fact]
    public async Task DescribesExtensionMembersAndBackingFields()
    {
        await VerifyAsync(
            """
            static class Extensions
            {
                extension([ValueTag("OrderId")] Guid orderId)
                {
                    [return: ValueTag("InvoiceId")] public Guid GetInvoiceId() => Guid.NewGuid();
                    [ValueTag("InvoiceId")] public Guid InvoiceId => Guid.NewGuid();
                }
            }

            class Sample
            {
                [ValueTag("ProjectId")] public Guid ProjectId { get; set; }

                [ValueTag("OrderId")] public Guid Id { get => field; set => field = {|#0:ProjectId|}; }

                void M([ValueTag("OrderId")] Guid orderId)
                {
                    _ = {|#1:orderId.GetInvoiceId() == ProjectId|};
                    _ = {|#2:orderId.InvoiceId == ProjectId|};
                    _ = {|#3:ProjectId|}.InvoiceId;
                }
            }
            """,
            inferTagsFromNames: false,
            Diagnostic("MFTV0002").WithLocation(0).WithSpan(19, 39, 19, 41).WithArguments("property 'Sample.ProjectId'", "[ValueTag(\"ProjectId\")]", "property 'Sample.Id' (line 19)", "[ValueTag(\"OrderId\")]"),
            Diagnostic("MFTV0001").WithLocation(1).WithArguments("the return value of 'Extensions.GetInvoiceId'", "[ValueTag(\"InvoiceId\")]", "property 'Sample.ProjectId'", "[ValueTag(\"ProjectId\")]"),
            Diagnostic("MFTV0001").WithLocation(2).WithArguments("property 'Extensions.InvoiceId'", "[ValueTag(\"InvoiceId\")]", "property 'Sample.ProjectId'", "[ValueTag(\"ProjectId\")]"),
            Diagnostic("MFTV0002").WithLocation(3).WithSpan(8, 42, 8, 49).WithArguments("property 'Sample.ProjectId'", "[ValueTag(\"ProjectId\")]", "parameter 'orderId' of the extension block of 'Extensions' (line 8)", "[ValueTag(\"OrderId\")]"));
    }

    [Fact]
    public async Task DescribesTheResultExpectedFromALambda()
    {
        await VerifyAsync(
            """
            class Order { [ValueTag("OrderId")] public Guid Id; }
            class Project { [ValueTag("ProjectId")] public Guid Id; }

            class Sample
            {
                void M(List<Order> orders, List<Project> projects) => _ = orders.Join(projects, o => o.Id, p => {|#0:p.Id|}, (o, p) => p);
            }
            """,
            inferTagsFromNames: false,
            Diagnostic("MFTV0002").WithLocation(0).WithArguments("field 'Project.Id'", "[ValueTag(\"ProjectId\")]", "the result of parameter 'innerKeySelector' of 'Enumerable.Join'", "[ValueTag(\"OrderId\")]"));
    }
}
