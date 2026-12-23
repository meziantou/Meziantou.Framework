namespace Meziantou.Framework.Tests;

public sealed class ComparedValuesRuleTests : TaggedValuesAnalyzerTestBase
{
    [Theory]
    [InlineData("==")]
    [InlineData("!=")]
    [InlineData("<")]
    [InlineData("<=")]
    [InlineData(">")]
    [InlineData(">=")]
    public async Task ReportDiagnostic_WhenOperandsHaveDifferentTags(string op)
    {
        await VerifyAsync($$"""
            class Sample
            {
                bool M([ValueTag("OrderId")] Guid orderId, [ValueTag("ProjectId")] Guid projectId) => {|MFTV0001:orderId {{op}} projectId|};
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_WhenOperandsHaveTheSameTag()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderId")] Guid orderId1, [ValueTag("OrderId")] Guid orderId2) => orderId1 == orderId2;
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_WhenTagsOnlyDifferByCase()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderId")] Guid orderId1, [ValueTag("orderid")] Guid orderId2) => orderId1 == orderId2;
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_WhenOneOperandIsNotTagged()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderId")] Guid orderId, Guid other) => orderId == other || orderId == Guid.Empty || orderId == Guid.NewGuid();
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_WhenUnionsShareATag()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderId", "ProjectId")] Guid id, [ValueTag("ProjectId")] Guid projectId) => id == projectId;
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_WhenUnionsShareNoTag()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderId", "ProjectId")] Guid id, [ValueTag("CustomerId")] Guid customerId) => {|MFTV0001:id == customerId|};
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForFieldsPropertiesAndMethodReturnValues()
    {
        await VerifyAsync("""
            class Order
            {
                [ValueTag("OrderId")] public Guid Id { get; set; }
                [ValueTag("ProjectId")] public Guid ProjectId;

                [return: ValueTag("CustomerId")]
                public Guid GetCustomerId() => Guid.Empty;

                bool M(Order other) => {|MFTV0001:Id == other.ProjectId|} || {|MFTV0001:GetCustomerId() == other.Id|};
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForEqualsAndCompareMethods()
    {
        await VerifyAsync("""
            class Sample
            {
                void M([ValueTag("OrderId")] Guid orderId, [ValueTag("ProjectId")] Guid projectId, [ValueTag("OrderName")] string orderName, [ValueTag("ProjectName")] string projectName)
                {
                    _ = {|MFTV0001:orderId.Equals(projectId)|};
                    _ = {|MFTV0001:orderId.CompareTo(projectId)|};
                    _ = {|MFTV0001:object.Equals(orderId, projectId)|};
                    _ = {|MFTV0001:EqualityComparer<Guid>.Default.Equals(orderId, projectId)|};
                    _ = {|MFTV0001:Comparer<Guid>.Default.Compare(orderId, projectId)|};
                    _ = {|MFTV0001:string.Equals(orderName, projectName, StringComparison.Ordinal)|};
                    _ = {|MFTV0001:StringComparer.Ordinal.Equals(orderName, projectName)|};
                }
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForTupleElements()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderId")] Guid orderId, [ValueTag("ProjectId")] Guid projectId, int a) => ({|MFTV0001:orderId|}, a) == (projectId, a);
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForTheElementsOfTupleLocals()
    {
        await VerifyAsync("""
            class Sample
            {
                void M([ValueTag("OrderId")] Guid orderId, [ValueTag("ProjectId")] Guid projectId, int a)
                {
                    var orders = (orderId, orderId);
                    var projects = (projectId, projectId);
                    var copy = projects;
                    var mixed = (orderId, projectId);
                    _ = {|MFTV0001:orders == projects|};
                    _ = {|MFTV0001:orders != copy|};
                    _ = ({|MFTV0001:orderId|}, projectId) == projects;
                    _ = projects == ({|MFTV0001:orderId|}, projectId);
                    _ = mixed == (orderId, projectId);
                    _ = mixed == mixed;
                    _ = mixed == ({|MFTV0001:mixed.Item2|}, {|MFTV0001:mixed.Item1|});
                }
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForTheElementsOfNestedTupleLocals()
    {
        await VerifyAsync("""
            class Sample
            {
                void M([ValueTag("OrderId")] Guid orderId, [ValueTag("ProjectId")] Guid projectId, int a)
                {
                    var inner = (orderId, a);
                    var outer = (inner, projectId);
                    var other = ((projectId, a), projectId);
                    _ = {|MFTV0001:outer == other|};
                    _ = outer == ((orderId, a), projectId);
                    _ = outer.Item1 == (orderId, a);
                    _ = ({|MFTV0001:outer.Item1.Item1|}, a) == (projectId, a);
                }
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForLiftedNullableComparison()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderId")] Guid? orderId, [ValueTag("ProjectId")] Guid projectId) => {|MFTV0001:orderId == projectId|} || {|MFTV0001:orderId.Value == projectId|};
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_WhenTheTagIsDroppedByCastingThroughObject()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderId")] Guid orderId, [ValueTag("ProjectId")] Guid projectId) => (Guid)(object)orderId == projectId;
            }
            """);
    }

    [Theory]
    [InlineData("orderId + 1")]
    [InlineData("1 + orderId")]
    [InlineData("orderId - offset")]
    [InlineData("orderId * 2")]
    [InlineData("2 * orderId")]
    [InlineData("orderId / 2")]
    [InlineData("-orderId")]
    [InlineData("+orderId")]
    [InlineData("(orderId + 1) * 2")]
    [InlineData("orderId++")]
    [InlineData("--orderId")]
    [InlineData("(orderId += 1)")]
    public async Task ReportDiagnostic_WhenArithmeticKeepsTheTag(string expression)
    {
        await VerifyAsync($$"""
            class Sample
            {
                bool M([ValueTag("OrderId")] int orderId, [ValueTag("ProjectId")] int projectId, int offset) => {|MFTV0001:{{expression}} == projectId|};
            }
            """);
    }

    [Theory]
    [InlineData("orderId % 10")]
    [InlineData("orderId & 0xFF")]
    [InlineData("orderId << 1")]
    [InlineData("orderId * orderCount")]
    [InlineData("orderId / orderCount")]
    public async Task NoDiagnostic_WhenArithmeticCreatesAnotherKindOfValue(string expression)
    {
        await VerifyAsync($$"""
            class Sample
            {
                bool M([ValueTag("OrderId")] int orderId, [ValueTag("OrderCount")] int orderCount, [ValueTag("ProjectId")] int projectId) => ({{expression}}) == projectId;
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForDecimalArithmetic()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("Price")] decimal price, [ValueTag("Discount")] decimal discount) => {|MFTV0001:price * 2 == discount|};
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_ForMemberAccess()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderId")] int orderId, [ValueTag("ProjectId")] int projectId) => orderId.ToString() == projectId.ToString();
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_ForStringConcatenation()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("UserName")] string userName, [ValueTag("Email")] string email) => userName + "@example.com" == email;
            }
            """);
    }

    [Fact]
    public async Task UserDefinedOperator_TakesTheTagOfItsReturnValue()
    {
        await VerifyAsync("""
            readonly record struct Distance(double Value)
            {
                [return: ValueTag("Meters")]
                public static Distance operator +(Distance left, Distance right) => new(left.Value + right.Value);

                public static Distance operator -(Distance left, Distance right) => new(left.Value - right.Value);
            }

            class Sample
            {
                bool M([ValueTag("Meters")] Distance a, [ValueTag("Meters")] Distance b, [ValueTag("Feet")] Distance feet)
                    => {|MFTV0001:a + b == feet|} || a - b == feet;
            }
            """);
    }

    [Fact]
    public async Task UserDefinedOperator_DoesNotKeepTheTagOfItsOperands()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("DueDate")] DateTime dueDate, [ValueTag("StartDate")] DateTime startDate, [ValueTag("Timeout")] TimeSpan timeout)
                    => dueDate - startDate == timeout;
            }
            """);
    }

    [Fact]
    public async Task UserDefinedConversion_TakesTheTagOfItsReturnValue()
    {
        await VerifyAsync("""
            readonly record struct Distance(double Value)
            {
                [return: ValueTag("Meters")]
                public static implicit operator double(Distance distance) => distance.Value;
            }

            class Sample
            {
                bool M(Distance distance, [ValueTag("Feet")] double feet) => {|MFTV0001:distance == feet|};
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_WithNumericAndStringValues()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderId")] int orderId, [ValueTag("ProjectId")] long projectId, [ValueTag("Email")] string email, [ValueTag("UserName")] string userName)
                    => {|MFTV0001:orderId == projectId|} || {|MFTV0001:email == userName|};
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForLiftedArithmetic()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderId")] int? orderId, [ValueTag("ProjectId")] int projectId) => {|MFTV0001:orderId + 1 == projectId|};
            }
            """);
    }

    [Fact]
    public async Task UserDefinedUnaryOperators_TakeTheTagOfTheirReturnValue()
    {
        await VerifyAsync("""
            readonly record struct Distance(double Value)
            {
                [return: ValueTag("Meters")]
                public static Distance operator -(Distance value) => new(-value.Value);

                [return: ValueTag("Meters")]
                public static Distance operator ++(Distance value) => new(value.Value + 1);
            }

            class Sample
            {
                bool M(Distance distance, [ValueTag("Feet")] Distance feet) => {|MFTV0001:-distance == feet|} || {|MFTV0001:distance++ == feet|};
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_ForCompareMethodsWithDifferentParameterTypes()
    {
        await VerifyAsync("""
            class Sample
            {
                int M([ValueTag("OrderName")] string orderName, [ValueTag("ProjectName")] string projectName) => string.Compare(orderName, 0, projectName, 0, 1, StringComparison.Ordinal);
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForEqualsWithAComparisonType()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderCode")] string orderCode, [ValueTag("ProjectCode")] string projectCode)
                    => {|MFTV0001:orderCode.Equals(projectCode, StringComparison.Ordinal)|} || orderCode.Equals(orderCode, StringComparison.Ordinal);
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForReorderedNamedArguments()
    {
        await VerifyAsync("""
            class Sample
            {
                void M([ValueTag("OrderId")] Guid orderId, [ValueTag("ProjectId")] Guid projectId, [ValueTag("OrderName")] string orderName, [ValueTag("ProjectName")] string projectName)
                {
                    _ = {|MFTV0001:string.Equals(comparisonType: StringComparison.Ordinal, a: orderName, b: projectName)|};
                    _ = {|MFTV0001:string.Equals(b: projectName, comparisonType: StringComparison.Ordinal, a: orderName)|};
                    _ = {|MFTV0001:string.Compare(comparisonType: StringComparison.Ordinal, strA: orderName, strB: projectName)|};
                    _ = {|MFTV0001:orderName.Equals(comparisonType: StringComparison.Ordinal, value: projectName)|};
                    _ = {|MFTV0001:StringComparer.Ordinal.Equals(y: projectName, x: orderName)|};
                    _ = {|MFTV0001:EqualityComparer<Guid>.Default.Equals(y: projectId, x: orderId)|};
                    _ = string.Equals(comparisonType: StringComparison.Ordinal, a: orderName, b: orderName);
                }
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_ForReorderedNamedArgumentsWithDifferentParameterTypes()
    {
        await VerifyAsync("""
            class Sample
            {
                int M([ValueTag("OrderName")] string orderName, [ValueTag("ProjectName")] string projectName)
                    => string.Compare(length: 1, indexA: 0, strA: orderName, comparisonType: StringComparison.Ordinal, indexB: 0, strB: projectName);
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_ForTheCharactersOfTaggedStrings()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderCode")] string orderCode, [ValueTag("ProjectCode")] string projectCode)
                    => orderCode.First() == projectCode.First() || orderCode[0] == projectCode[0] || orderCode.Last() == projectCode.Max();
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForArithmeticOnNumbersOfTheFramework()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderIndex")] Int128 order, [ValueTag("ProjectIndex")] Int128 project, [ValueTag("OrderIndex")] System.Numerics.BigInteger orderNumber, [ValueTag("ProjectIndex")] System.Numerics.BigInteger projectNumber)
                    => {|MFTV0001:order + 1 == project|} || {|MFTV0001:orderNumber * 2 == projectNumber|};
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForTheElementsOfATuple()
    {
        await VerifyAsync("""
            class Sample
            {
                bool M([ValueTag("OrderId")] Guid orderId, [ValueTag("ProjectId")] Guid projectId)
                {
                    var pair = (orderId, projectId);
                    return pair.Item1 == orderId && {|MFTV0001:pair.projectId == orderId|};
                }
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForPatternsWithATaggedConstant()
    {
        await VerifyAsync("""
            static class OrderStatus { [ValueTag("OrderStatus")] public const int Open = 1; }
            static class ProjectStatus { [ValueTag("ProjectStatus")] public const int Open = 1; [ValueTag("ProjectStatus")] public const int Closed = 2; }
            class Order { [ValueTag("OrderStatus")] public int Status { get; set; } }

            class Sample
            {
                int M([ValueTag("OrderStatus")] int status, [ValueTag("OrderStatus")] int? optional, Order order, [ValueTag("OrderStatus")] int[] all, [ValueTag(Key = "OrderStatus")] Dictionary<int, int> map)
                {
                    _ = {|MFTV0001:status == ProjectStatus.Open|};
                    _ = status is {|MFTV0001:ProjectStatus.Open|};
                    _ = status is not {|MFTV0001:ProjectStatus.Open|};
                    _ = status is {|MFTV0001:> ProjectStatus.Open|};
                    _ = status is OrderStatus.Open or {|MFTV0001:ProjectStatus.Closed|};
                    _ = optional is {|MFTV0001:ProjectStatus.Open|};
                    _ = order is { Status: {|MFTV0001:ProjectStatus.Open|} };
                    _ = all is [{|MFTV0001:ProjectStatus.Open|}, ..];
                    _ = map.First() is ({|MFTV0001:ProjectStatus.Open|}, _);
                    _ = (status, 0) is ({|MFTV0001:ProjectStatus.Open|}, 0);
                    switch (status)
                    {
                        {|MFTV0001:case ProjectStatus.Open:|}
                        case OrderStatus.Open + 5:
                            break;
                    }

                    switch (status)
                    {
                        case {|MFTV0001:ProjectStatus.Open|} when order is not null:
                        case {|MFTV0001:> ProjectStatus.Closed|}:
                            break;
                    }

                    return status switch { {|MFTV0001:ProjectStatus.Open|} => 1, _ => 0 };
                }
            }
            """);
    }

    [Fact]
    public async Task NoDiagnostic_ForPatternsWithTheSameTagOrAnUntaggedConstant()
    {
        await VerifyAsync("""
            static class OrderStatus { [ValueTag("OrderStatus")] public const int Open = 1; }

            class Sample
            {
                int M([ValueTag("OrderStatus")] int status, int untagged)
                {
                    _ = status is OrderStatus.Open;
                    _ = status is 1 or > 5;
                    _ = untagged is OrderStatus.Open;
                    switch (status) { case OrderStatus.Open: case 2: break; }
                    return status switch { OrderStatus.Open => 1, 3 => 2, _ => 0 };
                }
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForStringCompareOrdinal()
    {
        await VerifyAsync("""
            class Sample
            {
                void M([ValueTag("OrderId")] string orderId, [ValueTag("ProjectId")] string projectId)
                {
                    _ = {|MFTV0001:string.CompareOrdinal(orderId, projectId)|};
                    _ = string.CompareOrdinal(orderId, orderId);
                }
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForIndexesFromTheEndAndRanges()
    {
        await VerifyAsync("""
            class Sample
            {
                void M([ValueTag("OrderId")] List<Guid> ids, [ValueTag("OrderId")] Guid[] array, [ValueTag("ProjectId")] Guid projectId, [ValueTag("Code")] string code, [ValueTag("Other")] string other)
                {
                    _ = {|MFTV0001:array[^1] == projectId|};
                    _ = {|MFTV0001:ids[^1] == projectId|};
                    _ = {|MFTV0001:ids[1..][0] == projectId|};

                    ReadOnlySpan<Guid> span = array;
                    _ = {|MFTV0001:span[^1] == projectId|};
                    _ = {|MFTV0001:span[1..][0] == projectId|};
                    _ = {|MFTV0001:span[1..][^1] == projectId|};

                    _ = code[1..] == other;
                    _ = code[^1] == other[^1];
                }
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForTheRangeVariablesOfAQuery()
    {
        await VerifyAsync("""
            class Order { [ValueTag("OrderId")] public Guid Id; [ValueTag("ProjectId")] public Guid ProjectId; }
            class Project { [ValueTag("ProjectId")] public Guid Id; }

            class Sample
            {
                void M([ValueTag("OrderId")] List<Guid> orderIds, [ValueTag("ProjectId")] List<Guid> projectIds, List<Order> orders, List<Project> projects, [ValueTag("ProjectId")] Guid projectId, [ValueTag("Code")] List<string> codes)
                {
                    _ = from id in orderIds where {|MFTV0001:id == projectId|} select id;
                    _ = from order in orders let id = order.Id where {|MFTV0001:id == projectId|} select id;
                    _ = from order in orders let id = order.Id let other = id where {|MFTV0001:other == projectId|} select id;
                    _ = from id in orderIds from order in orders where {|MFTV0001:id == projectId|} select id;
                    _ = from order in orders from id in orderIds where {|MFTV0001:id == projectId|} select id;
                    _ = from order in orders join id in projectIds on order.ProjectId equals id where {|MFTV0001:id == order.Id|} select id;
                    _ = from order in orders join id in projectIds on order.ProjectId equals id into matches where {|MFTV0001:matches.First() == order.Id|} select order;
                    _ = from order in orders let id = order.ProjectId where id == projectId select id;
                    _ = from code in codes from c in code let d = c where d.ToString() == code select d;
                    _ = orders.Select(order => new { order.Id }).Where(row => {|MFTV0001:row.Id == projectId|});
                }
            }
            """);
    }

    [Fact]
    public async Task ReportDiagnostic_ForAConstantOfALongPattern()
    {
        // Each alternative is one level deeper than the next one
        var alternatives = string.Concat(Enumerable.Range(1, 500).Select(value => " or " + value.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        await VerifyAsync($$"""
            class Sample
            {
                [ValueTag("ProjectStatus")] private const int Open = -1;

                bool M([ValueTag("OrderStatus")] int status) => status is {|MFTV0001:Open|}{{alternatives}};
            }
            """);
    }
}
