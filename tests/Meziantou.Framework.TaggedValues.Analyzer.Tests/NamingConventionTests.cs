using Microsoft.CodeAnalysis;
using RemoveValueTagCodeFixProviderType = Meziantou.Framework.TaggedValues.CodeFix.RemoveValueTagCodeFixProvider;

namespace Meziantou.Framework.Tests;

public sealed class NamingConventionTests : TaggedValuesAnalyzerTestBase
{
    [Fact]
    public async Task ConventionsAreDisabledByDefault()
    {
        await VerifyAsync("""
            class Order
            {
                public Guid Id { get; set; }
                public Guid ProjectId { get; set; }
                Guid _customerId;

                static void Load(Guid orderId) { }

                void M(Guid projectId)
                {
                    _ = Id == ProjectId;
                    _ = _customerId == ProjectId;
                    Load(ProjectId);
                    _ = projectId == ProjectId;
                }
            }
            """);
    }

    [Fact]
    public async Task ConventionsInferTagsFromNames()
    {
        await VerifyAsync("""
            class Order
            {
                public Guid Id { get; set; }
                public Guid ProjectId { get; set; }
                Guid _customerId;

                static void Load(Guid orderId) { }

                void M(Guid projectId)
                {
                    _ = {|MFTV0001:Id == ProjectId|};
                    _ = {|MFTV0001:_customerId == ProjectId|};
                    Load({|MFTV0002:ProjectId|});
                    _ = projectId == ProjectId;
                }
            }
            """, inferTagsFromNames: true);
    }

    [Fact]
    public async Task ConventionsIgnoreFieldPrefixes()
    {
        await VerifyAsync("""
            class Order
            {
                static Guid s_projectId;
                static Guid s_id;
                Guid _projectId;
                Guid __customerId;

                static void Load(Guid orderId) { }

                void M()
                {
                    Load({|MFTV0002:s_projectId|});
                    Load(s_id);
                    _ = s_projectId == _projectId;
                    _ = {|MFTV0001:__customerId == s_projectId|};
                }
            }
            """, inferTagsFromNames: true);
    }

    [Fact]
    public async Task ExplicitTagsWinOverConventions()
    {
        await VerifyAsync("""
            class Order
            {
                [ValueTag("ProjectId")]
                public Guid Id { get; set; }

                public Guid ProjectId { get; set; }

                bool M() => Id == ProjectId;
            }
            """, inferTagsFromNames: true);
    }

    [Fact]
    public async Task InheritedIdIsAnIdOfEveryTypeInTheChain()
    {
        await VerifyAsync("""
            abstract class Entity
            {
                public Guid Id { get; set; }
            }

            class Order : Entity { }
            class Project : Entity { }

            class Sample
            {
                static void Load(Guid orderId, Guid entityId) { }

                void M(Order order, Project project)
                {
                    Load(order.Id, order.Id);
                    Load({|MFTV0002:project.Id|}, project.Id);
                }
            }
            """, inferTagsFromNames: true);
    }

    [Fact]
    public async Task ConventionsIgnoreCollectionsIndexersAndPlainIdParameters()
    {
        await VerifyAsync("""
            class Order
            {
                public List<Guid> ProjectId { get; } = [];
                public Guid this[Guid customerId] => customerId;

                bool M(Guid id, Guid orderId) => id == orderId;
            }
            """, inferTagsFromNames: true);
    }

    [Fact]
    public async Task IdParameterTakesTheNameOfItsType()
    {
        await VerifyAsync("""
            class Bar { }
            readonly record struct UserId(Guid Value);
            enum Status { }

            class Sample
            {
                [ValueTag("ProjectId")] Bar _projectBar = new();
                [ValueTag("ProjectId")] UserId _projectUser;
                [ValueTag("ProjectId")] Guid _projectGuid;
                [ValueTag("ProjectId")] int _projectInt;
                [ValueTag("ProjectId")] string _projectString = "";
                [ValueTag("ProjectId")] Status _projectStatus;

                static void LoadBar(Bar id) { }
                static void LoadUser(UserId? id) { }
                static void LoadGuid(Guid id) { }
                static void LoadInt(int id) { }
                static void LoadString(string id) { }
                static void LoadStatus(Status id) { }
                static void LoadRedundant([{|MFTV0007:ValueTag("BarId")|}] Bar id) { }

                void M()
                {
                    LoadBar({|MFTV0002:_projectBar|});
                    LoadUser({|MFTV0002:_projectUser|});
                    LoadGuid(_projectGuid);
                    LoadInt(_projectInt);
                    LoadString(_projectString);
                    LoadStatus(_projectStatus);
                }
            }
            """, inferTagsFromNames: true);
    }

    [Fact]
    public async Task OutParameterNamedId_TakesTheNameOfItsType()
    {
        await VerifyAsync("""
            class Bar { }

            class Sample
            {
                static bool TryGet(out Bar id) { id = new(); return true; }

                bool M([ValueTag("ProjectId")] Bar projectBar) => TryGet(out var bar) && {|MFTV0001:bar == projectBar|};
            }
            """, inferTagsFromNames: true);
    }

    [Fact]
    public async Task TypeImplementingSeveralEnumerables_IsNotACollection()
    {
        await VerifyAsync("""
            class Ids : IEnumerable<Guid>, IEnumerable<int>
            {
                IEnumerator<Guid> IEnumerable<Guid>.GetEnumerator() => throw null!;
                IEnumerator<int> IEnumerable<int>.GetEnumerator() => throw null!;
                System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => throw null!;
            }

            class Sample
            {
                public Ids ProjectId { get; set; } = new();

                bool M([ValueTag("OrderId")] Ids orderIds) => {|MFTV0001:ProjectId == orderIds|};
            }
            """, inferTagsFromNames: true);
    }

    [Fact]
    public async Task ReportDiagnostic_WhenTypesWithTheSameNameDeclareId()
    {
        await VerifyAsync("""
            namespace Sales
            {
                class Order
                {
                    public Guid {|MFTV0006:Id|} { get; set; }
                }
            }

            namespace Billing
            {
                class Order
                {
                    public Guid {|MFTV0006:Id|} { get; set; }
                }

                class Invoice
                {
                    [ValueTag("BillingInvoiceId")]
                    public Guid Id { get; set; }
                }
            }

            namespace Other
            {
                class Invoice
                {
                    public Guid Id { get; set; }
                }
            }
            """, inferTagsFromNames: true);
    }

    [Fact]
    public async Task ReportDiagnostic_WhenTheTagIsRedundant()
    {
        await VerifyAsync(
            """
            class Order
            {
                [{|#0:ValueTag("OrderId")|}]
                public Guid Id { get; set; }

                [ValueTag("CustomerId")]
                public Guid ProjectId { get; set; }

                void M([{|#1:ValueTag("ProjectId")|}] Guid projectId) { }
            }
            """,
            inferTagsFromNames: true,
            Diagnostic("MFTV0007").WithSeverity(DiagnosticSeverity.Info).WithLocation(0).WithArguments("[ValueTag(\"OrderId\")]", "property 'Order.Id'"),
            Diagnostic("MFTV0007").WithSeverity(DiagnosticSeverity.Info).WithLocation(1).WithArguments("[ValueTag(\"ProjectId\")]", "parameter 'projectId' of 'Order.M'"));
    }

    [Fact]
    public async Task CodeFix_RemovesTheRedundantTag()
    {
        await VerifyCodeFixAsync<RemoveValueTagCodeFixProviderType>(
            """
            class Order
            {
                [{|MFTV0007:ValueTag("OrderId")|}]
                public Guid Id { get; set; }
            }
            """,
            """
            class Order
            {
                public Guid Id { get; set; }
            }
            """,
            inferTagsFromNames: true);
    }

    [Fact]
    public async Task IdOfAnInterfaceIsAnIdOfTheInterfaceWithoutItsPrefix()
    {
        await VerifyAsync("""
            interface IEntity
            {
                Guid Id { get; }
            }

            class Order : IEntity
            {
                public Guid Id { get; set; }
            }

            class Sample
            {
                static void Load(Guid entityId) { }
                static void LoadProject(Guid projectId) { }

                void M(IEntity entity, Order order)
                {
                    Load(entity.Id);
                    Load(order.Id);
                    LoadProject({|MFTV0002:entity.Id|});
                    _ = entity.Id == order.Id;
                }
            }
            """, inferTagsFromNames: true);
    }

    [Fact]
    public async Task OverriddenIdIsAnIdOfTheBaseTypeToo()
    {
        await VerifyAsync("""
            abstract class Entity
            {
                public abstract Guid Id { get; }
            }

            class Order : Entity
            {
                public override Guid Id => Guid.Empty;
            }

            class Sample
            {
                static void Load(Guid orderId, Guid entityId) { }
                static void LoadProject(Guid projectId) { }

                void M(Order order)
                {
                    Load(order.Id, order.Id);
                    LoadProject({|MFTV0002:order.Id|});
                }
            }
            """, inferTagsFromNames: true);
    }

    [Fact]
    public async Task IdParametersOfFrameworkTypesAreNotTagged()
    {
        await VerifyAsync("""
            class Order
            {
                public Int128 Id { get; set; }
            }

            class Sample
            {
                static void Load(Int128 id) { }
                static void Find(DateTimeOffset id) { }

                void M(Order order) => Load(order.Id);
            }
            """, inferTagsFromNames: true);
    }

    [Fact]
    public async Task ThreadStaticAndMemberFieldPrefixesAreIgnored()
    {
        await VerifyAsync("""
            class Sample
            {
                [ThreadStatic] static Guid t_orderId;
                Guid m_orderId;

                static void Load(Guid orderId) { }
                static void LoadProject(Guid projectId) { }

                void M()
                {
                    Load(t_orderId);
                    Load(m_orderId);
                    LoadProject({|MFTV0002:m_orderId|});
                }
            }
            """, inferTagsFromNames: true);
    }

    [Fact]
    public async Task NoRedundantTag_WhenTheAttributeReplacesAnInheritedTag()
    {
        await VerifyAsync("""
            interface IRepository
            {
                void Load([ValueTag("OrderId", "ProjectId")] Guid key);
            }

            class Repository : IRepository
            {
                public void Load([ValueTag("orderId")] Guid orderId) { }
            }
            """, inferTagsFromNames: true);
    }

    [Theory]
    [InlineData("")]
    [InlineData("namespace Sample.Entities;")]
    public async Task NoDiagnostic_ForExplicitInterfaceImplementations(string namespaceDeclaration)
    {
        await VerifyAsync(namespaceDeclaration + """

            public interface IEntity { Guid Id { get; } }
            public interface IHasOwner { Guid OwnerId { get; set; } }

            public sealed class Order : IEntity, IHasOwner
            {
                private Guid _ownerId;

                public Guid Id { get; set; }

                Guid IEntity.Id => Id;

                Guid IHasOwner.OwnerId { get => _ownerId; set => _ownerId = value; }
            }
            """, inferTagsFromNames: true);
    }

    [Fact]
    public async Task ReportDiagnostic_ForExplicitInterfaceImplementationsWithAnotherId()
    {
        await VerifyAsync("""
            interface IEntity { Guid Id { get; } }

            sealed class Order : IEntity
            {
                public Guid CustomerId { get; set; }

                Guid IEntity.Id => {|MFTV0002:CustomerId|};
            }

            namespace A { sealed class Item : IEntity { Guid IEntity.Id => Guid.NewGuid(); } }
            namespace B { sealed class Item : IEntity { Guid IEntity.Id => Guid.NewGuid(); } }
            """, inferTagsFromNames: true);
    }

    [Fact]
    public async Task NoDiagnostic_ForEnumMembersAndConstants()
    {
        await VerifyAsync("""
            enum Column { Name, Id, OrderId, ProjectId }

            namespace Other { enum Column { Id } }

            static class ColumnNames
            {
                public const string OrderId = "order_id";
                public const string ProjectId = "project_id";
            }

            class Query
            {
                void M(bool byOrder, Column column)
                {
                    Column[] columns = [Column.OrderId, Column.ProjectId];
                    var sort = byOrder ? Column.OrderId : Column.ProjectId;
                    var set = new HashSet<Column> { Column.OrderId };
                    set.Add(Column.ProjectId);
                    string[] names = [ColumnNames.OrderId, ColumnNames.ProjectId];
                    _ = column is Column.OrderId or Column.ProjectId;
                }
            }
            """, inferTagsFromNames: true);
    }

    [Fact]
    public async Task ReportDiagnostic_ForExplicitlyTaggedConstants()
    {
        await VerifyAsync("""
            static class KnownIds
            {
                [ValueTag("OrderId")] public const int OrderId = 1;
                public static readonly int CustomerId = 2;
            }

            class Sample
            {
                bool M(int projectId) => {|MFTV0001:projectId == KnownIds.OrderId|} || {|MFTV0001:projectId == KnownIds.CustomerId|};
            }
            """, inferTagsFromNames: true);
    }

    [Fact]
    public async Task ExtensionPropertiesTakeTheNameOfTheReceiverType()
    {
        await VerifyAsync("""
            class Order { }
            class Project { }

            static class Extensions
            {
                extension(Order order) { public Guid Id => Guid.Empty; }
                extension(Project project) { public Guid Id => Guid.Empty; }
                extension(Guid value) { public Guid Id => value; }
            }

            class Sample
            {
                void M(Order order, Project project, Guid orderId, Guid other)
                {
                    _ = order.Id == orderId;
                    _ = {|MFTV0001:project.Id == orderId|};
                    _ = other.Id == orderId;
                }
            }
            """, inferTagsFromNames: true);
    }

    [Fact]
    public async Task ExtensionPropertiesTakeTheNamesOfTheTypesBetweenTheReceiverAndTheExtendedType()
    {
        await VerifyAsync("""
            interface IShipment { }
            class Entity { }
            class Order : Entity { }
            class SpecialOrder : Order { }
            class Parcel : Entity, IShipment { }

            static class Extensions
            {
                extension(Order order) { public Guid Id => Guid.Empty; }
                extension(IShipment shipment) { public Guid Id => Guid.Empty; }
            }

            class Sample
            {
                void M(Order order, SpecialOrder specialOrder, Parcel parcel, Guid entityId, Guid orderId, Guid specialOrderId, Guid shipmentId, Guid parcelId)
                {
                    _ = order.Id == orderId;
                    _ = {|MFTV0001:order.Id == entityId|};
                    _ = {|MFTV0001:order.Id == specialOrderId|};

                    _ = specialOrder.Id == specialOrderId;
                    _ = specialOrder.Id == orderId;
                    _ = {|MFTV0001:specialOrder.Id == entityId|};

                    _ = parcel.Id == parcelId;
                    _ = parcel.Id == shipmentId;
                    _ = {|MFTV0001:parcel.Id == entityId|};
                }
            }
            """, inferTagsFromNames: true);
    }

    [Fact]
    public async Task ReportDiagnostic_ForTheRedundantTagOfTheReceiverOfAnExtensionBlock()
    {
        await VerifyAsync("""
            static class Extensions
            {
                public static void Load1([{|MFTV0007:ValueTag("OrderId")|}] this Guid orderId) { }
                extension([{|MFTV0007:ValueTag("OrderId")|}] Guid orderId) { public void Load2() { } }
                extension([ValueTag("ProjectId")] Guid orderId) { public void Load3() { } }
            }
            """, inferTagsFromNames: true);
    }
}
