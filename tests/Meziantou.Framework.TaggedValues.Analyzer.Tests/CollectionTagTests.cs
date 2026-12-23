namespace Meziantou.Framework.Tests;

public sealed class CollectionTagTests : TaggedValuesAnalyzerTestBase
{
    [Fact]
    public async Task ForEachVariable_TakesTheElementTagOfAList()
    {
        await VerifyAsync("""
            class Sample
            {
                void M([ValueTag("OrderId")] List<Guid> ids, [ValueTag("ProjectId")] Guid projectId)
                {
                    foreach (var id in ids)
                    {
                        _ = {|MFTV0001:id == projectId|};
                    }
                }
            }
            """);
    }

    [Fact]
    public async Task ForEachVariable_TakesTheElementTagOfAnArray()
    {
        await VerifyAsync("""
            class Sample
            {
                void M([ValueTag("OrderId")] Guid[] ids, [ValueTag("ProjectId")] Guid projectId)
                {
                    foreach (var id in ids)
                    {
                        _ = {|MFTV0001:id == projectId|};
                    }
                }
            }
            """);
    }

    [Theory]
    [InlineData("ids[0]")]
    [InlineData("ids.First()")]
    [InlineData("ids.Last()")]
    [InlineData("ids.Single()")]
    [InlineData("ids.ElementAt(0)")]
    [InlineData("ids.Max()")]
    [InlineData("ids.ToList()[0]")]
    [InlineData("ids.Where(id => id != Guid.Empty).OrderBy(id => id).First()")]
    public async Task ElementReturningExpression_TakesTheElementTag(string expression)
    {
        await VerifyAsync($$"""
            class Sample
            {
                bool M([ValueTag("OrderId")] List<Guid> ids, [ValueTag("ProjectId")] Guid projectId) => {|MFTV0001:{{expression}} == projectId|};
            }
            """);
    }

    [Fact]
    public async Task ArrayElement_TakesTheElementTag()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderId")] Guid[] ids, [ValueTag("ProjectId")] Guid projectId) => {|MFTV0001:ids[0] == projectId|};
            }
            """);
    }

    [Fact]
    public async Task UserDefinedExtension_PreservesTheElementTag()
    {
        await VerifyAsync("""
            static class Extensions
            {
                public static IEnumerable<T> TakePage<T>(this IEnumerable<T> source, int page) => source.Skip(page * 10).Take(10);
            }

            class Sample
            {
                bool M([ValueTag("OrderId")] List<Guid> ids, [ValueTag("ProjectId")] Guid projectId) => {|MFTV0001:ids.TakePage(1).First() == projectId|};
            }
            """);
    }

    [Fact]
    public async Task NonElementMember_IsNotTagged()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderId")] List<Guid> ids, [ValueTag("ProjectCount")] int projectCount) => ids.Count == projectCount;
            }
            """);
    }

    [Fact]
    public async Task LambdaParameter_TakesTheElementTag()
    {
        await VerifyAsync("""
            class Sample
            {
                void M([ValueTag("OrderId")] List<Guid> ids, [ValueTag("ProjectId")] Guid projectId) => _ = ids.Where(id => {|MFTV0001:id == projectId|});
            }
            """);
    }

    [Fact]
    public async Task LambdaParameter_WithTheSameTag_IsNotReported()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderId")] List<Guid> ids, [ValueTag("OrderId")] Guid orderId) => ids.Any(id => id == orderId);
            }
            """);
    }

    [Fact]
    public async Task LambdaParameter_OfAnExpressionTree_TakesTheElementTag()
    {
        await VerifyAsync("""
            class Sample
            {
                void M([ValueTag("OrderId")] IQueryable<Guid> ids, [ValueTag("ProjectId")] Guid projectId) => _ = ids.Where(id => {|MFTV0001:id == projectId|});
            }
            """);
    }

    [Fact]
    public async Task QueryExpressionVariable_TakesTheElementTag()
    {
        await VerifyAsync("""
            class Sample
            {
                void M([ValueTag("OrderId")] List<Guid> ids, [ValueTag("ProjectId")] Guid projectId) => _ = from id in ids where {|MFTV0001:id == projectId|} select id;
            }
            """);
    }

    [Fact]
    public async Task LambdaParameter_OfAnInstanceMethod_TakesTheElementTag()
    {
        await VerifyAsync("""
            class Sample
            {
                static void Load([ValueTag("ProjectId")] Guid projectId) { }

                void M([ValueTag("OrderId")] List<Guid> ids) => ids.ForEach(id => Load({|MFTV0002:id|}));
            }
            """);
    }

    [Fact]
    public async Task Add_ExpectsTheElementTag()
    {
        await VerifyAsync("""
            class Sample
            {
                void M([ValueTag("OrderId")] List<Guid> ids, [ValueTag("OrderId")] Guid orderId, [ValueTag("ProjectId")] Guid projectId)
                {
                    ids.Add(orderId);
                    ids.Add({|MFTV0002:projectId|});
                }
            }
            """);
    }

    [Theory]
    [InlineData("List<Guid>", "ids.Contains({|MFTV0002:projectId|})")]
    [InlineData("List<Guid>", "ids.IndexOf({|MFTV0002:projectId|})")]
    [InlineData("Guid[]", "ids.Contains({|MFTV0002:projectId|})")]
    [InlineData("HashSet<Guid>", "ids.Contains({|MFTV0002:projectId|})")]
    public async Task SearchMethods_ExpectTheElementTag(string collectionType, string expression)
    {
        await VerifyAsync($$"""
            class Sample
            {
                void M([ValueTag("OrderId")] {{collectionType}} ids, [ValueTag("ProjectId")] Guid projectId) => _ = {{expression}};
            }
            """);
    }

    [Fact]
    public async Task Select_TakesTheTagOfTheLambdaBody()
    {
        await VerifyAsync("""
            class Order
            {
                [ValueTag("ProjectId")] public Guid ProjectId { get; set; }
            }

            class Sample
            {
                bool M(List<Order> orders, [ValueTag("OrderId")] Guid orderId) => {|MFTV0001:orders.Select(order => order.ProjectId).First() == orderId|};
            }
            """);
    }

    [Fact]
    public async Task Select_TakesTheReturnTagOfTheMethodGroup()
    {
        await VerifyAsync("""
            class Sample
            {
                [return: ValueTag("ProjectId")]
                static Guid ToProjectId(Guid orderId) => Guid.Empty;

                bool M(List<Guid> ids, [ValueTag("OrderId")] Guid orderId) => {|MFTV0001:ids.Select(ToProjectId).First() == orderId|};
            }
            """);
    }

    [Fact]
    public async Task Select_WithAnIdentityLambda_PreservesTheElementTag()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderId")] List<Guid> ids, [ValueTag("ProjectId")] Guid projectId) => {|MFTV0001:ids.Select(id => id).First() == projectId|};
            }
            """);
    }

    [Fact]
    public async Task Select_WithAnUntaggedLambdaBody_DropsTheElementTag()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderId")] List<Guid> ids, [ValueTag("ProjectName")] string projectName) => ids.Select(id => id.ToString()).First() == projectName;
            }
            """);
    }

    [Fact]
    public async Task DictionaryIndexer_ReturnsTheValueTag()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag(Key = "OrderId", Value = "ProjectId")] Dictionary<Guid, Guid> map, [ValueTag("OrderId")] Guid orderId) => {|MFTV0001:map[orderId] == orderId|};
            }
            """);
    }

    [Theory]
    [InlineData("map[{|MFTV0002:projectId|}]")]
    [InlineData("map.ContainsKey({|MFTV0002:projectId|})")]
    [InlineData("map.Remove({|MFTV0002:projectId|})")]
    public async Task DictionaryKeyArguments_ExpectTheKeyTag(string expression)
    {
        await VerifyAsync($$"""
            class Sample
            {
                void M([ValueTag(Key = "OrderId", Value = "ProjectId")] Dictionary<Guid, Guid> map, [ValueTag("ProjectId")] Guid projectId) => _ = {{expression}};
            }
            """);
    }

    [Fact]
    public async Task DictionaryAdd_ExpectsTheKeyAndValueTags()
    {
        await VerifyAsync("""
            class Sample
            {
                void M([ValueTag(Key = "OrderId", Value = "ProjectId")] Dictionary<Guid, Guid> map, [ValueTag("OrderId")] Guid orderId, [ValueTag("ProjectId")] Guid projectId)
                {
                    map.Add(orderId, projectId);
                    map.Add({|MFTV0002:projectId|}, {|MFTV0002:orderId|});
                }
            }
            """);
    }

    [Fact]
    public async Task DictionaryTryGetValue_TagsTheOutVariableWithTheValueTag()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag(Key = "OrderId", Value = "ProjectId")] Dictionary<Guid, Guid> map, [ValueTag("OrderId")] Guid orderId)
                    => map.TryGetValue(orderId, out var projectId) && {|MFTV0001:projectId == orderId|};
            }
            """);
    }

    [Fact]
    public async Task DictionaryForEach_TagsTheKeyAndTheValueOfThePair()
    {
        await VerifyAsync("""
            class Sample
            {
                void M([ValueTag(Key = "OrderId", Value = "ProjectId")] Dictionary<Guid, Guid> map, [ValueTag("OrderId")] Guid orderId)
                {
                    foreach (var pair in map)
                    {
                        _ = pair.Key == orderId;
                        _ = {|MFTV0001:pair.Value == orderId|};
                    }
                }
            }
            """);
    }

    [Fact]
    public async Task DictionaryKeys_TakeTheKeyTag()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag(Key = "OrderId", Value = "ProjectId")] Dictionary<Guid, Guid> map, [ValueTag("ProjectId")] Guid projectId) => {|MFTV0001:map.Keys.First() == projectId|};
            }
            """);
    }

    [Theory]
    [InlineData("Guid?", "id.Value")]
    [InlineData("Guid?", "id.GetValueOrDefault()")]
    [InlineData("Lazy<Guid>", "id.Value")]
    [InlineData("Task<Guid>", "id.Result")]
    public async Task WrapperValue_TakesTheTagOfTheWrapper(string wrapperType, string expression)
    {
        await VerifyAsync($$"""
            class Sample
            {
                bool M([ValueTag("OrderId")] {{wrapperType}} id, [ValueTag("ProjectId")] Guid projectId) => {|MFTV0001:{{expression}} == projectId|};
            }
            """);
    }

    [Fact]
    public async Task AwaitedValue_TakesTheTagOfTheTask()
    {
        await VerifyAsync("""
            class Sample
            {
                async Task<bool> M([ValueTag("OrderId")] Task<Guid> id, [ValueTag("ProjectId")] Guid projectId) => {|MFTV0001:await id == projectId|};
            }
            """);
    }

    [Theory]
    [InlineData("{|MFTV0002:ids|}")]
    [InlineData("{|MFTV0002:ids.Where(id => id != Guid.Empty)|}")]
    [InlineData("{|MFTV0002:new List<Guid>(ids)|}")]
    [InlineData("{|MFTV0002:[ids[0]]|}")]
    public async Task Collection_FlowsToACollectionWithADifferentTag(string argument)
    {
        await VerifyAsync($$"""
            class Sample
            {
                static void Load([ValueTag("ProjectId")] IEnumerable<Guid> projectIds) { }

                void M([ValueTag("OrderId")] List<Guid> ids) => Load({{argument}});
            }
            """);
    }

    [Fact]
    public async Task AnonymousTypeProperty_TakesTheTagOfItsInitializer()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderId")] Guid orderId, [ValueTag("ProjectId")] Guid projectId)
                {
                    var item = new { OrderId = orderId };
                    return {|MFTV0001:item.OrderId == projectId|};
                }
            }
            """);
    }

    [Fact]
    public async Task AnonymousTypeProjection_KeepsTheElementTag()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderId")] List<Guid> ids, [ValueTag("ProjectId")] Guid projectId) => {|MFTV0001:ids.Select(id => new { Id = id }).First().Id == projectId|};
            }
            """);
    }

    [Fact]
    public async Task ArrayCreation_TakesTheTagOfItsElements()
    {
        await VerifyAsync("""
            class Sample
            {
                static void Load([ValueTag("ProjectId")] Guid[] projectIds) { }

                void M([ValueTag("OrderId")] Guid orderId) => Load({|MFTV0002:new[] { orderId }|});
            }
            """);
    }

    [Fact]
    public async Task SpreadElement_TakesTheTagOfTheSpreadCollection()
    {
        await VerifyAsync("""
            class Sample
            {
                static void Load([ValueTag("ProjectId")] Guid[] projectIds) { }

                void M([ValueTag("OrderId")] List<Guid> orderIds) => Load({|MFTV0002:[.. orderIds]|});
            }
            """);
    }

    [Fact]
    public async Task GenericArrayParameter_BindsTheElementTag()
    {
        await VerifyAsync("""
            class Sample
            {
                static T FirstOf<T>(T[] items) => items[0];

                bool M([ValueTag("OrderId")] Guid[] ids, [ValueTag("ProjectId")] Guid projectId) => {|MFTV0001:FirstOf(ids) == projectId|};
            }
            """);
    }

    [Fact]
    public async Task GenericKeyValuePairResult_TakesTheTagsOfItsArguments()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderId")] Guid orderId, [ValueTag("ProjectId")] Guid projectId) => {|MFTV0001:KeyValuePair.Create(orderId, projectId).Value == orderId|};
            }
            """);
    }

    [Fact]
    public async Task LambdaWithAReturnTag_TagsTheSelectedValues()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M(List<Guid> ids, [ValueTag("OrderId")] Guid orderId) => {|MFTV0001:ids.Select([return: ValueTag("ProjectId")] (Guid id) => Guid.Empty).First() == orderId|};
            }
            """);
    }

    [Fact]
    public async Task NestedCollectionInitializer_ExpectsTheElementTagOfTheMember()
    {
        await VerifyAsync("""
            class Order
            {
                [ValueTag("OrderId")] public List<Guid> RelatedIds { get; } = [];
            }

            class Sample
            {
                Order M([ValueTag("ProjectId")] Guid projectId) => new Order { RelatedIds = { {|MFTV0002:projectId|} } };
            }
            """);
    }

    [Fact]
    public async Task GenericArrayResult_TakesTheTagOfTheBoundTypeParameter()
    {
        await VerifyAsync("""
            class Sample
            {
                static T[] Wrap<T>(T item) => [item];

                bool M([ValueTag("OrderId")] Guid orderId, [ValueTag("ProjectId")] Guid projectId) => {|MFTV0001:Wrap(orderId)[0] == projectId|};
            }
            """);
    }

    [Fact]
    public async Task CollectionInitializer_ReportsElementsWithDifferentTags()
    {
        await VerifyAsync("""
            class Sample
            {
                void M([ValueTag("OrderId")] Guid orderId, [ValueTag("ProjectId")] Guid projectId)
                {
                    _ = new List<Guid> { orderId, {|MFTV0003:projectId|} };
                    _ = new Dictionary<Guid, Guid> { { orderId, projectId }, { {|MFTV0003:projectId|}, projectId } };
                    _ = new Dictionary<Guid, Guid> { [orderId] = projectId, [orderId] = {|MFTV0003:orderId|} };
                    _ = new List</* ValueTag=OrderId */ Guid> { orderId, {|MFTV0002:projectId|} };
                }
            }
            """);
    }

    [Fact]
    public async Task CollectionInitializer_TakesTheTagsOfItsElements()
    {
        await VerifyAsync("""
            class Sample
            {
                static void LoadOrder([ValueTag("OrderId")] Guid orderId) { }

                void M([ValueTag("OrderId")] Guid orderId, [ValueTag("ProjectId")] Guid projectId)
                {
                    var ids = new List<Guid> { projectId };
                    LoadOrder({|MFTV0002:ids[0]|});

                    var map = new Dictionary<Guid, Guid> { [orderId] = projectId };
                    LoadOrder(map.Keys.First());
                    LoadOrder({|MFTV0002:map.Values.First()|});
                }
            }
            """);
    }

    [Fact]
    public async Task LongCallChain_KeepsTheElementTag()
    {
        var chain = string.Concat(Enumerable.Repeat(".Select(x => x)", 40));
        await VerifyAsync($$"""
            class Sample
            {
                static void LoadOrder([ValueTag("OrderId")] Guid orderId) { }

                void M([ValueTag("ProjectId")] List<Guid> projectIds)
                {
                    var ids = projectIds{{chain}};
                    LoadOrder({|MFTV0002:ids.First()|});
                    LoadOrder({|MFTV0002:projectIds{{chain}}.First()|});
                }
            }
            """);
    }

    [Fact]
    public async Task ConfigureAwaitAndWithCancellationKeepTheTags()
    {
        await VerifyAsync("""
            class Sample
            {
                [return: ValueTag("OrderId")]
                static Task<Guid> GetAsync() => Task.FromResult(Guid.Empty);

                [return: ValueTag("OrderId")]
                static ValueTask<Guid> GetValueAsync() => ValueTask.FromResult(Guid.Empty);

                [return: ValueTag("OrderId")]
                static async IAsyncEnumerable<Guid> GetAllAsync()
                {
                    await Task.Yield();
                    yield return Guid.Empty;
                }

                static void Load([ValueTag("ProjectId")] Guid id) { }

                async Task M(System.Threading.CancellationToken cancellationToken)
                {
                    Load({|MFTV0002:await GetAsync().ConfigureAwait(false)|});
                    Load({|MFTV0002:await GetValueAsync().ConfigureAwait(false)|});
                    await foreach (var id in GetAllAsync().WithCancellation(cancellationToken).ConfigureAwait(false))
                    {
                        Load({|MFTV0002:id|});
                    }
                }
            }
            """);
    }

    [Fact]
    public async Task SpansMemoriesAndAsyncStreamsHaveTheTagsOfTheirElements()
    {
        await VerifyAsync("""
            class Sample
            {
                static void Load([ValueTag("ProjectId")] Guid id) { }

                [return: ValueTag("OrderId")]
                static async IAsyncEnumerable<Guid> GetAllAsync([ValueTag("ProjectId")] Guid projectId)
                {
                    await Task.Yield();
                    yield return {|MFTV0002:projectId|};
                }

                void M([ValueTag("OrderId")] Span<Guid> span, [ValueTag("OrderId")] ReadOnlySpan<Guid> readOnlySpan, [ValueTag("OrderId")] Memory<Guid> memory)
                {
                    Load({|MFTV0002:span[0]|});
                    foreach (var id in readOnlySpan)
                    {
                        Load({|MFTV0002:id|});
                    }

                    Load({|MFTV0002:memory.Span[0]|});
                }

                async Task N([ValueTag("ProjectId")] Guid projectId)
                {
                    await foreach (var id in GetAllAsync(projectId))
                    {
                        Load({|MFTV0002:id|});
                    }
                }
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_ForCollectionsOfObject()
    {
        const string Source = """
            class Sample
            {
                [ValueTag("OrderId")] public Guid OrderId;
                [ValueTag("ProjectId")] public Guid ProjectId;

                void M([ValueTag("OrderId")] List<string> codes)
                {
                    var parameters = new Dictionary<string, object> { ["orderId"] = OrderId };
                    parameters["projectId"] = ProjectId;
                    parameters.Add("otherId", ProjectId);
                    parameters["date"] = DateTime.UtcNow;

                    var args = new List<object> { OrderId };
                    args.Add(ProjectId);

                    var array = new object[] { OrderId, 1 };
                    array[1] = ProjectId;

                    object[] expression = [OrderId];
                    expression[0] = ProjectId;

                    object[] spread = [.. codes];
                    spread[0] = ProjectId;

                    List<dynamic> dynamics = [OrderId];
                    dynamics.Add(ProjectId);

                    object value = OrderId;
                    value = ProjectId;

                    var untyped = new List<object>();
                    _ = untyped.Append(OrderId).Append(ProjectId);
                }
            }
            """;
        await VerifyAsync(Source);
        await VerifyStrictAsync(Source);
    }

    [Fact]
    public async Task ReportDiagnostic_ForExplicitlyTaggedObjects()
    {
        await VerifyAsync("""
            class Sample
            {
                [ValueTag("OrderId")] public List<object> OrderIds = [];

                void M([ValueTag("OrderId")] object orderId, [ValueTag("OrderId")] Guid otherOrderId, [ValueTag("ProjectId")] Guid projectId)
                {
                    OrderIds.Add({|MFTV0002:projectId|});

                    object /* ValueTag=OrderId */ tagged = orderId;
                    tagged = {|MFTV0002:projectId|};

                    var copy = orderId;
                    copy = {|MFTV0002:projectId|};

                    var ids = new List<Guid> { otherOrderId };
                    ids.Add({|MFTV0002:projectId|});
                }
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForAssignmentsThroughAnIndexFromTheEnd()
    {
        await VerifyAsync("""
            class Sample
            {
                void M([ValueTag("OrderId")] List<Guid> ids, [ValueTag("OrderId")] Guid[] array, [ValueTag("ProjectId")] Guid projectId, [ValueTag("OrderId")] Guid orderId)
                {
                    ids[0] = {|MFTV0002:projectId|};
                    ids[^1] = {|MFTV0002:projectId|};
                    ids[^1] = orderId;

                    Span<Guid> span = array;
                    span[^1] = {|MFTV0002:projectId|};
                }
            }
            """);
    }
}
