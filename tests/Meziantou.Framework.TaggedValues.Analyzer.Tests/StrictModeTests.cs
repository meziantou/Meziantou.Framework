using ChangeValueTagCodeFixProviderType = Meziantou.Framework.TaggedValues.CodeFix.ChangeValueTagCodeFixProvider;

namespace Meziantou.Framework.Tests;

public sealed class StrictModeTests : TaggedValuesAnalyzerTestBase
{
    [Fact]
    public async Task StrictMode_IsDisabledByDefault()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderId")] Guid orderId, Guid other) => orderId == other;
            }
            """);
    }

    [Fact]
    public async Task Comparison_WithAnUntaggedValue_IsReported()
    {
        await VerifyStrictAsync("""
            class Sample
            {
                bool M([ValueTag("OrderId")] Guid orderId, Guid other) => {|MFTV0009:orderId == other|};
            }
            """);
    }

    [Fact]
    public async Task Comparison_WithANewValue_IsReported()
    {
        await VerifyStrictAsync("""
            class Sample
            {
                bool M([ValueTag("OrderId")] Guid orderId) => {|MFTV0009:orderId == Guid.NewGuid()|};
            }
            """);
    }

    [Theory]
    [InlineData("[ValueTag(\"OrderId\")] Guid id", "id == default")]
    [InlineData("[ValueTag(\"OrderId\")] Guid id", "id == Guid.Empty")]
    [InlineData("[ValueTag(\"OrderId\")] Guid id", "id.Equals(Guid.Empty)")]
    [InlineData("[ValueTag(\"OrderId\")] Guid? id", "id == null")]
    [InlineData("[ValueTag(\"OrderId\")] int id", "id > 0")]
    [InlineData("[ValueTag(\"OrderId\")] string id", "id == \"\"")]
    public async Task Comparison_WithADefaultValueOrAConstant_IsNotReported(string parameter, string comparison)
    {
        await VerifyStrictAsync($$"""
            class Sample
            {
                bool M({{parameter}}) => {{comparison}};
            }
            """);
    }

    [Fact]
    public async Task UntaggedValue_FlowingToATaggedParameter_IsReported()
    {
        await VerifyStrictAsync("""
            class Sample
            {
                static void Load([ValueTag("OrderId")] Guid orderId) { }

                void M(Guid other) => Load({|MFTV0009:other|});
            }
            """);
    }

    [Fact]
    public async Task UntaggedValue_AssignedToATaggedProperty_IsReported()
    {
        await VerifyStrictAsync("""
            class Sample
            {
                [ValueTag("OrderId")] public Guid OrderId { get; set; }

                void M(Guid other) => OrderId = {|MFTV0009:other|};
            }
            """);
    }

    [Fact]
    public async Task UntaggedMethodResult_FlowingToATaggedDeclaration_IsReported()
    {
        await VerifyStrictAsync("""
            class Sample
            {
                [ValueTag("OrderId")] public Guid OrderId { get; set; }

                static Guid CreateId() => Guid.NewGuid();

                void M() => OrderId = {|MFTV0009:CreateId()|};
            }
            """);
    }

    [Fact]
    public async Task UntaggedValue_ReturnedFromATaggedMethod_IsReported()
    {
        await VerifyStrictAsync("""
            class Sample
            {
                Guid _other;

                [return: ValueTag("OrderId")]
                Guid GetOrderId() => {|MFTV0009:_other|};
            }
            """);
    }

    [Fact]
    public async Task UntaggedValue_InitializingACommentedLocal_IsReported()
    {
        await VerifyStrictAsync("""
            class Sample
            {
                void M(Guid other)
                {
                    Guid /* ValueTag=OrderId */ orderId = {|MFTV0009:other|};
                }
            }
            """);
    }

    [Theory]
    [InlineData("Guid.NewGuid()")]
    [InlineData("new Guid(new byte[16])")]
    [InlineData("Guid.Parse(\"00000000-0000-0000-0000-000000000000\")")]
    [InlineData("default")]
    [InlineData("Guid.Empty")]
    public async Task NewOrDefaultValue_FlowingToATaggedDeclaration_IsNotReported(string value)
    {
        await VerifyStrictAsync($$"""
            class Sample
            {
                [ValueTag("OrderId")] public Guid OrderId { get; set; } = {{value}};

                void M()
                {
                    OrderId = {{value}};
                    Guid /* ValueTag=OrderId */ orderId = {{value}};
                }
            }
            """);
    }

    [Fact]
    public async Task TaggedValue_FlowingToAnUntaggedParameter_IsReported()
    {
        await VerifyStrictAsync("""
            class Sample
            {
                static void Load(Guid id) { }

                void M([ValueTag("OrderId")] Guid orderId) => Load({|MFTV0009:orderId|});
            }
            """);
    }

    [Fact]
    public async Task OperandsOfUnaryOperatorsAndConversions_AreReportedOnlyForTaggedParameters()
    {
        await VerifyStrictAsync("""
            readonly struct Distance
            {
                public static Distance operator -([ValueTag("Meters")] Distance value) => value;
                public static Distance operator ++([ValueTag("Meters")] Distance value) => value;
                public static explicit operator int([ValueTag("Meters")] Distance value) => 0;
                public static Distance operator +(Distance value) => value;
                public static explicit operator long(Distance value) => 0;
            }

            class Sample
            {
                void M(Distance untagged, [ValueTag("Seconds")] Distance seconds, [ValueTag("Duration")] TimeSpan duration, [ValueTag("Date")] DateTime date)
                {
                    _ = -{|MFTV0009:untagged|};
                    {|MFTV0009:untagged|}++;
                    _ = (int){|MFTV0009:untagged|};
                    _ = +seconds;
                    _ = (long)seconds;
                    _ = -duration;
                    _ = (DateTimeOffset)date;
                }
            }
            """);
    }

    [Fact]
    public async Task TaggedValue_AssignedToAnUntaggedField_IsReported()
    {
        await VerifyStrictAsync("""
            class Sample
            {
                Guid _id;

                void M([ValueTag("OrderId")] Guid orderId) => _id = {|MFTV0009:orderId|};
            }
            """);
    }

    [Fact]
    public async Task TaggedValue_AssignedToAnUntaggedLocal_IsReported()
    {
        await VerifyStrictAsync("""
            class Sample
            {
                void M([ValueTag("OrderId")] Guid orderId)
                {
                    var id = Guid.Empty;
                    id = {|MFTV0009:orderId|};
                }
            }
            """);
    }

    [Fact]
    public async Task TaggedValue_InitializingAnUntaggedField_IsReported()
    {
        await VerifyStrictAsync("""
            class Sample
            {
                [ValueTag("OrderId")] static readonly Guid DefaultOrderId = Guid.Empty;

                Guid _id = {|MFTV0009:DefaultOrderId|};
            }
            """);
    }

    [Fact]
    public async Task TaggedValue_InitializingAnInferredLocal_IsNotReported()
    {
        await VerifyStrictAsync("""
            class Sample
            {
                static void Load([ValueTag("OrderId")] Guid orderId) { }

                void M([ValueTag("OrderId")] Guid orderId)
                {
                    var id = orderId;
                    Load(id);
                }
            }
            """);
    }

    [Fact]
    public async Task TaggedValue_FlowingToALibraryObjectOrGenericTarget_IsNotReported()
    {
        await VerifyStrictAsync("""
            class Sample
            {
                static void Log(object value) { }
                static T Identity<T>(T value) => value;

                void M([ValueTag("OrderId")] Guid orderId, List<Guid> ids)
                {
                    Console.WriteLine(orderId);
                    Log(orderId);
                    _ = Identity(orderId);
                    ids.Add(orderId);
                }
            }
            """);
    }

    [Fact]
    public async Task CombinedValues_WithAnUntaggedValue_IsReported()
    {
        await VerifyStrictAsync("""
            class Sample
            {
                void M(bool condition, [ValueTag("OrderId")] Guid orderId, Guid other)
                {
                    Guid /* ValueTag=OrderId */ a = condition ? orderId : {|MFTV0009:other|};
                    Guid /* ValueTag=OrderId */ b = condition ? orderId : Guid.NewGuid();
                    Guid /* ValueTag=OrderId */ c = condition ? orderId : default;
                }
            }
            """);
    }

    [Fact]
    public async Task Addition_WithAnUntaggedValue_IsReported()
    {
        await VerifyStrictAsync("""
            class Sample
            {
                void M([ValueTag("OrderId")] int orderId, int offset) => _ = orderId + {|MFTV0009:offset|} + 1;
            }
            """);
    }

    [Fact]
    public async Task CodeFix_TagsTheUntaggedParameter()
    {
        await VerifyCodeFixAsync<ChangeValueTagCodeFixProviderType>(
            """
            class Sample
            {
                static void Load(Guid id) { }

                void M([ValueTag("OrderId")] Guid orderId) => Load({|MFTV0009:orderId|});
            }
            """,
            """
            class Sample
            {
                static void Load([ValueTag("OrderId")] Guid id) { }

                void M([ValueTag("OrderId")] Guid orderId) => Load(orderId);
            }
            """,
            strict: true);
    }

    [Fact]
    public async Task CodeFix_TagsTheUntaggedFieldOfAComparison()
    {
        await VerifyCodeFixAsync<ChangeValueTagCodeFixProviderType>(
            """
            class Sample
            {
                Guid _other;

                bool M([ValueTag("OrderId")] Guid orderId) => {|MFTV0009:orderId == _other|};
            }
            """,
            """
            class Sample
            {
                [ValueTag("OrderId")]
                Guid _other;

                bool M([ValueTag("OrderId")] Guid orderId) => orderId == _other;
            }
            """,
            strict: true);
    }

    [Fact]
    public async Task AwaitedUntaggedMethodResult_FlowingToATaggedDeclaration_IsReported()
    {
        await VerifyStrictAsync("""
            class Sample
            {
                [ValueTag("OrderId")] public Guid OrderId { get; set; }

                static Task<Guid> CreateIdAsync() => Task.FromResult(Guid.NewGuid());

                async Task M() => OrderId = {|MFTV0009:await CreateIdAsync()|};
            }
            """);
    }

    [Fact]
    public async Task CodeFix_TagsTheReturnValueOfTheAwaitedMethod()
    {
        await VerifyCodeFixAsync<ChangeValueTagCodeFixProviderType>(
            """
            class Sample
            {
                [ValueTag("OrderId")] public Guid OrderId { get; set; }

                static Task<Guid> CreateIdAsync() => Task.FromResult(Guid.NewGuid());

                async Task M() => OrderId = {|MFTV0009:await CreateIdAsync()|};
            }
            """,
            """
            class Sample
            {
                [ValueTag("OrderId")] public Guid OrderId { get; set; }

                [return: ValueTag("OrderId")]
                static Task<Guid> CreateIdAsync() => Task.FromResult(Guid.NewGuid());

                async Task M() => OrderId = await CreateIdAsync();
            }
            """,
            strict: true);
    }

    [Fact]
    public async Task CodeFix_TagsTheUntaggedPropertyOfAComparison()
    {
        await VerifyCodeFixAsync<ChangeValueTagCodeFixProviderType>(
            """
            class Sample
            {
                public Guid OtherId { get; set; }

                bool M([ValueTag("OrderId")] Guid orderId) => {|MFTV0009:orderId == OtherId|};
            }
            """,
            """
            class Sample
            {
                [ValueTag("OrderId")]
                public Guid OtherId { get; set; }

                bool M([ValueTag("OrderId")] Guid orderId) => orderId == OtherId;
            }
            """,
            strict: true);
    }

    [Fact]
    public async Task ExistingValuesInBranchesAndArrayElements_AreReported()
    {
        await VerifyStrictAsync("""
            class Order
            {
                [ValueTag("OrderId")] public Guid Id { get; set; }
            }

            class Sample
            {
                Guid _first;
                Guid _second;
                Guid[] _ids = [];

                void M(Order order, bool flag, int value)
                {
                    order.Id = {|MFTV0009:flag ? _first : _second|};
                    order.Id = {|MFTV0009:flag ? _first : Guid.Empty|};
                    order.Id = {|MFTV0009:value switch { 0 => Guid.NewGuid(), _ => _first }|};
                    order.Id = {|MFTV0009:_ids[0]|};
                }
            }
            """);
    }

    [Fact]
    public async Task NewValuesInBranches_AreNotReported()
    {
        await VerifyStrictAsync("""
            class Order
            {
                [ValueTag("OrderId")] public Guid Id { get; set; }
            }

            class Sample
            {
                void M(Order order, bool flag, string text)
                {
                    order.Id = flag ? Guid.NewGuid() : Guid.Empty;
                    order.Id = Guid.TryParse(text, out var parsed) ? Guid.Parse(text) : default;
                }
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_ForValuesAndDeclarationsThatCannotBeTagged()
    {
        await VerifyStrictAsync("""
            class Order
            {
                [ValueTag("OrderId")] public Guid Id { get; set; }
                [ValueTag("OrderCode")] public string Code { get; set; } = "";
            }

            class Box<T>
            {
                public T Value { get; set; } = default!;
                public T Field = default!;
            }

            record Pair([ValueTag("OrderId")] Guid OrderId, [ValueTag("ProjectId")] Guid ProjectId);

            class Sample
            {
                [ValueTag("OrderId")] Guid _orderId;
                [ValueTag("OrderIndex")] int _orderIndex;
                char _separator;

                static void Log(string message, params object[] args) { }
                static bool IsSeparator(char c) => c == '-';
                static void Load([ValueTag("OrderId")] Guid id) { }
                static (Guid A, Guid B) Get() => default;

                void M(Order order, Pair pair, string name, (Guid A, Guid B) tuple)
                {
                    var box = new Box<Guid>();
                    box.Value = order.Id;
                    box.Field = order.Id;
                    _ = new Box<Guid> { Value = order.Id };
                    Log("{0} {1}", order.Id, name);
                    var copy = (order.Id, name);
                    _ = copy.Item1 == order.Id;
                    _ = order.Id == Get().A;
                    _orderId = tuple.A;
                    var (orderId, _) = pair;
                    Load(orderId);
                    foreach (var c in order.Code)
                    {
                        _ = IsSeparator(c);
                        _ = c == _separator;
                    }

                    _ = order.Code is [var first, ..] && first == _separator;
                    _ = order.Code == string.Empty || order.Id == new Guid();
                    _ = int.TryParse(name, out _orderIndex);
                }
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_OnlyAsCombinedValues_ForIncompatibleBranches()
    {
        await VerifyStrictAsync("""
            class Order
            {
                [ValueTag("OrderId")] public Guid Id { get; set; }
                [ValueTag("ProjectId")] public Guid ProjectId { get; set; }
            }

            class Sample
            {
                static void Load([ValueTag("OrderId")] Guid id) { }

                void M(Order order, bool flag) => Load(flag ? order.Id : {|MFTV0003:order.ProjectId|});
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForOutArgumentsToExistingVariables()
    {
        await VerifyStrictAsync("""
            class Sample
            {
                Guid _untagged;
                [ValueTag("OrderId")] Guid _orderId;

                static bool TryGet([ValueTag("OrderId")] out Guid id)
                {
                    id = Guid.NewGuid();
                    return true;
                }

                static bool TryGetUntagged(out Guid id)
                {
                    id = Guid.NewGuid();
                    return true;
                }

                void M()
                {
                    TryGet(out {|MFTV0009:_untagged|});
                    TryGetUntagged(out {|MFTV0009:_orderId|});
                    TryGet(out _orderId);
                }
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_ForTheFieldKeywordOfATaggedProperty()
    {
        await VerifyStrictAsync("""
            class Order
            {
                [ValueTag("OrderId")]
                public Guid Id
                {
                    get => field;
                    set
                    {
                        if (field == value)
                            return;

                        field = value;
                    }
                }

                [ValueTag("OrderId")]
                public string Code => field ??= string.Concat("a", "b");

                [ValueTag("OrderId")]
                public Guid Lazy => field == default ? field = Guid.NewGuid() : field;
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForTheFieldKeyword()
    {
        await VerifyAsync("""
            class Order
            {
                [ValueTag("ProjectId")] public Guid ProjectId { get; set; }

                [ValueTag("OrderId")] public Guid Id { get => field; set => field = {|MFTV0002:ProjectId|}; }
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForTheParametersOfAnIndexer()
    {
        await VerifyStrictAsync("""
            class Sample
            {
                [ValueTag("OrderId")] public Guid OrderId;
                public string this[Guid key] => "";
                public string Get(Guid key) => "";

                void M(Sample sample)
                {
                    _ = sample.Get({|MFTV0009:sample.OrderId|});
                    _ = sample[{|MFTV0009:sample.OrderId|}];
                }
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_ForWellKnownValuesOfTheFramework()
    {
        await VerifyStrictAsync("""
            class Sample
            {
                static readonly TimeSpan Default = TimeSpan.FromSeconds(5);

                void Wait([ValueTag("Timeout")] TimeSpan timeout) { }
                void Load([ValueTag("OrderId")] Guid id) { }
                void Schedule([ValueTag("Date")] DateTime date, [ValueTag("Amount")] Int128 amount) { }

                void M([ValueTag("Timeout")] TimeSpan timeout)
                {
                    Load(Guid.Empty);
                    Load(Guid.AllBitsSet);
                    Wait(TimeSpan.FromSeconds(1));
                    Wait(TimeSpan.Zero);
                    Schedule(DateTime.MinValue, Int128.One);
                    Schedule(DateTime.UnixEpoch, Int128.MaxValue);
                    _ = timeout == TimeSpan.Zero;
                    Wait({|MFTV0009:Default|});
                }
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForAnUntaggedIndexFromTheEnd()
    {
        await VerifyStrictAsync("""
            class Sample
            {
                void Load([ValueTag("OrderId")] Guid id) { }

                void M(List<Guid> ids, [ValueTag("OrderId")] Guid orderId)
                {
                    Load({|MFTV0009:ids[0]|});
                    Load({|MFTV0009:ids[^1]|});
                    _ = {|MFTV0009:ids[^1] == orderId|};
                }
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForTheReceiverOfAnExtensionBlock()
    {
        await VerifyStrictAsync("""
            static class Extensions
            {
                public static void Load1([ValueTag("OrderId")] this Guid orderId) { }
                public static void Log1(this Guid id) { }

                extension([ValueTag("OrderId")] Guid orderId) { public void Load2() { } }
                extension(Guid id) { public void Log2() { } }
                extension<T>(T value) { public void Log3() { } }
            }

            class Sample
            {
                void M(Guid untagged, [ValueTag("OrderId")] Guid orderId)
                {
                    {|MFTV0009:untagged|}.Load1();
                    {|MFTV0009:untagged|}.Load2();
                    {|MFTV0009:orderId|}.Log1();
                    {|MFTV0009:orderId|}.Log2();
                    orderId.Log3();
                }
            }
            """);
    }

    [Fact]
    public async Task PatternsInStrictMode()
    {
        await VerifyStrictAsync("""
            static class OrderStatus { [ValueTag("OrderStatus")] public const int Open = 1; public const int Closed = 2; }

            class Sample
            {
                void M([ValueTag("OrderStatus")] int status, int untagged)
                {
                    _ = status is OrderStatus.Open or OrderStatus.Closed or > 5;
                    _ = {|MFTV0009:untagged == OrderStatus.Open|};
                    _ = untagged is {|MFTV0009:OrderStatus.Open|};
                }
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_ForLocalsDeclaredAsObject()
    {
        await VerifyStrictAsync("""
            class Sample
            {
                [ValueTag("OrderId")] public Guid Id;
                public object Untagged = "";

                void Load([ValueTag("OrderId")] object id) { }

                void M(object parameter)
                {
                    object value = Id;
                    var copy = value;
                    dynamic dynamicValue = Id;
                    Load(value);
                    Load(copy);
                    _ = Id.Equals(value);
                    _ = Id.Equals(copy);
                    _ = object.Equals(Id, dynamicValue);
                    foreach (object item in new[] { Id })
                    {
                        Load(item);
                    }

                    var untagged = Untagged;
                    Load({|MFTV0009:untagged|});
                    _ = {|MFTV0009:Id.Equals(parameter)|};
                }
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForTheStaticMembersOfAProjectTypeInTheSystemNamespace()
    {
        await VerifyStrictAsync("""
            namespace System.Sample
            {
                public sealed class Money
                {
                    public static readonly Money One = new();
                    public static Money Zero { get; } = new();
                }

                public sealed class Invoice
                {
                    void Pay([ValueTag("Usd")] Money amount)
                    {
                        _ = {|MFTV0009:amount == Money.One|};
                        _ = {|MFTV0009:amount == Money.Zero|};
                        Pay({|MFTV0009:Money.One|});
                    }
                }
            }
            """);
    }
}
