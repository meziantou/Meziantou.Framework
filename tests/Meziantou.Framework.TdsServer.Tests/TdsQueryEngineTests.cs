using System.Data;
using System.Globalization;
using System.Linq.Expressions;
using System.Net;
using System.Security.Claims;
using System.Text;
using Meziantou.Framework.Tds.Handler;
using Meziantou.Framework.Tds.QueryEngine;
using Microsoft.Data.SqlClient;
using Meziantou.Xunit;

namespace Meziantou.Framework.Tds.Tests;

[RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
public sealed class TdsQueryEngineTests
{
    [Fact]
    public async Task SqlClient_QueryEngine_SelectColumns_ReturnsProjectedColumns()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id, Name
                    FROM customers
                    """;
            },
            """
            Id Name
            1 Alice
            2 Bob
            4 David
            """,
            expectedMaterializedQueries: "Customer[].Select(customer => new TdsProjection() {Id = customer.Id, Name = customer.Name})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_QueryRootFactory_CanFilterUsingUserContext()
    {
        var queryEngineOptions = new TdsQueryEngineOptions();
        queryEngineOptions.AddQueryRoot(
            "customers",
            context =>
            {
                var userIdClaim = context.UserContext?.FindFirstValue(ClaimTypes.NameIdentifier);
                if (!int.TryParse(userIdClaim, NumberStyles.Integer, CultureInfo.InvariantCulture, out var userId))
                {
                    return Array.Empty<Customer>().AsQueryable();
                }

                return GetCustomers().Where(customer => customer.Id == userId).AsQueryable();
            });

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id, Name
                    FROM customers
                    """;
            },
            expected: """
                Id Name
                2 Bob
                """,
            expectedMaterializedQueries: null,
            userContext: CreateUserContext("2"));
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ParameterNames_AreTypeBasedAndUnique()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id == 1)).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ParameterNames_AreTypeBasedInSelect()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id, Name
                    FROM customers
                    """;
            },
            """
            Id Name
            1 Alice
            2 Bob
            4 David
            """,
            expectedMaterializedQueries: "Customer[].Select(customer => new TdsProjection() {Id = customer.Id, Name = customer.Name})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ParameterNames_AreTypeBasedInJoinSelect()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT c1.Id
                    FROM customers c1
                    INNER JOIN customers c2 ON c1.Id = c2.Id
                    """;
            },
            """
            Id
            1
            2
            4
            """,
            expectedMaterializedQueries: "Customer[].Join(Customer[], customer => customer.Id, customer2 => customer2.Id, (customer3, customer4) => new TdsCarrier() {c1 = customer3, c2 = customer4}).Select(carrier => new TdsProjection() {Id = carrier.c1.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_LeftJoin_ReturnsRowsWithNullsForMissingMatches()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT c.Id, o.Region
                    FROM customers c
                    LEFT JOIN orders o ON c.Id = o.Id
                    ORDER BY c.Id
                    """;
            },
            """
            Id Region
            1 North
            2 North
            4 NULL
            """,
            expectedMaterializedQueries: "Customer[].LeftJoin(Order[], customer => customer.Id, order => order.Id, (customer2, order2) => new TdsCarrier() {c = customer2, o = order2}).OrderBy(carrier => carrier.c.Id).Select(carrier2 => new TdsProjection() {Id = carrier2.c.Id, Region = IIF((carrier2.o == null), null, carrier2.o.Region)})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_InnerJoin_DoesNotMatchNullKeys()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT n1.Id AS LeftId, n2.Id AS RightId
                    FROM nullable_customers n1
                    INNER JOIN nullable_customers n2 ON n1.Name = n2.Name
                    ORDER BY n1.Id
                    """;
            },
            """
            LeftId RightId
            1 1
            2 2
            """,
            expectedMaterializedQueries: "NullableCustomer[].Where(nullableCustomer => (nullableCustomer.Name != null)).Join(NullableCustomer[].Where(nullableCustomer2 => (nullableCustomer2.Name != null)), nullableCustomer3 => nullableCustomer3.Name, nullableCustomer4 => nullableCustomer4.Name, (nullableCustomer5, nullableCustomer6) => new TdsCarrier() {n1 = nullableCustomer5, n2 = nullableCustomer6}).OrderBy(carrier => carrier.n1.Id).Select(carrier2 => new TdsProjection() {LeftId = carrier2.n1.Id, RightId = carrier2.n2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_LeftJoin_DoesNotMatchNullKeys()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT n1.Id AS LeftId, n2.Id AS RightId
                    FROM nullable_customers n1
                    LEFT JOIN nullable_customers n2 ON n1.Score = n2.Score
                    ORDER BY n1.Id
                    """;
            },
            """
            LeftId RightId
            1 1
            2 2
            3 NULL
            """,
            expectedMaterializedQueries: "NullableCustomer[].LeftJoin(NullableCustomer[].Where(nullableCustomer => (nullableCustomer.Score != null)), nullableCustomer2 => nullableCustomer2.Score, nullableCustomer3 => nullableCustomer3.Score, (nullableCustomer4, nullableCustomer5) => new TdsCarrier() {n1 = nullableCustomer4, n2 = nullableCustomer5}).OrderBy(carrier => carrier.n1.Id).Select(carrier2 => new TdsProjection() {LeftId = carrier2.n1.Id, RightId = IIF((carrier2.n2 == null), null, Convert(carrier2.n2.Id, Nullable`1))})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_RightJoin_DoesNotMatchNullKeys()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT n1.Id AS LeftId, n2.Id AS RightId
                    FROM nullable_customers n1
                    RIGHT JOIN nullable_customers n2 ON n1.Name = n2.Name
                    ORDER BY n2.Id
                    """;
            },
            """
            LeftId RightId
            1 1
            2 2
            NULL 3
            """,
            expectedMaterializedQueries: "NullableCustomer[].Where(nullableCustomer => (nullableCustomer.Name != null)).RightJoin(NullableCustomer[], nullableCustomer2 => nullableCustomer2.Name, nullableCustomer3 => nullableCustomer3.Name, (nullableCustomer4, nullableCustomer5) => new TdsCarrier() {n1 = nullableCustomer4, n2 = nullableCustomer5}).OrderBy(carrier => carrier.n2.Id).Select(carrier2 => new TdsProjection() {LeftId = IIF((carrier2.n1 == null), null, Convert(carrier2.n1.Id, Nullable`1)), RightId = carrier2.n2.Id})");
    }

#if NET11_0_OR_GREATER
    [Fact]
    public async Task SqlClient_QueryEngine_FullJoin_DoesNotMatchNullKeys()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT n1.Id AS LeftId, n2.Id AS RightId
                    FROM nullable_customers n1
                    FULL JOIN nullable_customers n2 ON n1.Name = n2.Name
                    """;
            },
            """
            LeftId RightId
            1 1
            2 2
            3 NULL
            NULL 3
            """,
            expectedMaterializedQueries: "NullableCustomer[].FullJoin(NullableCustomer[], nullableCustomer => nullableCustomer.Name, nullableCustomer2 => nullableCustomer2.Name, (nullableCustomer3, nullableCustomer4) => new TdsCarrier() {n1 = nullableCustomer3, n2 = nullableCustomer4}, null).Select(carrier => new TdsProjection() {LeftId = IIF((carrier.n1 == null), null, Convert(carrier.n1.Id, Nullable`1)), RightId = IIF((carrier.n2 == null), null, Convert(carrier.n2.Id, Nullable`1))})");
    }
#endif

    [Fact]
    public async Task SqlClient_QueryEngine_InnerJoin_NonNullableKeyWithNullableKey_DoesNotMatchNull()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT o.Id, n.Id AS NullableId
                    FROM orders o
                    INNER JOIN nullable_customers n ON o.Amount = n.Score
                    """;
            },
            """
            Id NullableId
            3 2
            """,
            expectedMaterializedQueries: "Order[].Join(NullableCustomer[].Where(nullableCustomer => (nullableCustomer.Score != null)), order => Convert(order.Amount, Nullable`1), nullableCustomer2 => nullableCustomer2.Score, (order2, nullableCustomer3) => new TdsCarrier() {o = order2, n = nullableCustomer3}).Select(carrier => new TdsProjection() {Id = carrier.o.Id, NullableId = carrier.n.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_RightJoin_ReturnsRowsFromRightSource()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT o.Id, o.Region
                    FROM customers c
                    RIGHT JOIN orders o ON c.Id = o.Id
                    ORDER BY o.Id
                    """;
            },
            """
            Id Region
            1 North
            2 North
            3 South
            """,
            expectedMaterializedQueries: "Customer[].RightJoin(Order[], customer => customer.Id, order => order.Id, (customer2, order2) => new TdsCarrier() {c = customer2, o = order2}).OrderBy(carrier => carrier.o.Id).Select(carrier2 => new TdsProjection() {Id = carrier2.o.Id, Region = carrier2.o.Region})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_RightJoin_ThenInnerJoin_LeftSourceStaysNullable()
    {
        await ExecuteQuery(
            CreateQueryEngineOptions(),
            command =>
            {
                command.CommandText = """
                    SELECT c.Id, o.Id AS OrderId, n.Id AS NullableId
                    FROM customers c
                    RIGHT JOIN orders o ON c.Id = o.Id
                    INNER JOIN nullable_customers n ON o.Amount = n.Score
                    """;
            },
            """
            Id OrderId NullableId
            NULL 3 2
            """,
            expectedMaterializedQueries: null);
    }

    [Theory]
    [InlineData("SELECT c.Id, o.Id AS OrderId FROM customers c INNER JOIN orders o2 ON c.Id = o2.Id RIGHT JOIN orders o ON c.Id = o.Id ORDER BY o.Id", "Id OrderId\n1 1\n2 2\nNULL 3")]
    [InlineData("SELECT c.Id, o3.Id AS OrderId FROM customers c LEFT JOIN (orders o2 INNER JOIN orders o3 ON o2.Id = o3.Id) ON c.Id = o2.Id ORDER BY c.Id", "Id OrderId\n1 1\n2 2\n4 NULL")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task SqlClient_QueryEngine_OuterJoin_WithJoinOnItsNullableSide(string commandText, string expected)
    {
        await ExecuteQuery(
            CreateQueryEngineOptions(),
            command => command.CommandText = commandText,
            expected,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_OuterJoin_WithJoinOfStructRowsOnItsNullableSide()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        queryEngineOptions.AddQueryRoot("struct_rows", _ => new[] { new StructRow(1), new StructRow(2) }.AsQueryable());
        await ExecuteQuery(
            queryEngineOptions,
            command => command.CommandText = "SELECT c.Id, o.Id AS OrderId FROM struct_rows s INNER JOIN customers c ON s.Id = c.Id RIGHT JOIN orders o ON c.Id = o.Id ORDER BY o.Id",
            """
            Id OrderId
            1 1
            2 2
            NULL 3
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_RightJoin_CorrelatedSubqueryReadsNullableLeftSource()
    {
        await ExecuteQuery(
            CreateQueryEngineOptions(),
            command =>
            {
                command.CommandText = """
                    SELECT o.Id, (SELECT SUM(o2.Amount) FROM orders o2 WHERE o2.Id = c.Id) AS Total
                    FROM customers c
                    RIGHT JOIN orders o ON c.Id = o.Id
                    ORDER BY o.Id
                    """;
            },
            """
            Id Total
            1 10
            2 20
            3 NULL
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_FullJoin_ReturnsRowsFromBothSources()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

#if NET11_0_OR_GREATER
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT c.Id AS CustomerId, o.Id AS OrderId, c.Name, o.Region
                    FROM customers c
                    FULL JOIN orders o ON c.Id = o.Id
                    """;
            },
            """
            CustomerId OrderId Name Region
            1 1 Alice North
            2 2 Bob North
            4 NULL David NULL
            NULL 3 NULL South
            """,
            expectedMaterializedQueries: "Customer[].FullJoin(Order[], customer => customer.Id, order => order.Id, (customer2, order2) => new TdsCarrier() {c = customer2, o = order2}, null).Select(carrier => new TdsProjection() {CustomerId = IIF((carrier.c == null), null, Convert(carrier.c.Id, Nullable`1)), OrderId = IIF((carrier.o == null), null, Convert(carrier.o.Id, Nullable`1)), Name = IIF((carrier.c == null), null, carrier.c.Name), Region = IIF((carrier.o == null), null, carrier.o.Region)})");
#else
        await ExecuteQueryExpectingServerError(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT c.Id AS CustomerId, o.Id AS OrderId, c.Name, o.Region
                    FROM customers c
                    FULL JOIN orders o ON c.Id = o.Id
                    """;
            },
            expectedMessageContains: "FULL JOIN requires .NET 11 or later.");
#endif
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ParameterNames_AreTypeBasedInCorrelatedSubquery()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT c.Id
                    FROM customers c
                    WHERE EXISTS (SELECT 1
                    FROM orders o
                    WHERE o.Id = c.Id)
                    ORDER BY c.Id
                    """;
            },
            """
            Id
            1
            2
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => Order[].Where(order => (order.Id == customer.Id)).Any()).OrderBy(customer2 => customer2.Id).Select(customer3 => new TdsProjection() {Id = customer3.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_SelectDistinct_ReturnsDistinctRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT DISTINCT Region
                    FROM orders
                    ORDER BY Region
                    """;
            },
            """
            Region
            North
            South
            """,
            expectedMaterializedQueries: "Order[].OrderBy(order => order.Region).Select(order2 => new TdsProjection() {Region = order2.Region}).Distinct()");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_SelectDistinctWithOffsetFetch_PaginatesDistinctRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT DISTINCT Region
                    FROM orders
                    ORDER BY Region
                    OFFSET 1 ROWS
                    FETCH NEXT 1 ROWS ONLY
                    """;
            },
            """
            Region
            South
            """,
            expectedMaterializedQueries: "Order[].OrderBy(order => order.Region).Select(order2 => new TdsProjection() {Region = order2.Region}).Distinct().Skip(1).Take(1)");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Union_ReturnsDistinctRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE Id <= 2
                    UNION SELECT Id
                    FROM customers
                    WHERE Id >= 2
                    ORDER BY Id
                    """;
            },
            """
            Id
            1
            2
            4
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id <= 2)).Select(customer2 => new TdsProjection() {Id = customer2.Id}).Union(Customer[].Where(customer3 => (customer3.Id >= 2)).Select(customer4 => new TdsProjection() {Id = customer4.Id})).OrderBy(projection => projection.Id)");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Cte_ReturnsRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    WITH filtered_customers AS
                    (
                        SELECT Id, Name
                        FROM customers
                        WHERE Id > 1
                    )
                    SELECT Id
                    FROM filtered_customers
                    ORDER BY Id
                    """;
            },
            """
            Id
            2
            4
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id > 1)).Select(customer2 => new TdsProjection() {Id = customer2.Id, Name = customer2.Name}).OrderBy(projection => projection.Id).Select(projection2 => new TdsProjection() {Id = projection2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_CteColumnList_ReturnsRenamedColumns()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    WITH filtered_customers(CustomerId, CustomerName) AS
                    (
                        SELECT Id, Name
                        FROM customers
                        WHERE Id = 1
                    )
                    SELECT CustomerId, CustomerName
                    FROM filtered_customers
                    """;
            },
            """
            CustomerId CustomerName
            1 Alice
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id == 1)).Select(customer2 => new TdsProjection() {Id = customer2.Id, Name = customer2.Name}).Select(projection => new TdsProjection() {CustomerId = projection.Id, CustomerName = projection.Name}).Select(projection2 => new TdsProjection() {CustomerId = projection2.CustomerId, CustomerName = projection2.CustomerName})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_NonAggregateFunctions_ReturnsComputedColumns()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT UPPER(Name) AS UpperName, LEN(Name) AS NameLength
                    FROM customers
                    WHERE Id = 1
                    """;
            },
            """
            UpperName NameLength
            ALICE 5
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id == 1)).Select(customer2 => new TdsProjection() {UpperName = IIF((customer2.Name == null), null, customer2.Name.ToUpperInvariant()), NameLength = IIF((customer2.Name == null), null, Convert(LengthCore(customer2.Name), Nullable`1))})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_CustomFunctionMapping_UsesConfiguredMethod()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        queryEngineOptions.AddScalarFunction(
            "UPPER",
            arguments =>
            {
                if (arguments.Count != 1)
                {
                    throw new InvalidOperationException("UPPER requires exactly one argument.");
                }

                return Expression.Call(arguments[0], typeof(string).GetMethod(nameof(string.ToUpper), Type.EmptyTypes)!);
            });

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT UPPER(Name) AS UpperName
                    FROM customers
                    WHERE Id = 1
                    """;
            },
            """
            UpperName
            ALICE
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id == 1)).Select(customer2 => new TdsProjection() {UpperName = customer2.Name.ToUpper()})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_StringConcatenationAndArithmetic_ReturnsComputedColumns()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Name + Name AS NameConcat, Id + Id AS SumId
                    FROM customers
                    WHERE Id = 1
                    """;
            },
            """
            NameConcat SumId
            AliceAlice 2
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id == 1)).Select(customer2 => new TdsProjection() {NameConcat = ConcatenateCore(customer2.Name, customer2.Name), SumId = (customer2.Id + customer2.Id)})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_StringConcatenationPlusOperator_ReturnsComputedColumn()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Name + '!' AS Value
                    FROM customers
                    WHERE Id = 1
                    """;
            },
            """
            Value
            Alice!
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id == 1)).Select(customer2 => new TdsProjection() {Value = ConcatenateCore(customer2.Name, \"!\")})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_StringConcatenationDoublePipeOperator_ReturnsComputedColumn()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Name || '!' AS Value
                    FROM customers
                    WHERE Id = 1
                    """;
            },
            """
            Value
            Alice!
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id == 1)).Select(customer2 => new TdsProjection() {Value = ConcatenateCore(customer2.Name, \"!\")})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ArithmeticAdditionOperator_ReturnsComputedColumn()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id + 1 AS Value
                    FROM customers
                    WHERE Id = 4
                    """;
            },
            """
            Value
            5
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id == 4)).Select(customer2 => new TdsProjection() {Value = (customer2.Id + 1)})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ArithmeticSubtractionOperator_ReturnsComputedColumn()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id - 1 AS Value
                    FROM customers
                    WHERE Id = 4
                    """;
            },
            """
            Value
            3
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id == 4)).Select(customer2 => new TdsProjection() {Value = (customer2.Id - 1)})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ArithmeticSubtractionWithIntCastOperator_ReturnsComputedColumn()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id - CAST(1 AS int) AS Value
                    FROM customers
                    WHERE Id = 4
                    """;
            },
            """
            Value
            3
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id == 4)).Select(customer2 => new TdsProjection() {Value = (customer2.Id - Convert(ConvertToTypeCore(Convert(1, Object), System.Int32), Int32))})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ArithmeticMultiplicationOperator_ReturnsComputedColumn()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id * 2 AS Value
                    FROM customers
                    WHERE Id = 4
                    """;
            },
            """
            Value
            8
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id == 4)).Select(customer2 => new TdsProjection() {Value = (customer2.Id * 2)})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ArithmeticDivisionOperator_ReturnsComputedColumn()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id / 2 AS Value
                    FROM customers
                    WHERE Id = 4
                    """;
            },
            """
            Value
            2
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id == 4)).Select(customer2 => new TdsProjection() {Value = (customer2.Id / 2)})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ArithmeticModuloOperator_ReturnsComputedColumn()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id % 3 AS Value
                    FROM customers
                    WHERE Id = 4
                    """;
            },
            """
            Value
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id == 4)).Select(customer2 => new TdsProjection() {Value = (customer2.Id % 3)})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_SelectStar_ReturnsAllColumns()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT *
                    FROM customers
                    """;
            },
            """
            Id Name
            1 Alice
            2 Bob
            4 David
            """,
            expectedMaterializedQueries: "Customer[]");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Where_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE Id > 1
                    """;
            },
            """
            Id
            2
            4
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id > 1)).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereEqualsOperator_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE Id = 2
                    """;
            },
            """
            Id
            2
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id == 2)).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereNotEqualsOperator_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE Id <> 2
                    """;
            },
            """
            Id
            1
            4
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id != 2)).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereGreaterThanOperator_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE Id > 2
                    """;
            },
            """
            Id
            4
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id > 2)).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereGreaterThanOrEqualOperator_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE Id >= 2
                    """;
            },
            """
            Id
            2
            4
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id >= 2)).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereLessThanOperator_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE Id < 2
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id < 2)).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereLessThanOrEqualOperator_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE Id <= 2
                    """;
            },
            """
            Id
            1
            2
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id <= 2)).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereArithmeticExpression_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE Id + Id = 4
                    """;
            },
            """
            Id
            2
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((customer.Id + customer.Id) == 4)).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereScalarFunctionExpression_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE LEN(Name) = 3
                    """;
            },
            """
            Id
            2
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (IIF((customer.Name == null), null, Convert(LengthCore(customer.Name), Nullable`1)) == 3)).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereAnd_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE Id > 1 AND Id < 4
                    """;
            },
            """
            Id
            2
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((customer.Id > 1) AndAlso (customer.Id < 4))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereOr_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE Id = 1 OR Id = 4
                    """;
            },
            """
            Id
            1
            4
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((customer.Id == 1) OrElse (customer.Id == 4))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereIsNull_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM nullable_customers
                    WHERE Name IS NULL
                    """;
            },
            """
            Id
            3
            """,
            expectedMaterializedQueries: "NullableCustomer[].Where(nullableCustomer => (nullableCustomer.Name == null)).Select(nullableCustomer2 => new TdsProjection() {Id = nullableCustomer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereIsNotNull_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM nullable_customers
                    WHERE Name IS NOT NULL
                    """;
            },
            """
            Id
            1
            2
            """,
            expectedMaterializedQueries: "NullableCustomer[].Where(nullableCustomer => Not((nullableCustomer.Name == null))).Select(nullableCustomer2 => new TdsProjection() {Id = nullableCustomer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereNotEquals_ExcludesNullRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM nullable_customers
                    WHERE Name <> 'Alice'
                    """;
            },
            """
            Id
            2
            """,
            expectedMaterializedQueries: "NullableCustomer[].Where(nullableCustomer => ((nullableCustomer.Name != null) AndAlso (nullableCustomer.Name != \"Alice\"))).Select(nullableCustomer2 => new TdsProjection() {Id = nullableCustomer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereNotComparison_ExcludesNullRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM nullable_customers
                    WHERE NOT (Name = 'Alice')
                    """;
            },
            """
            Id
            2
            """,
            expectedMaterializedQueries: "NullableCustomer[].Where(nullableCustomer => ((nullableCustomer.Name != null) AndAlso (nullableCustomer.Name != \"Alice\"))).Select(nullableCustomer2 => new TdsProjection() {Id = nullableCustomer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereNotAnd_AppliesDeMorgan()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        // UNKNOWN AND FALSE is FALSE in SQL, so NOT (...) is TRUE for the NULL row.
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM nullable_customers
                    WHERE NOT (Name = 'Alice' AND Id = 1)
                    """;
            },
            """
            Id
            2
            3
            """,
            expectedMaterializedQueries: "NullableCustomer[].Where(nullableCustomer => (((nullableCustomer.Name != null) AndAlso (nullableCustomer.Name != \"Alice\")) OrElse (nullableCustomer.Id != 1))).Select(nullableCustomer2 => new TdsProjection() {Id = nullableCustomer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereNotIsNull_ReturnsNonNullRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM nullable_customers
                    WHERE NOT (Name IS NULL)
                    """;
            },
            """
            Id
            1
            2
            """,
            expectedMaterializedQueries: "NullableCustomer[].Where(nullableCustomer => Not((nullableCustomer.Name == null))).Select(nullableCustomer2 => new TdsProjection() {Id = nullableCustomer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereEqualsNullLiteral_ReturnsNoRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM nullable_customers
                    WHERE Name = NULL
                    """;
            },
            """
            Id
            """,
            expectedMaterializedQueries: "NullableCustomer[].Where(nullableCustomer => False).Select(nullableCustomer2 => new TdsProjection() {Id = nullableCustomer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereNotEqualsNullLiteral_ReturnsNoRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM nullable_customers
                    WHERE Name <> NULL
                    """;
            },
            """
            Id
            """,
            expectedMaterializedQueries: "NullableCustomer[].Where(nullableCustomer => False).Select(nullableCustomer2 => new TdsProjection() {Id = nullableCustomer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereEqualsNullParameter_ReturnsNoRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM nullable_customers
                    WHERE Name = @name
                    """;
                _ = command.Parameters.Add(new SqlParameter("@name", SqlDbType.NVarChar, 50) { Value = DBNull.Value });
            },
            """
            Id
            """,
            expectedMaterializedQueries: "NullableCustomer[].Where(nullableCustomer => False).Select(nullableCustomer2 => new TdsProjection() {Id = nullableCustomer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereNotInWithoutNull_ExcludesNullRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM nullable_customers
                    WHERE Name NOT IN ('Alice')
                    """;
            },
            """
            Id
            2
            """,
            expectedMaterializedQueries: "NullableCustomer[].Where(nullableCustomer => ((nullableCustomer.Name != null) AndAlso Not(new [] {\"Alice\"}.Contains(nullableCustomer.Name)))).Select(nullableCustomer2 => new TdsProjection() {Id = nullableCustomer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereInCollectionContainingNull_ReturnsMatchingRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM nullable_customers
                    WHERE Name IN ('Alice', NULL)
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "NullableCustomer[].Where(nullableCustomer => ((nullableCustomer.Name != null) AndAlso new [] {\"Alice\", null}.Contains(nullableCustomer.Name))).Select(nullableCustomer2 => new TdsProjection() {Id = nullableCustomer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereNotInCollectionContainingNull_ReturnsNoRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        // NOT IN over a list containing NULL is UNKNOWN for every row, so nothing qualifies.
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM nullable_customers
                    WHERE Name NOT IN ('Alice', NULL)
                    """;
            },
            """
            Id
            """,
            expectedMaterializedQueries: "NullableCustomer[].Where(nullableCustomer => {var value; ... }).Select(nullableCustomer2 => new TdsProjection() {Id = nullableCustomer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_HavingNotEquals_ExcludesNullGroups()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Name, COUNT(*) AS Total
                    FROM nullable_customers
                    GROUP BY Name
                    HAVING Name <> 'Alice'
                    """;
            },
            """
            Name Total
            Bob 1
            """,
            expectedMaterializedQueries: "NullableCustomer[].GroupBy(nullableCustomer => nullableCustomer.Name).Where(group => ((group.Key != null) AndAlso (group.Key != \"Alice\"))).Select(group2 => new TdsProjection() {Name = group2.Key, Total = group2.Count()})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereInCollection_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE Id IN (1, 4)
                    """;
            },
            """
            Id
            1
            4
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => new [] {1, 4}.Contains(customer.Id)).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereInSubquery_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE Id IN (SELECT Id
                    FROM orders)
                    """;
            },
            """
            Id
            1
            2
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => Order[].Select(order => order.Id).Contains(customer.Id)).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereNotInSubquery_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE Id NOT IN (SELECT Id
                    FROM orders)
                    """;
            },
            """
            Id
            4
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => Not(Order[].Select(order => order.Id).Contains(customer.Id))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereExistsSubquery_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE EXISTS (SELECT 1
                    FROM orders
                    WHERE Id = 1)
                    ORDER BY Id
                    """;
            },
            """
            Id
            1
            2
            4
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => Order[].Where(order => (order.Id == 1)).Any()).OrderBy(customer2 => customer2.Id).Select(customer3 => new TdsProjection() {Id = customer3.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereNotExistsSubquery_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE NOT EXISTS (SELECT 1
                    FROM orders
                    WHERE Id = 999)
                    ORDER BY Id
                    """;
            },
            """
            Id
            1
            2
            4
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => Not(Order[].Where(order => (order.Id == 999)).Any())).OrderBy(customer2 => customer2.Id).Select(customer3 => new TdsProjection() {Id = customer3.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_CorrelatedExistsSubquery_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT c.Id
                    FROM customers c
                    WHERE EXISTS (
                        SELECT 1
                        FROM orders o
                        WHERE o.Id = c.Id)
                    ORDER BY c.Id
                    """;
            },
            """
            Id
            1
            2
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => Order[].Where(order => (order.Id == customer.Id)).Any()).OrderBy(customer2 => customer2.Id).Select(customer3 => new TdsProjection() {Id = customer3.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_CorrelatedInSubquery_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT c.Id
                    FROM customers c
                    WHERE c.Id IN (SELECT o.Id
                    FROM orders o
                    WHERE o.Id = c.Id)
                    ORDER BY c.Id
                    """;
            },
            """
            Id
            1
            2
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => Order[].Where(order => (order.Id == customer.Id)).Select(order2 => order2.Id).Contains(customer.Id)).OrderBy(customer2 => customer2.Id).Select(customer3 => new TdsProjection() {Id = customer3.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Top_ReturnsFirstRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT TOP 2 Id
                    FROM customers
                    ORDER BY Id
                    """;
            },
            """
            Id
            1
            2
            """,
            expectedMaterializedQueries: "Customer[].OrderBy(customer => customer.Id).Select(customer2 => new TdsProjection() {Id = customer2.Id}).Take(2)");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_OffsetFetch_ReturnsPagedRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    ORDER BY Id
                    OFFSET 1 ROWS
                    FETCH NEXT 2 ROWS ONLY
                    """;
            },
            """
            Id
            2
            4
            """,
            expectedMaterializedQueries: "Customer[].OrderBy(customer => customer.Id).Select(customer2 => new TdsProjection() {Id = customer2.Id}).Skip(1).Take(2)");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_OrderBy_ReturnsOrderedRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    ORDER BY Name DESC
                    """;
            },
            """
            Id
            4
            2
            1
            """,
            expectedMaterializedQueries: "Customer[].OrderByDescending(customer => customer.Name).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_InnerJoin_ReturnsProjectedRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText =
                """
                SELECT c1.Id
                FROM customers c1
                INNER JOIN customers c2 ON c1.Id = c2.Id
                """;
            },
            """
            Id
            1
            2
            4
            """,
            expectedMaterializedQueries: "Customer[].Join(Customer[], customer => customer.Id, customer2 => customer2.Id, (customer3, customer4) => new TdsCarrier() {c1 = customer3, c2 = customer4}).Select(carrier => new TdsProjection() {Id = carrier.c1.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_DerivedTableInFrom_ReturnsProjectedRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT d.Id
                    FROM (SELECT Id
                    FROM customers
                    WHERE Id > 1) d
                    ORDER BY d.Id
                    """;
            },
            """
            Id
            2
            4
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id > 1)).Select(customer2 => new TdsProjection() {Id = customer2.Id}).OrderBy(projection => projection.Id).Select(projection2 => new TdsProjection() {Id = projection2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_DerivedTableInJoin_ReturnsProjectedRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT c.Id
                    FROM customers c
                    INNER JOIN (SELECT Id
                    FROM customers
                    WHERE Id > 1) d ON c.Id = d.Id
                    ORDER BY c.Id
                    """;
            },
            """
            Id
            2
            4
            """,
            expectedMaterializedQueries: "Customer[].Join(Customer[].Where(customer => (customer.Id > 1)).Select(customer2 => new TdsProjection() {Id = customer2.Id}), customer3 => customer3.Id, projection => projection.Id, (customer4, projection2) => new TdsCarrier() {c = customer4, d = projection2}).OrderBy(carrier => carrier.c.Id).Select(carrier2 => new TdsProjection() {Id = carrier2.c.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_GroupBy_ReturnsGroupedRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Region
                    FROM orders
                    GROUP BY Region
                    """;
            },
            """
            Region
            North
            South
            """,
            expectedMaterializedQueries: "Order[].GroupBy(order => order.Region).Select(group => new TdsProjection() {Region = group.Key})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_GroupByMultiColumns_ReturnsGroupedRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Region, Amount, COUNT(*) AS Count
                    FROM orders
                    GROUP BY Region, Amount
                    ORDER BY Region, Amount
                    """;
            },
            """
            Region Amount Count
            North 10 1
            North 20 1
            South 5 1
            """,
            expectedMaterializedQueries: "Order[].GroupBy(order => new TdsCarrier() {Region = order.Region, Amount = order.Amount}).Select(group => new TdsProjection() {Region = group.Key.Region, Amount = group.Key.Amount, Count = group.Count()}).OrderBy(projection => projection.Region).ThenBy(projection2 => projection2.Amount)");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_OrderByWithGroupBy_ReturnsOrderedRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Region, COUNT(*) AS Count
                    FROM orders
                    GROUP BY Region
                    ORDER BY Region DESC
                    """;
            },
            """
            Region Count
            South 1
            North 2
            """,
            expectedMaterializedQueries: "Order[].GroupBy(order => order.Region).Select(group => new TdsProjection() {Region = group.Key, Count = group.Count()}).OrderByDescending(projection => projection.Region)");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Having_FiltersGroupedRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Region, COUNT(*) AS Count
                    FROM orders
                    GROUP BY Region
                    HAVING COUNT(*) > 1
                    """;
            },
            """
            Region Count
            North 2
            """,
            expectedMaterializedQueries: "Order[].GroupBy(order => order.Region).Where(group => (group.Count() > 1)).Select(group2 => new TdsProjection() {Region = group2.Key, Count = group2.Count()})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_HavingOr_FiltersGroupedRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Region, COUNT(*) AS Count
                    FROM orders
                    GROUP BY Region
                    HAVING COUNT(*) = 1 OR COUNT(*) = 2
                    ORDER BY Region
                    """;
            },
            """
            Region Count
            North 2
            South 1
            """,
            expectedMaterializedQueries: "Order[].GroupBy(order => order.Region).Where(group => ((group.Count() == 1) OrElse (group.Count() == 2))).Select(group2 => new TdsProjection() {Region = group2.Key, Count = group2.Count()}).OrderBy(projection => projection.Region)");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_HavingEqualsOperator_FiltersGroupedRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Region, COUNT(*) AS Count
                    FROM orders
                    GROUP BY Region
                    HAVING COUNT(*) = 2
                    """;
            },
            """
            Region Count
            North 2
            """,
            expectedMaterializedQueries: "Order[].GroupBy(order => order.Region).Where(group => (group.Count() == 2)).Select(group2 => new TdsProjection() {Region = group2.Key, Count = group2.Count()})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_HavingNotEqualsOperator_FiltersGroupedRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Region, COUNT(*) AS Count
                    FROM orders
                    GROUP BY Region
                    HAVING COUNT(*) <> 2
                    """;
            },
            """
            Region Count
            South 1
            """,
            expectedMaterializedQueries: "Order[].GroupBy(order => order.Region).Where(group => (group.Count() != 2)).Select(group2 => new TdsProjection() {Region = group2.Key, Count = group2.Count()})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_HavingGreaterThanOperator_FiltersGroupedRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Region, COUNT(*) AS Count
                    FROM orders
                    GROUP BY Region
                    HAVING COUNT(*) > 1
                    """;
            },
            """
            Region Count
            North 2
            """,
            expectedMaterializedQueries: "Order[].GroupBy(order => order.Region).Where(group => (group.Count() > 1)).Select(group2 => new TdsProjection() {Region = group2.Key, Count = group2.Count()})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_HavingGreaterThanOrEqualOperator_FiltersGroupedRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Region, COUNT(*) AS Count
                    FROM orders
                    GROUP BY Region
                    HAVING COUNT(*) >= 2
                    """;
            },
            """
            Region Count
            North 2
            """,
            expectedMaterializedQueries: "Order[].GroupBy(order => order.Region).Where(group => (group.Count() >= 2)).Select(group2 => new TdsProjection() {Region = group2.Key, Count = group2.Count()})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_HavingLessThanOperator_FiltersGroupedRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Region, COUNT(*) AS Count
                    FROM orders
                    GROUP BY Region
                    HAVING COUNT(*) < 2
                    """;
            },
            """
            Region Count
            South 1
            """,
            expectedMaterializedQueries: "Order[].GroupBy(order => order.Region).Where(group => (group.Count() < 2)).Select(group2 => new TdsProjection() {Region = group2.Key, Count = group2.Count()})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_HavingLessThanOrEqualOperator_FiltersGroupedRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Region, COUNT(*) AS Count
                    FROM orders
                    GROUP BY Region
                    HAVING COUNT(*) <= 1
                    """;
            },
            """
            Region Count
            South 1
            """,
            expectedMaterializedQueries: "Order[].GroupBy(order => order.Region).Where(group => (group.Count() <= 1)).Select(group2 => new TdsProjection() {Region = group2.Key, Count = group2.Count()})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Sum_ReturnsGroupedRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Region, SUM(Amount) AS TotalAmount
                    FROM orders
                    GROUP BY Region
                    """;
            },
            """
            Region TotalAmount
            North 30
            South 5
            """,
            expectedMaterializedQueries: "Order[].GroupBy(order => order.Region).Select(group => new TdsProjection() {Region = group.Key, TotalAmount = group.Sum(order2 => order2.Amount)})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Min_ReturnsGroupedRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Region, MIN(Amount) AS MinAmount
                    FROM orders
                    GROUP BY Region
                    """;
            },
            """
            Region MinAmount
            North 10
            South 5
            """,
            expectedMaterializedQueries: "Order[].GroupBy(order => order.Region).Select(group => new TdsProjection() {Region = group.Key, MinAmount = group.Min(order2 => order2.Amount)})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Max_ReturnsGroupedRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Region, MAX(Amount) AS MaxAmount
                    FROM orders
                    GROUP BY Region
                    """;
            },
            """
            Region MaxAmount
            North 20
            South 5
            """,
            expectedMaterializedQueries: "Order[].GroupBy(order => order.Region).Select(group => new TdsProjection() {Region = group.Key, MaxAmount = group.Max(order2 => order2.Amount)})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Avg_ReturnsGroupedRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Region, AVG(Amount) AS AvgAmount
                    FROM orders
                    GROUP BY Region
                    """;
            },
            """
            Region AvgAmount
            North 15
            South 5
            """,
            expectedMaterializedQueries: "Order[].GroupBy(order => order.Region).Select(group => new TdsProjection() {Region = group.Key, AvgAmount = group.Average(order2 => order2.Amount)})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_LTrimFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE LTRIM('  Alice') = 'Alice' AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((TrimSpacesCore(\"  Alice\", True, False) == \"Alice\") AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_RTrimFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE RTRIM('Alice  ') = 'Alice' AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((TrimSpacesCore(\"Alice  \", False, True) == \"Alice\") AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_TrimFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE TRIM('  Alice  ') = 'Alice' AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((TrimSpacesCore(\"  Alice  \", True, True) == \"Alice\") AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_LeftFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE LEFT(Name, 2) = 'Al' AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((LeftCore(customer.Name, 2) == \"Al\") AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_RightFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE RIGHT(Name, 2) = 'ce' AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((RightCore(customer.Name, 2) == \"ce\") AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_SubstringFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE SUBSTRING(Name, 2, 3) = 'lic' AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((SubstringCore(customer.Name, 2, 3) == \"lic\") AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ReplaceFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE REPLACE(Name, 'li', 'xx') = 'Axxce' AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((IIF((customer.Name == null), null, customer.Name.Replace(\"li\", \"xx\")) == \"Axxce\") AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_CaseAndLengthFunctions_ReturnNullForNullColumn()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id, UPPER(Name) AS UpperName, LOWER(Name) AS LowerName, LEN(Name) AS NameLength
                    FROM nullable_customers
                    """;
            },
            """
            Id UpperName LowerName NameLength
            1 ALICE alice 5
            2 BOB bob 3
            3 NULL NULL NULL
            """,
            expectedMaterializedQueries: "NullableCustomer[].Select(nullableCustomer => new TdsProjection() {Id = nullableCustomer.Id, UpperName = IIF((nullableCustomer.Name == null), null, nullableCustomer.Name.ToUpperInvariant()), LowerName = IIF((nullableCustomer.Name == null), null, nullableCustomer.Name.ToLowerInvariant()), NameLength = IIF((nullableCustomer.Name == null), null, Convert(LengthCore(nullableCustomer.Name), Nullable`1))})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_TrimFunctions_ReturnNullForNullColumn()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id, LTRIM(Name) AS TrimmedStart, RTRIM(Name) AS TrimmedEnd, TRIM(Name) AS Trimmed
                    FROM nullable_customers
                    """;
            },
            """
            Id TrimmedStart TrimmedEnd Trimmed
            1 Alice Alice Alice
            2 Bob Bob Bob
            3 NULL NULL NULL
            """,
            expectedMaterializedQueries: "NullableCustomer[].Select(nullableCustomer => new TdsProjection() {Id = nullableCustomer.Id, TrimmedStart = IIF((nullableCustomer.Name == null), null, TrimSpacesCore(nullableCustomer.Name, True, False)), TrimmedEnd = IIF((nullableCustomer.Name == null), null, TrimSpacesCore(nullableCustomer.Name, False, True)), Trimmed = IIF((nullableCustomer.Name == null), null, TrimSpacesCore(nullableCustomer.Name, True, True))})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_SubstringFunctions_ReturnNullForNullColumn()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id, LEFT(Name, 2) AS LeftName, RIGHT(Name, 2) AS RightName, REPLACE(Name, 'li', 'xx') AS ReplacedName
                    FROM nullable_customers
                    """;
            },
            """
            Id LeftName RightName ReplacedName
            1 Al ce Axxce
            2 Bo ob Bob
            3 NULL NULL NULL
            """,
            expectedMaterializedQueries: "NullableCustomer[].Select(nullableCustomer => new TdsProjection() {Id = nullableCustomer.Id, LeftName = LeftCore(nullableCustomer.Name, 2), RightName = RightCore(nullableCustomer.Name, 2), ReplacedName = IIF((nullableCustomer.Name == null), null, nullableCustomer.Name.Replace(\"li\", \"xx\"))})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_WhereStringFunctionOnNullColumn_ExcludesNullRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM nullable_customers
                    WHERE UPPER(Name) = 'BOB' OR LEN(Name) = 5
                    """;
            },
            """
            Id
            1
            2
            """,
            expectedMaterializedQueries: "NullableCustomer[].Where(nullableCustomer => ((IIF((nullableCustomer.Name == null), null, nullableCustomer.Name.ToUpperInvariant()) == \"BOB\") OrElse (IIF((nullableCustomer.Name == null), null, Convert(LengthCore(nullableCustomer.Name), Nullable`1)) == 5))).Select(nullableCustomer2 => new TdsProjection() {Id = nullableCustomer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_StringFunctionOnNullableNonStringColumn_ReturnsNull()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id, LEN(Score) AS ScoreLength
                    FROM nullable_customers
                    """;
            },
            """
            Id ScoreLength
            1 3
            2 1
            3 NULL
            """,
            expectedMaterializedQueries: "NullableCustomer[].Select(nullableCustomer => {var value; ... })");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_TranslateFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE TRANSLATE(Name, 'Aie', 'a13') = 'al1c3' AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((TranslateCore(customer.Name, \"Aie\", \"a13\") == \"al1c3\") AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_StuffFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE STUFF(Name, 2, 2, 'XX') = 'AXXce' AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((StuffCore(customer.Name, 2, 2, \"XX\") == \"AXXce\") AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_StringEscapeFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE STRING_ESCAPE('a"b', 'json') = 'a\u0022b' AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((StringEscapeCore(\"a\"b\", \"json\") == \"a\\u0022b\") AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_FormatFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE FORMAT(Id, 'D4') = '0001' AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((FormatCore(Convert(customer.Id, Object), \"D4\") == \"0001\") AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Theory]
    [InlineData("D99", 99)]
    [InlineData("D100", null)]
    [InlineData("D815191102", null)]
    [InlineData("D5\0", 5)]
    [InlineData("D100\0", null)]
    [InlineData("D100\0 ignored", null)]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task SqlClient_QueryEngine_FormatFunction_PrecisionAbove99_ReturnsNull(string format, int? expectedLength)
    {
        var expectedValue = expectedLength is null ? "NULL" : new string('0', expectedLength.Value - 1) + "1";
        await ExecuteQuery(
            CreateQueryEngineOptions(),
            command => command.CommandText = $"SELECT FORMAT(Id, '{format}') AS Value FROM customers WHERE Id = 1",
            "Value\n" + expectedValue,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_FormatFunction_DateFormatDigitsAreLiteralText()
    {
        await ExecuteQuery(
            CreateQueryEngineOptions(),
            command => command.CommandText = "SELECT FORMAT(CAST('2024-01-01' AS datetime), 'M100') AS Value FROM customers WHERE Id = 1",
            """
            Value
            1100
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_IsNullFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM nullable_customers
                    WHERE ISNULL(Name, 'fallback') = 'fallback'
                    """;
            },
            """
            Id
            3
            """,
            expectedMaterializedQueries: "NullableCustomer[].Where(nullableCustomer => ((nullableCustomer.Name ?? \"fallback\") == \"fallback\")).Select(nullableCustomer2 => new TdsProjection() {Id = nullableCustomer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_CoalesceFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM nullable_customers
                    WHERE COALESCE(Name, 'fallback') = 'fallback'
                    """;
            },
            """
            Id
            3
            """,
            expectedMaterializedQueries: "NullableCustomer[].Where(nullableCustomer => ((nullableCustomer.Name ?? \"fallback\") == \"fallback\")).Select(nullableCustomer2 => new TdsProjection() {Id = nullableCustomer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_CoalesceFunction_WithThreeArguments_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM nullable_customers
                    WHERE COALESCE(Name, 'fallback', 'other') = 'fallback'
                    """;
            },
            """
            Id
            3
            """,
            expectedMaterializedQueries: "NullableCustomer[].Where(nullableCustomer => (((nullableCustomer.Name ?? \"fallback\") ?? \"other\") == \"fallback\")).Select(nullableCustomer2 => new TdsProjection() {Id = nullableCustomer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_NullIfFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE NULLIF(Name, 'Alice') IS NULL AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((IIF((customer.Name == \"Alice\"), null, customer.Name) == null) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_IifFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE IIF(Id > 1, 'Y', 'N') = 'Y' AND Id = 2
                    """;
            },
            """
            Id
            2
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((IIF((customer.Id > 1), \"Y\", \"N\") == \"Y\") AndAlso (customer.Id == 2))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    // The engine reads the arguments of COALESCE, NULLIF and IIF from their SQL text. It used to read it back from
    // SqlCodeObject.Xml, whose XmlWriter rejects the characters XML does not allow and rewrites "--" in the text.
    // SqlClient re-encodes the command text, so the query delegate is called directly to keep the unpaired surrogates.
    [Fact]
    public async Task QueryEngine_NullScalarFunctions_KeepStringLiteralsXmlCannotRepresent()
    {
        var handler = TdsQueryEngine.CreateQueryHandler(CreateQueryEngineOptions());
        foreach (var literal in (string[])["fall\0\0\0O", "Ali\uDCE2ce", "\uD800", "a--b"])
        {
            Assert.Equal([3], await ExecuteIdQueryAsync(handler, $"SELECT Id FROM nullable_customers WHERE COALESCE(Name, '{literal}') = '{literal}'"));
            Assert.Equal([1], await ExecuteIdQueryAsync(handler, $"SELECT Id FROM nullable_customers WHERE NULLIF('{literal}', '{literal}') IS NULL AND Id = 1"));
            Assert.Equal([2], await ExecuteIdQueryAsync(handler, $"SELECT Id FROM nullable_customers WHERE IIF(Id = 2, '{literal}', 'other') = '{literal}'"));
        }

        static async Task<int[]> ExecuteIdQueryAsync(TdsQueryDelegate handler, string commandText)
        {
            var result = await handler(
                new TdsQueryContext
                {
                    RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, 1433),
                    RequestType = TdsQueryRequestType.SqlBatch,
                    CommandText = commandText,
                    HasCompleteParameters = true,
                },
                CancellationToken.None);

            Assert.Null(result.Error?.Message);
            var resultSet = Assert.Single(result.ResultSets);
            return [.. resultSet.Rows.Select(row => Assert.IsType<int>(row[0]))];
        }
    }

    [Fact]
    public async Task SqlClient_QueryEngine_IifFunction_WithAnExistsCondition_ReturnsProjectedRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT c.Id, IIF(EXISTS(SELECT 1 FROM orders o WHERE o.Id = c.Id), 1, 0) AS HasOrder
                    FROM customers c
                    ORDER BY c.Id
                    """;
            },
            """
            Id HasOrder
            1 1
            2 1
            4 0
            """,
            expectedMaterializedQueries: "Customer[].OrderBy(customer => customer.Id).Select(customer2 => new TdsProjection() {Id = customer2.Id, HasOrder = IIF(Order[].Where(order => (order.Id == customer2.Id)).Any(), 1, 0)})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_IifFunction_WithAnInSubqueryCondition_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE IIF(Id IN (SELECT Id FROM orders), 'Y', 'N') = 'Y'
                    ORDER BY Id
                    """;
            },
            """
            Id
            1
            2
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (IIF(Order[].Select(order => order.Id).Contains(customer.Id), \"Y\", \"N\") == \"Y\")).OrderBy(customer2 => customer2.Id).Select(customer3 => new TdsProjection() {Id = customer3.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_IifFunction_WithASubqueryOnACommonTableExpression_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    WITH large_orders AS (SELECT Id FROM orders WHERE Amount > 5)
                    SELECT Id
                    FROM customers
                    WHERE IIF(Id IN (SELECT Id FROM large_orders), 'Y', 'N') = 'Y'
                    ORDER BY Id
                    """;
            },
            """
            Id
            1
            2
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (IIF(Order[].Where(order => (order.Amount > 5)).Select(order2 => new TdsProjection() {Id = order2.Id}).Select(projection => projection.Id).Contains(customer.Id), \"Y\", \"N\") == \"Y\")).OrderBy(customer2 => customer2.Id).Select(customer3 => new TdsProjection() {Id = customer3.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_IifFunction_WithASubqueryUsingASqlParameter_ReturnsProjectedRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT c.Id, IIF(EXISTS(SELECT 1 FROM orders o WHERE o.Id = @id), 1, 0) AS HasOrder
                    FROM customers c
                    ORDER BY c.Id
                    """;
                _ = command.Parameters.Add(new SqlParameter("@id", SqlDbType.Int) { Value = 3 });
            },
            """
            Id HasOrder
            1 1
            2 1
            4 1
            """,
            expectedMaterializedQueries: "Customer[].OrderBy(customer => customer.Id).Select(customer2 => new TdsProjection() {Id = customer2.Id, HasOrder = IIF(Order[].Where(order => (order.Id == 3)).Any(), 1, 0)})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ChooseFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE CHOOSE(2, 'A', 'B', 'C') = 'B' AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((IIF((2 == 1), \"A\", IIF((2 == 2), \"B\", IIF((2 == 3), \"C\", null))) == \"B\") AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_CastFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE CAST(Id AS bigint) = 1 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((Convert(ConvertToTypeCore(Convert(customer.Id, Object), System.Int64), Int64) == 1) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ConvertFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE CONVERT(varchar(10), Id, 2) = '1' AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((Convert(ConvertToTypeCore(Convert(customer.Id, Object), System.String(10)), String) == \"1\") AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_TryCastFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE TRY_CAST('1' AS int) = 1 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((Convert(TryConvertToTypeCore(Convert(\"1\", Object), System.Int32), Nullable`1) == 1) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_TryConvertFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE TRY_CONVERT(int, '1', 0) = 1 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((Convert(TryConvertToTypeCore(Convert(\"1\", Object), System.Int32), Nullable`1) == 1) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ParseFunction_ReturnsServerError()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        var exception = await Assert.ThrowsAsync<SqlException>(() => ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE PARSE('1' AS int) = 1 AND Id = 1
                    """;
            },
            expected: string.Empty,
            expectedMaterializedQueries: string.Empty));

        Assert.Equal(50004, exception.Number);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_TryParseFunction_ReturnsServerError()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        var exception = await Assert.ThrowsAsync<SqlException>(() => ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE TRY_PARSE('1' AS int) = 1 AND Id = 1
                    """;
            },
            expected: string.Empty,
            expectedMaterializedQueries: string.Empty));

        Assert.Equal(50004, exception.Number);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_GetDateFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE GETDATE() > CAST('1970-01-01' AS datetime) AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((DateTime.UtcNow > Convert(ConvertToTypeCore(Convert(\"1970-01-01\", Object), System.DateTime), DateTime)) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_SysDateTimeFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE SYSDATETIME() > CAST('1970-01-01' AS datetime) AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((DateTime.UtcNow > Convert(ConvertToTypeCore(Convert(\"1970-01-01\", Object), System.DateTime), DateTime)) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_DateAddFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE DATEADD(day, 1, CAST('2024-01-01' AS datetime)) > CAST('2024-01-01' AS datetime) AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((DateAddCore(\"day\", 1, Convert(ConvertToTypeCore(Convert(\"2024-01-01\", Object), System.DateTime), DateTime)) > Convert(ConvertToTypeCore(Convert(\"2024-01-01\", Object), System.DateTime), DateTime)) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_DateDiffFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE DATEDIFF(day, CAST('2024-01-01' AS datetime), CAST('2024-01-03' AS datetime)) = 2 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((DateDiffCore(\"day\", Convert(ConvertToTypeCore(Convert(\"2024-01-01\", Object), System.DateTime), DateTime), Convert(ConvertToTypeCore(Convert(\"2024-01-03\", Object), System.DateTime), DateTime)) == 2) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Theory]
    [InlineData("SELECT DATEDIFF(day, CAST('2024-01-01' AS datetime), TRY_CAST('x' AS datetime)) AS Value FROM customers WHERE Id = 1", "Value\nNULL")]
    [InlineData("SELECT Id FROM customers WHERE DATEDIFF(day, TRY_CAST('x' AS datetime), CAST('2024-01-03' AS datetime)) = 2", "Id")]
    [InlineData("SELECT DATEADD(day, 1, TRY_CAST('x' AS datetime)) AS Value FROM customers WHERE Id = 1", "Value\nNULL")]
    [InlineData("SELECT DATEADD(day, TRY_CAST('x' AS int), CAST('2024-01-01' AS datetime)) AS Value FROM customers WHERE Id = 1", "Value\nNULL")]
    [InlineData("SELECT DATEADD(day, NULL, CAST('2024-01-01' AS datetime)) AS Value FROM customers WHERE Id = 1", "Value\nNULL")]
    [InlineData("SELECT DATEADD(day, 1, NULL) AS Value FROM customers WHERE Id = 1", "Value\nNULL")]
    [InlineData("SELECT DATEDIFF(day, NULL, CAST('2024-01-01' AS datetime)) AS Value FROM customers WHERE Id = 1", "Value\nNULL")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task SqlClient_QueryEngine_DateFunctions_NullArgument_ReturnsNull(string commandText, string expected)
    {
        await ExecuteQuery(
            CreateQueryEngineOptions(),
            command => command.CommandText = commandText,
            expected,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_DateFunctions_NullParameter_ReturnsNull()
    {
        await ExecuteQuery(
            CreateQueryEngineOptions(),
            command =>
            {
                command.CommandText = "SELECT DATEADD(day, @days, @date) AS AddDays, DATEADD(day, 1, @date) AS AddOne, DATEDIFF(day, @date, CAST('2024-01-01' AS datetime)) AS Diff FROM customers WHERE Id = 1";
                _ = command.Parameters.Add(new SqlParameter("@days", SqlDbType.Int) { Value = DBNull.Value });
                _ = command.Parameters.Add(new SqlParameter("@date", SqlDbType.DateTime) { Value = DBNull.Value });
            },
            """
            AddDays AddOne Diff
            NULL NULL NULL
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_EoMonthFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE DAY(EOMONTH(CAST('2024-02-10' AS datetime))) = 29 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((EoMonthCore(Convert(ConvertToTypeCore(Convert(\"2024-02-10\", Object), System.DateTime), DateTime), 0).Day == 29) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_YearFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE YEAR(CAST('2024-02-10' AS datetime)) = 2024 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((Convert(ConvertToTypeCore(Convert(\"2024-02-10\", Object), System.DateTime), DateTime).Year == 2024) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_MonthFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE MONTH(CAST('2024-02-10' AS datetime)) = 2 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((Convert(ConvertToTypeCore(Convert(\"2024-02-10\", Object), System.DateTime), DateTime).Month == 2) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_DayFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE DAY(CAST('2024-02-10' AS datetime)) = 10 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((Convert(ConvertToTypeCore(Convert(\"2024-02-10\", Object), System.DateTime), DateTime).Day == 10) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_AbsFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE ABS(-3) = 3 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((Abs(-3) == 3) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_RoundFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE ROUND(1.26, 1) = 1.3 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((Round(Convert(ConvertToTypeCore(Convert(1.26, Object), System.Double), Double), 1, AwayFromZero) == 1.3) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_RoundFunction_RoundsMidpointAwayFromZero()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT ROUND(2.5, 0) AS PositiveMidpoint, ROUND(-2.5, 0) AS NegativeMidpoint, ROUND(0.25, 1) AS PositiveScaledMidpoint, ROUND(-0.25, 1) AS NegativeScaledMidpoint
                    FROM customers
                    WHERE Id = 1
                    """;
            },
            """
            PositiveMidpoint NegativeMidpoint PositiveScaledMidpoint NegativeScaledMidpoint
            3 -3 0.3 -0.3
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id == 1)).Select(customer2 => new TdsProjection() {PositiveMidpoint = Round(Convert(ConvertToTypeCore(Convert(2.5, Object), System.Double), Double), 0, AwayFromZero), NegativeMidpoint = Round(Convert(ConvertToTypeCore(Convert(-2.5, Object), System.Double), Double), 0, AwayFromZero), PositiveScaledMidpoint = Round(Convert(ConvertToTypeCore(Convert(0.25, Object), System.Double), Double), 1, AwayFromZero), NegativeScaledMidpoint = Round(Convert(ConvertToTypeCore(Convert(-0.25, Object), System.Double), Double), 1, AwayFromZero)})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_CeilingFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE CEILING(1.2) = 2 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((Ceiling(Convert(ConvertToTypeCore(Convert(1.2, Object), System.Double), Double)) == 2) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_FloorFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE FLOOR(1.8) = 1 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((Floor(Convert(ConvertToTypeCore(Convert(1.8, Object), System.Double), Double)) == 1) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_PowerFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE POWER(2, 3) = 8 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((CheckFloatCore(Pow(Convert(ConvertToTypeCore(Convert(2, Object), System.Double), Double), Convert(ConvertToTypeCore(Convert(3, Object), System.Double), Double)), False) == 8) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_SqrtFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE SQRT(9) = 3 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((CheckFloatCore(Sqrt(Convert(ConvertToTypeCore(Convert(9, Object), System.Double), Double)), False) == 3) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ExpFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE EXP(1) > 2 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((CheckFloatCore(Exp(Convert(ConvertToTypeCore(Convert(1, Object), System.Double), Double)), False) > 2) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_LogFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE LOG(8) > 2 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((CheckFloatCore(Log(Convert(ConvertToTypeCore(Convert(8, Object), System.Double), Double)), True) > 2) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_SinFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE SIN(0) = 0 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((CheckFloatCore(Sin(Convert(ConvertToTypeCore(Convert(0, Object), System.Double), Double)), False) == 0) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_CosFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE COS(0) = 1 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((CheckFloatCore(Cos(Convert(ConvertToTypeCore(Convert(0, Object), System.Double), Double)), False) == 1) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_TanFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE TAN(0) = 0 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((CheckFloatCore(Tan(Convert(ConvertToTypeCore(Convert(0, Object), System.Double), Double)), False) == 0) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_AsinFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE ASIN(0) = 0 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((CheckFloatCore(Asin(Convert(ConvertToTypeCore(Convert(0, Object), System.Double), Double)), False) == 0) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_AcosFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE ACOS(1) = 0 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((CheckFloatCore(Acos(Convert(ConvertToTypeCore(Convert(1, Object), System.Double), Double)), False) == 0) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_AtanFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE ATAN(1) > 0 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((CheckFloatCore(Atan(Convert(ConvertToTypeCore(Convert(1, Object), System.Double), Double)), False) > 0) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Atn2Function_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE ATN2(1, 1) > 0 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((CheckFloatCore(Atan2(Convert(ConvertToTypeCore(Convert(1, Object), System.Double), Double), Convert(ConvertToTypeCore(Convert(1, Object), System.Double), Double)), False) > 0) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_CotFunction_ReturnsFilteredRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE COT(1) > 0 AND Id = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((CheckFloatCore(CotCore(Convert(ConvertToTypeCore(Convert(1, Object), System.Double), Double)), False) > 0) AndAlso (customer.Id == 1))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_IsJsonFunction_ReturnsExpectedValues()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT ISJSON(Payload) AS IsJson
                    FROM json_docs
                    WHERE Id = 1
                    """;
            },
            """
            IsJson
            1
            """,
            expectedMaterializedQueries: "JsonDocumentRow[].Where(jsonDocumentRow => (jsonDocumentRow.Id == 1)).Select(jsonDocumentRow2 => new TdsProjection() {IsJson = IsJsonCore(jsonDocumentRow2.Payload, null)})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_JsonValueFunction_LaxMode_ReturnsNullForMissingPath()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT JSON_VALUE(Payload, 'lax $.address.country') AS Country
                    FROM json_docs
                    WHERE Id = 1
                    """;
            },
            """
            Country
            NULL
            """,
            expectedMaterializedQueries: "JsonDocumentRow[].Where(jsonDocumentRow => (jsonDocumentRow.Id == 1)).Select(jsonDocumentRow2 => new TdsProjection() {Country = JsonValueCore(jsonDocumentRow2.Payload, \"lax $.address.country\", value(Meziantou.Framework.Tds.QueryEngine.SqlFunctions+CapturedCancellationToken).Token)})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_JsonValueFunction_StrictMode_ThrowsForMissingPath()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQueryExpectingServerError(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT JSON_VALUE(Payload, 'strict $.address.country') AS Country
                    FROM json_docs
                    WHERE Id = 1
                    """;
            });
    }

    [Fact]
    public async Task SqlClient_QueryEngine_JsonPathExistsFunction_SupportsLaxAndStrictModes()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT JSON_PATH_EXISTS(Payload, 'lax $.address.country') AS LaxExists, JSON_PATH_EXISTS(Payload, 'strict $.address.city') AS StrictExists
                    FROM json_docs
                    WHERE Id = 1
                    """;
            },
            """
            LaxExists StrictExists
            0 1
            """,
            expectedMaterializedQueries: "JsonDocumentRow[].Where(jsonDocumentRow => (jsonDocumentRow.Id == 1)).Select(jsonDocumentRow2 => new TdsProjection() {LaxExists = JsonPathExistsCore(jsonDocumentRow2.Payload, \"lax $.address.country\", value(Meziantou.Framework.Tds.QueryEngine.SqlFunctions+CapturedCancellationToken).Token), StrictExists = JsonPathExistsCore(jsonDocumentRow2.Payload, \"strict $.address.city\", value(Meziantou.Framework.Tds.QueryEngine.SqlFunctions+CapturedCancellationToken).Token)})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_JsonQueryFunction_LaxMode_ReturnsNullForScalar()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT JSON_QUERY(Payload, 'lax $.name') AS NameFragment
                    FROM json_docs
                    WHERE Id = 1
                    """;
            },
            """
            NameFragment
            NULL
            """,
            expectedMaterializedQueries: "JsonDocumentRow[].Where(jsonDocumentRow => (jsonDocumentRow.Id == 1)).Select(jsonDocumentRow2 => new TdsProjection() {NameFragment = JsonQueryCore(jsonDocumentRow2.Payload, \"lax $.name\", value(Meziantou.Framework.Tds.QueryEngine.SqlFunctions+CapturedCancellationToken).Token)})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_JsonQueryFunction_StrictMode_ThrowsForScalar()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQueryExpectingServerError(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT JSON_QUERY(Payload, 'strict $.name') AS NameFragment
                    FROM json_docs
                    WHERE Id = 1
                    """;
            });
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ArithmeticOnNullValue_ReturnsNull()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id, JSON_PATH_EXISTS(Payload, '$.name') - 2147 AS X
                    FROM json_docs
                    WHERE Id IN (1, 4)
                    """;
            },
            """
            Id X
            1 -2146
            4 NULL
            """,
            expectedMaterializedQueries: "JsonDocumentRow[].Where(jsonDocumentRow => new [] {1, 4}.Contains(jsonDocumentRow.Id)).Select(jsonDocumentRow2 => new TdsProjection() {Id = jsonDocumentRow2.Id, X = (JsonPathExistsCore(jsonDocumentRow2.Payload, \"$.name\", value(Meziantou.Framework.Tds.QueryEngine.SqlFunctions+CapturedCancellationToken).Token) - Convert(2147, Nullable`1))})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ArithmeticOnNullableColumn_ReturnsNullForNullRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id, Score + 1.5 AS X, -Score * 2 AS Y
                    FROM nullable_customers
                    WHERE Score - 1 > 10 OR Score IS NULL
                    """;
            },
            """
            Id X Y
            1 101.5 -200
            3 NULL NULL
            """,
            expectedMaterializedQueries: "NullableCustomer[].Where(nullableCustomer => (((nullableCustomer.Score - Convert(1, Nullable`1)) > 10) OrElse (nullableCustomer.Score == null))).Select(nullableCustomer2 => new TdsProjection() {Id = nullableCustomer2.Id, X = (Convert(nullableCustomer2.Score, Nullable`1) + Convert(1.5, Nullable`1)), Y = -(nullableCustomer2.Score * Convert(2, Nullable`1))})");
    }

    // SqlClient re-encodes the command text, so the query delegate is called directly to keep the unpaired surrogate
    [Fact]
    public async Task QueryEngine_JsonFunctions_JsonTextWithAnUnpairedSurrogate_IsNotValidJson()
    {
        var handler = TdsQueryEngine.CreateQueryHandler(CreateQueryEngineOptions());
        Assert.Equal(0, await ExecuteScalarQueryAsync(handler, "SELECT ISJSON('\"\uDCDC\"') AS X FROM json_docs WHERE Id = 1"));
        foreach (var function in (string[])["JSON_VALUE('\"\uDCDC\"', '$')", "JSON_QUERY('[\"\uDCDC\"]')", "JSON_PATH_EXISTS('{\"\uDCDC\":1}', '$.a')"])
        {
            var result = await ExecuteQueryAsync(handler, $"SELECT {function} AS X FROM json_docs WHERE Id = 1");
            Assert.Equal(50004, result.Error?.Number);
            Assert.Contains("input is not a valid JSON document", result.Error?.Message, StringComparison.Ordinal);
        }

        static async Task<object?> ExecuteScalarQueryAsync(TdsQueryDelegate handler, string commandText)
        {
            var result = await ExecuteQueryAsync(handler, commandText);
            Assert.Null(result.Error?.Message);
            var resultSet = Assert.Single(result.ResultSets);
            return Assert.Single(resultSet.Rows)[0];
        }

        static async Task<TdsQueryResult> ExecuteQueryAsync(TdsQueryDelegate handler, string commandText)
        {
            return await handler(
                new TdsQueryContext
                {
                    RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, 1433),
                    RequestType = TdsQueryRequestType.SqlBatch,
                    CommandText = commandText,
                    HasCompleteParameters = true,
                },
                CancellationToken.None);
        }
    }

    [Fact]
    public async Task SqlClient_QueryEngine_XmlDataType_UntypedCast_ReturnsXml()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT CAST(Payload AS XML) AS PayloadXml
                    FROM xml_docs
                    WHERE Id = 1
                    """;
            },
            """
            PayloadXml
            <root><item id="1">Alpha</item><item id="2">Beta</item></root>
            """,
            expectedMaterializedQueries: "XmlDocumentRow[].Where(xmlDocumentRow => (xmlDocumentRow.Id == 1)).Select(xmlDocumentRow2 => new TdsProjection() {PayloadXml = ConvertToXmlCore(Convert(xmlDocumentRow2.Payload, Object), null, null, None, value(Meziantou.Framework.Tds.QueryEngine.XmlMethodContext+CapturedXmlMethodContext).Context)})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_XmlDataType_WithADtd_IsRejected()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        // A few hundred bytes of nested internal entities expand into megabytes, once per row, and the query
        // cannot be cancelled. XDocument.Parse allows that by default, so the engine has to opt out.
        await ExecuteQueryExpectingServerError(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT CAST('<?xml version="1.0"?><!DOCTYPE root [<!ENTITY a "aaaaaaaaaa"><!ENTITY b "&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;">]><root>&b;</root>' AS XML) AS Bomb
                    FROM xml_docs
                    WHERE Id = 1
                    """;
            },
            expectedErrorNumber: 50004,
            expectedMessageContains: "could not be parsed");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_XmlMethod_Query_ReturnsXmlFragment()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Payload.query('/root/item[@id="1"]') AS Fragment
                    FROM xml_docs
                    WHERE Id = 1
                    """;
            },
            """
            Fragment
            <item id="1">Alpha</item>
            """,
            expectedMaterializedQueries: "XmlDocumentRow[].Where(xmlDocumentRow => (xmlDocumentRow.Id == 1)).Select(xmlDocumentRow2 => new TdsProjection() {Fragment = XmlQueryCore(Convert(xmlDocumentRow2.Payload, Object), \"/root/item[@id=\"1\"]\", value(Meziantou.Framework.Tds.QueryEngine.XmlMethodContext+CapturedXmlMethodContext).Context)})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_XmlMethod_Query_Union_RemovesDuplicateFragments()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Payload.query('/root/item[1]') AS Fragment
                    FROM xml_docs
                    WHERE Id = 1
                    UNION
                    SELECT Payload.query('/root/item[1]') AS Fragment
                    FROM xml_docs
                    """;
            },
            """
            Fragment
            <item id="1">Alpha</item>
            <item id="3">Gamma</item>
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Distinct_OnAColumnOfANonPublicValueType()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        queryEngineOptions.AddQueryRoot("tickets", context => new[]
        {
            new Ticket(1, TicketStatus.Open),
            new Ticket(2, TicketStatus.Closed),
            new Ticket(3, TicketStatus.Open),
        }.AsQueryable());

        await ExecuteQuery(
            queryEngineOptions,
            command => command.CommandText = "SELECT DISTINCT Status FROM tickets",
            """
            Status
            0
            1
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_DateTimeParameter_WithMilliseconds_MatchesTheRow()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        queryEngineOptions.AddQueryRoot("shipments", context => new[]
        {
            new Shipment(1, new DateTime(2024, 1, 2, 3, 4, 5, 123, DateTimeKind.Unspecified)),
            new Shipment(2, new DateTime(2024, 1, 2, 3, 4, 5, 997, DateTimeKind.Unspecified)),
        }.AsQueryable());

        // datetime has a precision of 1/300 seconds: .123 is sent as 37/300 (.1233333), which is .123 once rounded
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = "SELECT Id FROM shipments WHERE ShippedAt = @shippedAt";
                _ = command.Parameters.Add(new SqlParameter("@shippedAt", SqlDbType.DateTime) { Value = new DateTime(2024, 1, 2, 3, 4, 5, 123, DateTimeKind.Unspecified) });
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_XmlMethod_Value_ReturnsScalarValue()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Payload.value('(/root/item[@id="2"]/text())[1]', 'nvarchar(max)') AS ItemValue
                    FROM xml_docs
                    WHERE Id = 1
                    """;
            },
            """
            ItemValue
            Beta
            """,
            expectedMaterializedQueries: "XmlDocumentRow[].Where(xmlDocumentRow => (xmlDocumentRow.Id == 1)).Select(xmlDocumentRow2 => new TdsProjection() {ItemValue = Convert(XmlValueCore(Convert(xmlDocumentRow2.Payload, Object), \"(/root/item[@id=\"2\"]/text())[1]\", System.String, value(Meziantou.Framework.Tds.QueryEngine.XmlMethodContext+CapturedXmlMethodContext).Context), String)})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_XmlMethod_Exist_FiltersRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM xml_docs
                    WHERE Payload.exist('/root/item[@id=2]') = 1
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "XmlDocumentRow[].Where(xmlDocumentRow => (XmlExistCore(Convert(xmlDocumentRow.Payload, Object), \"/root/item[@id=2]\", value(Meziantou.Framework.Tds.QueryEngine.XmlMethodContext+CapturedXmlMethodContext).Context) == 1)).Select(xmlDocumentRow2 => new TdsProjection() {Id = xmlDocumentRow2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_XmlMethod_Nodes_ReturnsRowsFromCrossApply()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT n.Item.value('(@id)[1]', 'int') AS ItemId
                    FROM xml_docs
                    CROSS APPLY Payload.nodes('/root/item') AS n(Item)
                    WHERE Id = 1
                    ORDER BY n.Item.value('(@id)[1]', 'int')
                    """;
            },
            """
            ItemId
            1
            2
            """,
            expectedMaterializedQueries: "XmlDocumentRow[].SelectMany(xmlDocumentRow => XmlNodesCore(Convert(xmlDocumentRow.Payload, Object), \"/root/item\", value(Meziantou.Framework.Tds.QueryEngine.XmlMethodContext+CapturedXmlMethodContext).Context).Select(sqlXmlValue => new TdsProjection() {Item = sqlXmlValue}), (xmlDocumentRow2, projection) => new TdsCarrier() {xml_docs = xmlDocumentRow2, n = projection}).Where(carrier => (carrier.xml_docs.Id == 1)).OrderBy(carrier2 => Convert(XmlValueCore(Convert(carrier2.n.Item, Object), \"(@id)[1]\", System.Int32, value(Meziantou.Framework.Tds.QueryEngine.XmlMethodContext+CapturedXmlMethodContext).Context), Int32)).Select(carrier3 => new TdsProjection() {ItemId = Convert(XmlValueCore(Convert(carrier3.n.Item, Object), \"(@id)[1]\", System.Int32, value(Meziantou.Framework.Tds.QueryEngine.XmlMethodContext+CapturedXmlMethodContext).Context), Int32)})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_XmlMethod_Nodes_AfterLeftJoin_RightSourceStaysNullable()
    {
        await ExecuteQuery(
            CreateQueryEngineOptions(),
            command =>
            {
                command.CommandText = """
                    SELECT x.Id, o.Region, n.Item.value('(@id)[1]', 'int') AS ItemId
                    FROM xml_docs x
                    LEFT JOIN orders o ON x.Id = o.Amount
                    CROSS APPLY x.Payload.nodes('/root/item') AS n(Item)
                    ORDER BY n.Item.value('(@id)[1]', 'int')
                    """;
            },
            """
            Id Region ItemId
            1 NULL 1
            1 NULL 2
            2 NULL 3
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_XmlMethod_Nodes_OrderByTheXmlNodeIsAnError()
    {
        // As SQL Server, an xml value cannot be sorted (error 305)
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQueryExpectingServerError(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT n.Item.value('(@id)[1]', 'int') AS ItemId
                    FROM xml_docs
                    CROSS APPLY Payload.nodes('/root/item') AS n(Item)
                    WHERE Id = 1
                    ORDER BY n.Item
                    """;
            },
            expectedErrorNumber: 305,
            expectedMessageContains: "cannot be compared or sorted");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_XmlSchemaCollection_FromOptions_ValidatesTypedXmlCast()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        queryEngineOptions.AddXmlSchemaCollection("dbo.BasicXml", """
            <xsd:schema xmlns:xsd="http://www.w3.org/2001/XMLSchema">
              <xsd:element name="root">
                <xsd:complexType>
                  <xsd:sequence>
                    <xsd:element name="item" minOccurs="0" maxOccurs="unbounded">
                      <xsd:complexType>
                        <xsd:simpleContent>
                          <xsd:extension base="xsd:string">
                            <xsd:attribute name="id" type="xsd:int" use="required" />
                          </xsd:extension>
                        </xsd:simpleContent>
                      </xsd:complexType>
                    </xsd:element>
                  </xsd:sequence>
                </xsd:complexType>
              </xsd:element>
            </xsd:schema>
            """);
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            TdsQueryEngine.CreateQueryHandler(queryEngineOptions));

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        var payload = await ExecuteWithTransientSqlRetry(async () =>
        {
            await using var connection = new SqlConnection(CreateConnectionString(port));
            await connection.OpenAsync();

            await using var selectCommand = connection.CreateCommand();
            selectCommand.CommandText = """
                SELECT CAST(Payload AS XML(dbo.BasicXml)) AS PayloadXml
                FROM xml_docs
                WHERE Id = 1
                """;
            await using var reader = await selectCommand.ExecuteReaderAsync();

            Assert.True(await reader.ReadAsync());
            var value = reader.GetString(0);
            Assert.False(await reader.ReadAsync());
            return value;
        });

        Assert.Equal("<root><item id=\"1\">Alpha</item><item id=\"2\">Beta</item></root>", payload);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Parameters_UsesSpExecuteSqlParameters()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE Id > @id
                    """;
                _ = command.Parameters.Add(new SqlParameter("@id", SqlDbType.Int) { Value = 1 });
            },
            """
            Id
            2
            4
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (customer.Id > 1)).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Parameters_AreSupportedInTheSelectList()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id, Id + @offset AS Shifted
                    FROM customers
                    ORDER BY Id
                    """;
                _ = command.Parameters.Add(new SqlParameter("@offset", SqlDbType.Int) { Value = 10 });
            },
            """
            Id Shifted
            1 11
            2 12
            4 14
            """,
            expectedMaterializedQueries: "Customer[].OrderBy(customer => customer.Id).Select(customer2 => new TdsProjection() {Id = customer2.Id, Shifted = (customer2.Id + 10)})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Parameters_AreSupportedInAGroupedAggregate()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Region, SUM(Amount * @factor) AS Total
                    FROM orders
                    GROUP BY Region
                    ORDER BY Region
                    """;
                _ = command.Parameters.Add(new SqlParameter("@factor", SqlDbType.Int) { Value = 2 });
            },
            """
            Region Total
            North 60
            South 10
            """,
            expectedMaterializedQueries: "Order[].GroupBy(order => order.Region).Select(group => new TdsProjection() {Region = group.Key, Total = group.Sum(order2 => (order2.Amount * 2))}).OrderBy(projection => projection.Region)");
    }

    [Fact]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The stored procedure name is generated within the test and not user-controlled.")]
    public async Task SqlClient_QueryEngine_StoredProcedure_MapsParametersToDelegate()
    {
        var procedureName = "query_engine_proc_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        var queryEngineOptions = CreateQueryEngineOptions();
        queryEngineOptions.StoredProcedures.Add(procedureName, (int id) => GetCustomers().Where(customer => customer.Id == id));

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandType = CommandType.StoredProcedure;
                command.CommandText = procedureName;
                _ = command.Parameters.Add(new SqlParameter("@id", SqlDbType.Int) { Value = 2 });
            },
            """
            Id Name
            2 Bob
            """,
            expectedMaterializedQueries: "");
    }

    [Fact]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The stored procedure name is generated within the test and not user-controlled.")]
    public async Task SqlClient_QueryEngine_StoredProcedure_CanUseQueryContext()
    {
        var procedureName = "query_engine_proc_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        var queryEngineOptions = CreateQueryEngineOptions();
        queryEngineOptions.StoredProcedures.Add(
            procedureName,
            (TdsQueryContext context, int id) =>
            {
                var userIdClaim = context.UserContext?.FindFirstValue(ClaimTypes.NameIdentifier);
                if (!int.TryParse(userIdClaim, NumberStyles.Integer, CultureInfo.InvariantCulture, out var userId))
                {
                    return Array.Empty<Customer>().AsQueryable();
                }

                return GetCustomers().Where(customer => customer.Id == id && customer.Id == userId);
            });

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandType = CommandType.StoredProcedure;
                command.CommandText = procedureName;
                _ = command.Parameters.Add(new SqlParameter("@id", SqlDbType.Int) { Value = 2 });
            },
            """
            Id Name
            2 Bob
            """,
            expectedMaterializedQueries: "",
            userContext: CreateUserContext("2"));
    }

    [Fact]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The stored procedure name is generated within the test and not user-controlled.")]
    public async Task SqlClient_QueryEngine_StoredProcedure_Unauthorized_ReturnsPermissionDenied()
    {
        var procedureName = "query_engine_proc_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        var queryEngineOptions = CreateQueryEngineOptions();
        queryEngineOptions.StoredProcedures.Add(procedureName, () => GetCustomers());
        queryEngineOptions.IsAuthorized = (context, resourceKind, resourceName) =>
            resourceKind != TdsQueryEngineResourceKind.StoredProcedure ||
            !string.Equals(resourceName, procedureName, StringComparison.OrdinalIgnoreCase);

        await ExecuteQueryExpectingServerError(
            queryEngineOptions,
            command =>
            {
                command.CommandType = CommandType.StoredProcedure;
                command.CommandText = procedureName;
            },
            expectedErrorNumber: 229,
            expectedMessageContains: "EXECUTE permission was denied");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_QueryRoot_Unauthorized_ReturnsPermissionDenied()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        queryEngineOptions.IsAuthorized = (context, resourceKind, resourceName) =>
            resourceKind != TdsQueryEngineResourceKind.QueryRoot ||
            !string.Equals(resourceName, "customers", StringComparison.OrdinalIgnoreCase);

        await ExecuteQueryExpectingServerError(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    """;
            },
            expectedErrorNumber: 229,
            expectedMessageContains: "SELECT permission was denied");
    }

    [Theory]
    // A denied query root has to stay denied however the SQL reaches it, not just as the top-level FROM. Every
    // one of these funnels through BuildTableSource -> ResolveConfiguredQueryRoot today; these cases pin that
    // down so a future translation feature cannot resolve a root some other way and skip the check.
    [InlineData("SELECT Id FROM orders")]
    [InlineData("SELECT Id FROM dbo.orders")]
    [InlineData("SELECT o.Id FROM customers c INNER JOIN orders o ON c.Id = o.Id")]
    [InlineData("SELECT o.Id FROM customers c LEFT JOIN orders o ON c.Id = o.Id")]
    [InlineData("WITH o AS (SELECT Id FROM orders) SELECT Id FROM o")]
    [InlineData("SELECT d.Id FROM (SELECT Id FROM orders) d")]
    [InlineData("SELECT Id FROM customers WHERE Id IN (SELECT Id FROM orders)")]
    [InlineData("SELECT Id FROM customers WHERE EXISTS (SELECT 1 FROM orders)")]
    [InlineData("SELECT Id FROM customers WHERE IIF(EXISTS (SELECT 1 FROM orders), 1, 0) = 1")]
    [InlineData("SELECT Id FROM customers UNION ALL SELECT Id FROM orders")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The query text comes from the test's own inline data.")]
    public async Task SqlClient_QueryEngine_QueryRoot_Unauthorized_IsDeniedThroughEveryReference(string commandText)
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        queryEngineOptions.IsAuthorized = (context, resourceKind, resourceName) =>
            resourceKind != TdsQueryEngineResourceKind.QueryRoot ||
            !string.Equals(resourceName, "orders", StringComparison.OrdinalIgnoreCase);

        await ExecuteQueryExpectingServerError(
            queryEngineOptions,
            command => command.CommandText = commandText,
            expectedErrorNumber: 229,
            expectedMessageContains: "SELECT permission was denied on the object 'orders'");
    }

    [Theory]
    // The mirror of the theory above: with the same handler, a root that is allowed still resolves through each
    // of those shapes, so the check is not simply denying everything.
    [InlineData("SELECT Id FROM customers")]
    [InlineData("SELECT c2.Id FROM customers c1 INNER JOIN customers c2 ON c1.Id = c2.Id")]
    [InlineData("WITH c AS (SELECT Id FROM customers) SELECT Id FROM c")]
    [InlineData("SELECT Id FROM customers WHERE EXISTS (SELECT 1 FROM customers)")]
    [InlineData("SELECT Id FROM customers WHERE IIF(EXISTS (SELECT 1 FROM customers), 1, 0) = 1")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The query text comes from the test's own inline data.")]
    public async Task SqlClient_QueryEngine_QueryRoot_Authorized_StillResolvesThroughEveryReference(string commandText)
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        queryEngineOptions.IsAuthorized = (context, resourceKind, resourceName) =>
            resourceKind != TdsQueryEngineResourceKind.QueryRoot ||
            !string.Equals(resourceName, "orders", StringComparison.OrdinalIgnoreCase);

        await ExecuteQuery(
            queryEngineOptions,
            command => command.CommandText = commandText,
            """
            Id
            1
            2
            4
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The stored procedure name is generated within the test and not user-controlled.")]
    public async Task SqlClient_QueryEngine_UnknownStoredProcedure_RemainsNotFoundError()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        queryEngineOptions.IsAuthorized = (context, resourceKind, resourceName) => false;

        await ExecuteQueryExpectingServerError(
            queryEngineOptions,
            command =>
            {
                command.CommandType = CommandType.StoredProcedure;
                command.CommandText = "query_engine_missing_proc_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
            },
            expectedErrorNumber: 50004,
            expectedMessageContains: "Unknown stored procedure");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_DuplicateCteName_ReturnsAQueryEngineError()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQueryExpectingServerError(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    WITH c AS (SELECT Id FROM customers), c AS (SELECT Id FROM customers)
                    SELECT Id FROM c
                    """;
            },
            expectedErrorNumber: 50004,
            expectedMessageContains: "Duplicate common table expression name 'c'");
    }

    // Invalid queries the parser accepts, and errors raised while the query runs, must be reported as query errors
    // rather than escape the engine as generic handler failures
    [Theory]
    [InlineData("SELECT Id FROM customers WHERE Id = $", 50004, "Invalid numeric literal '$'")]
    [InlineData("SELECT Id + 1e AS X FROM customers", 50004, "Invalid numeric literal '1e'")]
    [InlineData("SELECT Id FROM customers WHERE Id = CAST(99999999999999999999 AS int)", 50004, "Conversion failed when converting a value of type 'Decimal' to data type 'Int32'")]
    [InlineData("SELECT Id FROM customers WHERE CAST('x' AS datetime) = Id", 50004, "Cannot implicitly convert a value of type 'Int32' to 'DateTime'")]
    [InlineData("SELECT Id FROM customers WHERE CAST(-'1' AS datetime) = Id", 50004, "The unary minus operator requires a numeric operand")]
    [InlineData("SELECT Id FROM customers WHERE Name < 'x'", 50004, "Comparison operator 'LessThan' is not supported between values of type 'String' and 'String'")]
    [InlineData("SELECT c1.Id FROM customers c1 INNER JOIN customers c1 ON c1.Id = c2.Id", 50004, "Duplicate alias 'c1'")]
    [InlineData("SELECT c.Id FROM customers c INNER JOIN orders c ON c.Id = c.Id", 50004, "Duplicate alias 'c'")]
    [InlineData("SELECT Id FROM customers c1 INNER JOIN customers c2 ON c1.Id = c2.Id", 50004, "Ambiguous or unknown column 'Id'")]
    [InlineData("SELECT Id '' FROM customers", 50004, "An object or column name is missing or empty")]
    [InlineData("SELECT Id AS [a\0b] FROM customers", 50004, "An object or column name contains a null character")]
    [InlineData("SELECT Id.value() AS Value FROM customers", 50004, "xml.value requires an XQuery argument and a SQL type argument")]
    [InlineData("SELECT Region, Amount, COUNT(*) AS Count FROM orders GROUP BY Region, Amount, Amount", 50004, "Duplicate GROUP BY column 'Amount'")]
    [InlineData("SELECT ISJSON( FETCH NEXT x FROM json_docs", 50004, "Invalid SQL query")]
    [InlineData("SELECT Id FROM customers WHERE CASE DAY(CAST('02-70' AS datetime????????????????????????????????????????????????????????????????)) = 10 AND Id = 1", 50004, "Invalid SQL query")]
    [InlineData("SELECT Id FROM customers WHERE CASE DAY(CAST('02-70' AS datetime ) ) ) ) ) ) ) ) ) ) ) ) ) ) ) ) ) ) ) ) ) ) ) ) ) ) ) ) ) ) ) )) = 10 AND Id = 1", 50004, "Invalid SQL query")]
    [InlineData("SELECT CAST('abc' AS int) AS X FROM customers", 50004, "Conversion failed when converting a value of type 'String' to data type 'Int32'")]
    [InlineData("SELECT Id FROM customers WHERE CAST('<garbage>' AS datetime) > CAST('2020-01-01' AS datetime)", 50004, "Conversion failed when converting a value of type 'String' to data type 'DateTime'")]
    [InlineData("SELECT Id FROM customers WHERE TAN(Name) = 0", 50004, "Conversion failed")]
    [InlineData("SELECT Id FROM xml_docs WHERE Payload.exist('1/root/item[@ido.=2]') = 1", 50004, "The XQuery expression cannot be evaluated")]
    [InlineData("SELECT Id.exist(Score) AS X FROM nullable_customers", 50004, "xml.exist requires a string XQuery argument")]
    [InlineData("SELECT Id FROM customers WHERE DATEADD(day, -2147483647, CAST('2024-01-01' AS datetime)) > CAST('2024-01-01' AS datetime)", 517, "Adding a value to a 'datetime' column caused an overflow.")]
    [InlineData("SELECT Id / 0 AS X FROM customers", 8134, "Divide by zero error encountered.")]
    [InlineData("SELECT Id FROM customers WHERE Id + 2147483647 > 0", 8115, "Arithmetic overflow error.")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task SqlClient_QueryEngine_InvalidQuery_ReturnsAQueryError(string commandText, int expectedErrorNumber, string expectedMessage)
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQueryExpectingServerError(
            queryEngineOptions,
            command => command.CommandText = commandText,
            expectedErrorNumber,
            expectedMessage);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ReplaceFunction_WithAnEmptyPattern_ReturnsTheValue()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT REPLACE(Name, '', 'x') AS Value
                    FROM customers
                    WHERE Id = 1
                    """;
            },
            """
            Value
            Alice
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_RoundFunction_AcceptsAnyLength()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT ROUND(748.58, -2) AS Hundreds, ROUND(748.58, -4) AS TenThousands, ROUND(1.26, 18) AS ManyDigits, ROUND(1.26, -400) AS Tiny
                    FROM customers
                    WHERE Id = 1
                    """;
            },
            """
            Hundreds TenThousands ManyDigits Tiny
            700 0 1.26 0
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_XmlMethod_WithAnXQueryOnlyExpression_ReturnsAQueryEngineError()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        // The XML methods evaluate XPath 1.0, so a FLWOR expression is not supported. It has to say so rather
        // than letting XPathException escape as a generic handler failure.
        await ExecuteQueryExpectingServerError(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Payload.value('for $i in /root/item return string($i)', 'nvarchar(max)') AS Value
                    FROM xml_docs
                    WHERE Id = 1
                    """;
            },
            expectedErrorNumber: 50004,
            expectedMessageContains: "is not a supported XPath 1.0 expression");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_SchemaQualifiedTableName_ResolvesTheQueryRoot()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        await ExecuteQuery(
            queryEngineOptions,
            command => command.CommandText = "SELECT Id FROM dbo.customers",
            """
            Id
            1
            2
            4
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_InvalidQuery_ReturnsServerError()
    {
        var invalidQueryTask = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queryEngineOptions = CreateQueryEngineOptions();

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            async (context, cancellationToken) =>
            {
                var result = await TdsQueryEngine.CreateQueryHandler(queryEngineOptions)(context, cancellationToken);
                invalidQueryTask.TrySetResult(result.Error is not null);
                return result;
            });

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        var exception = await ExecuteWithTransientSqlRetry(async () =>
        {
            await using var connection = new SqlConnection(CreateConnectionString(port));
            await connection.OpenAsync();

            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT Id
                FROM customers
                WHERE Id =
                """;

            return await Assert.ThrowsAsync<SqlException>(() => command.ExecuteReaderAsync());
        });

        Assert.Equal(50004, exception.Number);
        Assert.True(await invalidQueryTask.Task.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task SqlClient_QueryEngine_OptionsAreSnapshottedWhenTheHandlerIsCreated()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        var handler = TdsQueryEngine.CreateQueryHandler(queryEngineOptions);

        // Registering after the handler exists is ignored rather than racing in-flight queries.
        queryEngineOptions.AddQueryRoot("late_root", _ => GetCustomers().AsQueryable());

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            handler);

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id FROM late_root";

        var exception = await Assert.ThrowsAsync<SqlException>(() => command.ExecuteReaderAsync());

        Assert.Equal(50004, exception.Number);
        Assert.Contains("late_root", exception.Message);
    }

    [Fact]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query is generated within the test and not user-controlled.")]
    public async Task SqlClient_QueryEngine_ManyDistinctProjectionShapes_AreServedConcurrently()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            TdsQueryEngine.CreateQueryHandler(queryEngineOptions));

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        // Each alias produces a distinct projection shape, so this exercises both the emit path and the
        // lock-free cache-hit path from several connections at once.
        var results = await Task.WhenAll(Enumerable.Range(0, 24).Select(async index =>
        {
            await using var connection = new SqlConnection(CreateConnectionString(port));
            await connection.OpenAsync();

            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT Id AS Alias{index % 8} FROM customers";

            await using var reader = await command.ExecuteReaderAsync();
            return reader.GetName(0);
        }));

        Assert.Equal(Enumerable.Range(0, 24).Select(index => $"Alias{index % 8}"), results);
    }

    [Fact]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query is generated within the test and not user-controlled.")]
    public async Task SqlClient_QueryEngine_ProjectionShapesSpanningSeveralDynamicAssemblies_CanReferenceEachOther()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            TdsQueryEngine.CreateQueryHandler(queryEngineOptions));

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        await using var connection = new SqlConnection(CreateConnectionString(port));
        await connection.OpenAsync();

        // The emitted types are packed in several dynamic assemblies, and each query emits a new carrier type
        // because the CROSS APPLY alias changes. The column alias first reuses one projection type, then
        // alternates with a second projection type emitted more than one assembly later, so the next
        // carriers reference projection types from two different assemblies.
        for (var index = 0; index < 250; index++)
        {
            await using var command = connection.CreateCommand();
            var columnAlias = index < 80 ? "Item0" : $"Item{index % 2}";
            command.CommandText = $"""
                SELECT n{index}.{columnAlias}.value('(@id)[1]', 'int') AS ItemId
                FROM xml_docs
                CROSS APPLY Payload.nodes('/root/item') AS n{index}({columnAlias})
                WHERE Id = 1
                ORDER BY n{index}.{columnAlias}.value('(@id)[1]', 'int')
                """;

            await using var reader = await command.ExecuteReaderAsync();
            Assert.Equal("ItemId\n1\n2", await ReadResultAsync(reader));
        }
    }

    [Fact]
    public async Task Documentation_QueryEngineQuickStart()
    {
        #region TdsServer_QueryEngineQuickStart
        var products = new[]
        {
            new { Id = 1, Name = "Keyboard", Price = 49.90m },
            new { Id = 2, Name = "Mouse", Price = 19.50m },
            new { Id = 3, Name = "Monitor", Price = 189.00m },
        }.AsQueryable();

        var queryEngineOptions = new TdsQueryEngineOptions();
        queryEngineOptions.AddQueryRoot("products", context => products);

        var options = new TdsServerOptions();
        options.AddTcpListener(port: 0, bindAddress: IPAddress.Loopback);
        using var server = new TdsServer(
            options,
            authenticationHandler: (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()),
            queryHandler: TdsQueryEngine.CreateQueryHandler(queryEngineOptions));
        await server.StartAsync();

        await using var connection = new SqlConnection($"Server=127.0.0.1,{server.Ports[0]};User ID=app;Password=Password123!;Encrypt=Optional");
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Name, Price FROM dbo.products WHERE Price < @maxPrice ORDER BY Name";
        command.Parameters.Add(new SqlParameter("@maxPrice", SqlDbType.Decimal) { Value = 50m });

        var names = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                names.Add(reader.GetString(0));
            }
        }

        Assert.Equal(["Keyboard", "Mouse"], names);
        #endregion
    }

    [Fact]
    public async Task Documentation_QueryEngineStoredProcedure()
    {
        var queryEngineOptions = new TdsQueryEngineOptions();

        #region TdsServer_QueryEngineStoredProcedure
        var products = new[]
        {
            new { Id = 1, Name = "Keyboard" },
            new { Id = 2, Name = "Mouse" },
            new { Id = 3, Name = "Webcam" },
        };

        queryEngineOptions.StoredProcedures.Add(
            "SearchProducts",
            async (TdsQueryContext context, string name, int top = 10, CancellationToken cancellationToken = default) =>
            {
                await Task.Yield(); // call an async API with cancellationToken here
                return products.Where(product => product.Name.Contains(name, StringComparison.OrdinalIgnoreCase)).Take(top).ToArray();
            });
        #endregion

        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandType = CommandType.StoredProcedure;
                command.CommandText = "SearchProducts";
                _ = command.Parameters.Add(new SqlParameter("@name", SqlDbType.NVarChar, 50) { Value = "o" });
            },
            """
            Id Name
            1 Keyboard
            2 Mouse
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task Documentation_QueryEngineScalarFunction()
    {
        var queryEngineOptions = CreateQueryEngineOptions();

        #region TdsServer_QueryEngineScalarFunction
        queryEngineOptions.AddScalarFunction(
            "UPPER",
            arguments => Expression.Call(arguments[0], typeof(string).GetMethod(nameof(string.ToUpper), Type.EmptyTypes)!));
        #endregion

        await ExecuteQuery(
            queryEngineOptions,
            command => command.CommandText = "SELECT UPPER(Name) AS Name FROM customers WHERE Id = 1",
            """
            Name
            ALICE
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Like_PrefixPattern_UsesStartsWith()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE Name LIKE 'A%'
                    """;
            },
            """
            Id
            1
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((customer.Name != null) AndAlso customer.Name.StartsWith(\"A\", Ordinal))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Like_ContainsPattern_UsesContains()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE Name LIKE '%i%'
                    """;
            },
            """
            Id
            1
            4
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => ((customer.Name != null) AndAlso customer.Name.Contains(\"i\"))).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Like_WildcardsAndCharacterSets_ReturnsMatchingRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE Name LIKE '[A-C]_%'
                    """;
            },
            """
            Id
            1
            2
            """,
            expectedMaterializedQueries: "Customer[].Where(customer => (Like(customer.Name, \"[A-C]_%\", null) == True)).Select(customer2 => new TdsProjection() {Id = customer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Like_WithParameterPattern_ReturnsMatchingRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = "SELECT Id FROM customers WHERE Name LIKE @pattern";
                _ = command.Parameters.Add(new SqlParameter("@pattern", SqlDbType.NVarChar, 50) { Value = "%b" });
            },
            """
            Id
            2
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_NotLike_ExcludesNullValues()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM nullable_customers
                    WHERE Name NOT LIKE 'A%'
                    """;
            },
            """
            Id
            2
            """,
            expectedMaterializedQueries: "NullableCustomer[].Where(nullableCustomer => ((nullableCustomer.Name != null) AndAlso Not(nullableCustomer.Name.StartsWith(\"A\", Ordinal)))).Select(nullableCustomer2 => new TdsProjection() {Id = nullableCustomer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_NotOfLike_ExcludesNullValues()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM nullable_customers
                    WHERE NOT (Name LIKE '_li%')
                    """;
            },
            """
            Id
            2
            """,
            expectedMaterializedQueries: "NullableCustomer[].Where(nullableCustomer => (Like(nullableCustomer.Name, \"_li%\", null) == False)).Select(nullableCustomer2 => new TdsProjection() {Id = nullableCustomer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Like_WithColumnPattern_ReturnsMatchingRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM nullable_customers
                    WHERE Name LIKE Name
                    """;
            },
            """
            Id
            1
            2
            """,
            expectedMaterializedQueries: "NullableCustomer[].Where(nullableCustomer => (Like(nullableCustomer.Name, nullableCustomer.Name, null) == True)).Select(nullableCustomer2 => new TdsProjection() {Id = nullableCustomer2.Id})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Like_WithEscape_MatchesWildcardCharacters()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM customers
                    WHERE Name + '_%' LIKE 'B%!_!%' ESCAPE '!'
                    """;
            },
            """
            Id
            2
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Like_WithInvalidEscape_ReturnsError()
    {
        await ExecuteQueryExpectingServerError(
            CreateQueryEngineOptions(),
            command => command.CommandText = "SELECT Id FROM customers WHERE Name LIKE 'A%' ESCAPE '!!'",
            expectedMessageContains: "ESCAPE");
    }

    [Theory]
    [InlineData("Name LIKE 'A%'", new[] { 1 })]
    [InlineData("Name LIKE '%e'", new[] { 1 })]
    [InlineData("Name LIKE '%i%'", new[] { 1, 4 })]
    [InlineData("Name LIKE 'Bob'", new[] { 2 })]
    [InlineData("Name LIKE 'bob'", new int[0])]
    [InlineData("Name LIKE '_ob'", new[] { 2 })]
    [InlineData("Name LIKE 'B_'", new int[0])]
    [InlineData("Name LIKE 'A%e'", new[] { 1 })]
    [InlineData("Name LIKE 'D_v%'", new[] { 4 })]
    [InlineData("Name LIKE '%'", new[] { 1, 2, 4 })]
    [InlineData("Name LIKE ''", new int[0])]
    [InlineData("Name LIKE '_____'", new[] { 1, 4 })]
    [InlineData("Name LIKE '%_%_%_%_%_%'", new[] { 1, 4 })]
    [InlineData("Name LIKE '[AB]%'", new[] { 1, 2 })]
    [InlineData("Name LIKE '[^AB]%'", new[] { 4 })]
    [InlineData("Name LIKE '[A-C]%'", new[] { 1, 2 })]
    [InlineData("Name LIKE '[C-A]%'", new[] { 1, 2 })]
    [InlineData("Name LIKE '%[dD]'", new[] { 4 })]
    [InlineData("Name LIKE '[-B]%'", new[] { 2 })]
    [InlineData("Name LIKE '[B-]%'", new[] { 2 })]
    [InlineData("Name LIKE '[]%'", new int[0])]
    [InlineData("Name LIKE '[^]%'", new[] { 1, 2, 4 })]
    [InlineData("Name LIKE '[A'", new int[0])]
    [InlineData("Name + '[A' LIKE '%[A'", new[] { 1, 2, 4 })]
    [InlineData("Name + '.*' LIKE 'Bob.*'", new[] { 2 })]
    [InlineData("Name + '.*' LIKE '_ob.*'", new[] { 2 })]
    [InlineData("Name NOT LIKE '%i%'", new[] { 2 })]
    [InlineData("Name NOT LIKE '_ob'", new[] { 1, 4 })]
    [InlineData("Name LIKE 'Bo!b' ESCAPE '!'", new[] { 2 })]
    [InlineData("Name LIKE 'Bob!' ESCAPE '!'", new int[0])]
    [InlineData("Name + '%' LIKE '%!%' ESCAPE '!'", new[] { 1, 2, 4 })]
    [InlineData("Name + '[x]' LIKE '%![x]' ESCAPE '!'", new[] { 1, 2, 4 })]
    [InlineData("Name + 'x' LIKE '%[!x]' ESCAPE '!'", new[] { 1, 2, 4 })]
    [InlineData("Name + '%' LIKE 'Bob%%' ESCAPE '%'", new[] { 2 })]
    [InlineData("Name + '_' LIKE '%__' ESCAPE '_'", new[] { 1, 2, 4 })]
    [InlineData("Id LIKE '4'", new[] { 4 })]
    [InlineData("Name LIKE NULL", new int[0])]
    [InlineData("Name NOT LIKE NULL", new int[0])]
    [InlineData("NULL LIKE '%'", new int[0])]
    [InlineData("Name LIKE '%' ESCAPE NULL", new int[0])]
    public async Task QueryEngine_Like_MatchesPattern(string predicate, int[] expectedIds)
    {
        var handler = TdsQueryEngine.CreateQueryHandler(CreateQueryEngineOptions());
        var result = await handler(
            new TdsQueryContext
            {
                RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, 1433),
                RequestType = TdsQueryRequestType.SqlBatch,
                CommandText = "SELECT Id FROM customers WHERE " + predicate,
                HasCompleteParameters = true,
            },
            CancellationToken.None);

        Assert.Null(result.Error?.Message);
        var resultSet = Assert.Single(result.ResultSets);
        Assert.Equal(expectedIds, [.. resultSet.Rows.Select(row => Assert.IsType<int>(row[0]))]);
    }

    [Fact]
    public async Task QueryEngine_Like_LargePattern_MatchesPattern()
    {
        var handler = TdsQueryEngine.CreateQueryHandler(CreateQueryEngineOptions());
        Assert.Equal([1], await ExecuteLikeAsync(handler, "Name", "'" + new string('%', 1_990) + "_li" + new string('%', 1_990) + "'"));
        Assert.Equal([], await ExecuteLikeAsync(handler, "Name", "'" + string.Concat(Enumerable.Repeat("%[^x]", 800)) + "'"));
        Assert.Equal([1, 4], await ExecuteLikeAsync(handler, "Name", "'%" + string.Concat(Enumerable.Repeat("_%", 4)) + "'"));

        // A long prefix that matches everywhere, followed by a mismatch: each position of the value must not rescan it
        var value = new string('a', 1_000_000);
        Assert.Equal([], await ExecuteLikeAsync(handler, "@value + Name", "@pattern", ("@value", value), ("@pattern", "%" + new string('a', 2_000) + "_b")));
        Assert.Equal([1], await ExecuteLikeAsync(handler, "@value + Name", "@pattern", ("@value", value), ("@pattern", "%" + new string('a', 2_000) + "_l%")));
    }

    [Fact]
    public async Task QueryEngine_Like_PatternLongerThan8000Bytes_ReturnsError()
    {
        var handler = TdsQueryEngine.CreateQueryHandler(CreateQueryEngineOptions());
        Assert.Equal([1, 2, 4], await ExecuteLikeAsync(handler, "Name", "@pattern", ("@pattern", new string('%', 4_000))));
        foreach (var (pattern, parameters) in new (string Pattern, (string Name, string Value)[] Parameters)[]
        {
            ("'" + new string('%', 4_001) + "'", []),
            ("'" + new string('%', 4_000) + "_'", []),
            ("@pattern", [("@pattern", new string('%', 4_001))]),
        })
        {
            var result = await handler(CreateLikeContext("Name", pattern, parameters), CancellationToken.None);
            Assert.Equal("The pattern of LIKE can be a maximum of 8,000 bytes.", result.Error?.Message);
        }
    }

    private static async Task<int[]> ExecuteLikeAsync(TdsQueryDelegate handler, string value, string pattern, params (string Name, string Value)[] parameters)
    {
        var result = await handler(CreateLikeContext(value, pattern, parameters), CancellationToken.None);
        Assert.Null(result.Error?.Message);
        var resultSet = Assert.Single(result.ResultSets);
        return [.. resultSet.Rows.Select(row => Assert.IsType<int>(row[0]))];
    }

    private static TdsQueryContext CreateLikeContext(string value, string pattern, (string Name, string Value)[] parameters)
    {
        return new TdsQueryContext
        {
            RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, 1433),
            RequestType = TdsQueryRequestType.SqlBatch,
            CommandText = "SELECT Id FROM customers WHERE " + value + " LIKE " + pattern,
            Parameters = [.. parameters.Select(parameter => new TdsQueryParameter { Name = parameter.Name, Value = parameter.Value, Type = TdsColumnType.NVarChar })],
            HasCompleteParameters = true,
        };
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ScalarSubquery_CountInSelect_ReturnsCorrelatedValues()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT c.Id, (SELECT COUNT(*) FROM orders o WHERE o.Id = c.Id) AS OrderCount
                    FROM customers c
                    ORDER BY c.Id
                    """;
            },
            """
            Id OrderCount
            1 1
            2 1
            4 0
            """,
            expectedMaterializedQueries: "Customer[].OrderBy(customer => customer.Id).Select(customer2 => new TdsProjection() {Id = customer2.Id, OrderCount = Order[].Where(order => (order.Id == customer2.Id)).Count()})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ScalarSubquery_AggregatesOverNoRow_ReturnNull()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT
                        c.Id,
                        (SELECT MAX(o.Amount) FROM orders o WHERE o.Id = c.Id) AS MaxAmount,
                        (SELECT MIN(o.Region) FROM orders o WHERE o.Id = c.Id) AS MinRegion,
                        (SELECT SUM(o.Amount) FROM orders o WHERE o.Id = c.Id) AS TotalAmount,
                        (SELECT AVG(o.Amount) FROM orders o WHERE o.Id = c.Id) AS AverageAmount
                    FROM customers c
                    ORDER BY c.Id
                    """;
            },
            """
            Id MaxAmount MinRegion TotalAmount AverageAmount
            1 10 North 10 10
            2 20 North 20 20
            4 NULL NULL NULL NULL
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ScalarSubquery_ColumnInSelect_ReturnsNullWhenNoRow()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT c.Id, (SELECT o.Region FROM orders o WHERE o.Id = c.Id) AS Region
                    FROM customers c
                    ORDER BY c.Id
                    """;
            },
            """
            Id Region
            1 North
            2 North
            4 NULL
            """,
            expectedMaterializedQueries: "Customer[].OrderBy(customer => customer.Id).Select(customer2 => new TdsProjection() {Id = customer2.Id, Region = ScalarSubqueryCore(Order[].Where(order => (order.Id == customer2.Id)).Select(order2 => order2.Region))})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ScalarSubquery_TopWithOrderBy_ReturnsFirstValue()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id, (SELECT TOP 1 o.Region FROM orders o ORDER BY o.Amount) AS SmallestOrderRegion
                    FROM customers
                    WHERE Id = 1
                    """;
            },
            """
            Id SmallestOrderRegion
            1 South
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ScalarSubquery_InWhere_FiltersRows()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id
                    FROM orders
                    WHERE Amount > (SELECT AVG(Amount) FROM orders) OR Id = (SELECT MIN(Id) FROM customers)
                    ORDER BY Id
                    """;
            },
            """
            Id
            1
            2
            """,
            expectedMaterializedQueries: null);
    }

    [Theory]
    [InlineData("SELECT Id FROM customers WHERE Id <> (SELECT o.Id FROM orders o WHERE o.Id = 42)")]
    [InlineData("SELECT Id FROM customers WHERE Id <> +(SELECT o.Id FROM orders o WHERE o.Id = 42)")]
    [InlineData("SELECT Id FROM customers WHERE Id <> -(SELECT o.Id FROM orders o WHERE o.Id = 42)")]
    [InlineData("SELECT Id FROM customers WHERE Id <> 1 + (SELECT o.Id FROM orders o WHERE o.Id = 42)")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The query text comes from the test's own inline data.")]
    public async Task SqlClient_QueryEngine_ScalarSubquery_ComparedWithNoRow_MatchesNothing(string query)
    {
        // An empty subquery is NULL, through the operators too: no row compares with it
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = query;
            },
            """
            Id
            """,
            expectedMaterializedQueries: null);
    }

    [Theory]
    [InlineData("SELECT Id FROM customers WHERE 1 = +NULL")]
    [InlineData("SELECT Id FROM customers WHERE Id = +NULL")]
    [InlineData("SELECT Id FROM customers WHERE Id <> -NULL")]
    [InlineData("SELECT Id FROM customers WHERE Name <> +NULL")]
    [InlineData("SELECT Id FROM customers WHERE ASIN(0) = ++++NULL")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The query text comes from the test's own inline data.")]
    public async Task SqlClient_QueryEngine_UnaryOperatorOnNullLiteral_MatchesNothing(string query)
    {
        // A unary operator applied to NULL is NULL: no row compares with it
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = query;
            },
            """
            Id
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ScalarSubquery_ReturningSeveralRows_ReturnsError()
    {
        await ExecuteQueryExpectingServerError(
            CreateQueryEngineOptions(),
            command => command.CommandText = "SELECT Id, (SELECT Region FROM orders) AS Region FROM customers",
            expectedErrorNumber: 512,
            expectedMessageContains: "Subquery returned more than 1 value");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ScalarSubquery_WithSeveralColumns_ReturnsError()
    {
        await ExecuteQueryExpectingServerError(
            CreateQueryEngineOptions(),
            command => command.CommandText = "SELECT Id, (SELECT Id, Region FROM orders) AS Region FROM customers",
            expectedErrorNumber: 116);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_ScalarSubquery_WithOrderByWithoutTop_ReturnsError()
    {
        await ExecuteQueryExpectingServerError(
            CreateQueryEngineOptions(),
            command => command.CommandText = "SELECT Id, (SELECT Region FROM orders ORDER BY Amount) AS Region FROM customers",
            expectedErrorNumber: 1033);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_MultipleStatements_ReturnOneResultSetPerStatement()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    SELECT Id, Name FROM customers WHERE Id = 1;
                    SELECT Region FROM orders WHERE Id = 3
                    SELECT Id FROM customers WHERE Id > 10;
                    """;
            },
            """
            Id Name
            1 Alice

            Region
            South

            Id
            """,
            expectedMaterializedQueries: """
                Customer[].Where(customer => (customer.Id == 1)).Select(customer2 => new TdsProjection() {Id = customer2.Id, Name = customer2.Name})
                Order[].Where(order => (order.Id == 3)).Select(order2 => new TdsProjection() {Region = order2.Region})
                Customer[].Where(customer => (customer.Id > 10)).Select(customer2 => new TdsProjection() {Id = customer2.Id})
                """);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_MultipleStatements_ShareParametersAndUseTheirOwnCommonTableExpressions()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        await ExecuteQuery(
            queryEngineOptions,
            command =>
            {
                command.CommandText = """
                    WITH c AS (SELECT Id, Name FROM customers WHERE Id = @id) SELECT Name FROM c;
                    WITH c AS (SELECT Id, Amount FROM orders WHERE Id = @id) SELECT Amount FROM c;
                    """;
                _ = command.Parameters.Add(new SqlParameter("@id", SqlDbType.Int) { Value = 2 });
            },
            """
            Name
            Bob

            Amount
            20
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_MultipleStatements_ReadWithDataSet_FillsOneTablePerStatement()
    {
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);
        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            TdsQueryEngine.CreateQueryHandler(CreateQueryEngineOptions()));
        await server.StartAsync();

        var tableCount = await ExecuteWithTransientSqlRetry(async () =>
        {
            await using var connection = new SqlConnection(CreateConnectionString(Assert.Single(server.Ports)));
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT Id FROM customers; SELECT Id FROM orders";
            using var adapter = new SqlDataAdapter(command);
            using var dataSet = new DataSet() { Locale = CultureInfo.InvariantCulture };
            adapter.Fill(dataSet);
            Assert.Equal(3, dataSet.Tables[0].Rows.Count);
            Assert.Equal(3, dataSet.Tables[1].Rows.Count);
            return dataSet.Tables.Count;
        });

        Assert.Equal(2, tableCount);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_MultipleStatements_WithAnInvalidStatement_ReturnsError()
    {
        await ExecuteQueryExpectingServerError(
            CreateQueryEngineOptions(),
            command => command.CommandText = "SELECT Id FROM customers; SELECT Id FROM unknown_table",
            expectedMessageContains: "unknown_table");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_MultipleStatements_WithANonSelectStatement_ReturnsError()
    {
        await ExecuteQueryExpectingServerError(
            CreateQueryEngineOptions(),
            command => command.CommandText = "SELECT Id FROM customers; DECLARE @x int",
            expectedMessageContains: "Only SELECT, INSERT, UPDATE and DELETE statements are supported.");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_RecursiveCte_WalksAHierarchy()
    {
        await ExecuteQuery(
            CreateQueryEngineOptions(),
            command =>
            {
                command.CommandText = """
                    WITH chain AS (
                        SELECT Id, Name, 0 AS Level FROM employees WHERE ManagerId IS NULL
                        UNION ALL
                        SELECT e.Id, e.Name, c.Level + 1 FROM employees e INNER JOIN chain c ON e.ManagerId = c.Id
                    )
                    SELECT Id, Name, Level FROM chain ORDER BY Level, Id
                    """;
            },
            """
            Id Name Level
            1 Alice 0
            2 Bob 1
            3 Carol 1
            4 Dave 2
            5 Eve 3
            """,
            expectedMaterializedQueries: "chain.OrderBy(projection => projection.Level).ThenBy(projection2 => projection2.Id).Select(projection3 => new TdsProjection() {Id = projection3.Id, Name = projection3.Name, Level = projection3.Level})");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_RecursiveCte_WithColumnListAndParameter_GeneratesASequence()
    {
        await ExecuteQuery(
            CreateQueryEngineOptions(),
            command =>
            {
                command.CommandText = """
                    WITH numbers (n) AS (
                        SELECT Id FROM customers WHERE Id = 1
                        UNION ALL
                        SELECT n + 1 FROM numbers WHERE n < @max
                    )
                    SELECT n FROM numbers ORDER BY n DESC
                    """;
                _ = command.Parameters.Add(new SqlParameter("@max", SqlDbType.Int) { Value = 5 });
            },
            """
            n
            5
            4
            3
            2
            1
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_RecursiveCte_ReadTwice_ReturnsTheSameRows()
    {
        // A self join enumerates the expression again while the first enumeration is in progress
        await ExecuteQuery(
            CreateQueryEngineOptions(),
            command =>
            {
                command.CommandText = """
                    WITH numbers (n) AS (
                        SELECT Id FROM customers WHERE Id = 1
                        UNION ALL
                        SELECT n + 1 FROM numbers WHERE n < 3
                    )
                    SELECT a.n AS A, b.n AS B FROM numbers a INNER JOIN numbers b ON a.n = b.n ORDER BY a.n
                    """;
            },
            """
            A B
            1 1
            2 2
            3 3
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_RecursiveCte_NullableRecursiveColumn_MakesTheColumnNullable()
    {
        await ExecuteQuery(
            CreateQueryEngineOptions(),
            command =>
            {
                command.CommandText = """
                    WITH tree AS (
                        SELECT Id, Id AS ParentId FROM employees WHERE ManagerId IS NULL
                        UNION ALL
                        SELECT e.Id, e.ManagerId FROM employees e INNER JOIN tree t ON e.ManagerId = t.Id
                    )
                    SELECT Id, ParentId FROM tree WHERE Id < 4 ORDER BY Id
                    """;
            },
            """
            Id ParentId
            1 1
            2 1
            3 1
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_RecursiveCte_MaxRecursion_AllowsTheLevelsOfTheHint()
    {
        await ExecuteQuery(
            CreateQueryEngineOptions(),
            command =>
            {
                command.CommandText = """
                    WITH numbers (n) AS (
                        SELECT Id FROM customers WHERE Id = 1
                        UNION ALL
                        SELECT n + 1 FROM numbers WHERE n < 5
                    )
                    SELECT n FROM numbers ORDER BY n
                    OPTION (MAXRECURSION 4)
                    """;
            },
            """
            n
            1
            2
            3
            4
            5
            """,
            expectedMaterializedQueries: null);
    }

    [Theory]
    [InlineData("OPTION (MAXRECURSION 3)")]
    [InlineData("")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task SqlClient_QueryEngine_RecursiveCte_ExceedingMaxRecursion_ReturnsError(string hint)
    {
        await ExecuteQueryExpectingServerError(
            CreateQueryEngineOptions(),
            command => command.CommandText = $"WITH numbers (n) AS (SELECT Id FROM customers WHERE Id = 1 UNION ALL SELECT n + 1 FROM numbers WHERE n < 1000) SELECT n FROM numbers {hint}",
            expectedErrorNumber: 530,
            expectedMessageContains: "The maximum recursion");
    }

    [Fact]
    public async Task SqlClient_QueryEngine_RecursiveCte_ExceedingMaxRows_ReturnsError()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        queryEngineOptions.MaxRecursiveCommonTableExpressionRows = 3;
        await ExecuteQueryExpectingServerError(
            queryEngineOptions,
            command => command.CommandText = "WITH numbers (n) AS (SELECT Id FROM customers WHERE Id = 1 UNION ALL SELECT n + 1 FROM numbers WHERE n < 10) SELECT n FROM numbers OPTION (MAXRECURSION 0)",
            expectedMessageContains: "returned more than 3 rows");
    }

    [Theory]
    [InlineData("WITH c AS (SELECT Id FROM customers UNION SELECT c.Id FROM c) SELECT Id FROM c", 252)]
    [InlineData("WITH c AS (SELECT Id FROM c) SELECT Id FROM c", 246)]
    [InlineData("WITH c AS (SELECT Id FROM customers UNION ALL SELECT a.Id FROM c a INNER JOIN c b ON a.Id = b.Id) SELECT Id FROM c", 253)]
    [InlineData("WITH c AS (SELECT Id FROM customers UNION ALL SELECT x.Name FROM customers x INNER JOIN c ON x.Id = c.Id) SELECT Id FROM c", 240)]
    [InlineData("WITH c AS (SELECT Id, Name FROM customers UNION ALL SELECT Id FROM c) SELECT Id FROM c", 205)]
    [InlineData("WITH c AS (SELECT Id FROM customers UNION ALL SELECT DISTINCT Id FROM c) SELECT Id FROM c", 460)]
    [InlineData("WITH c AS (SELECT Id FROM customers UNION ALL SELECT TOP 1 Id FROM c) SELECT Id FROM c", 461)]
    [InlineData("WITH c AS (SELECT Id FROM customers UNION ALL SELECT c.Id FROM c LEFT JOIN orders o ON o.Id = c.Id) SELECT Id FROM c", 462)]
    [InlineData("WITH c AS (SELECT Id FROM customers UNION ALL SELECT Id FROM orders WHERE Id IN (SELECT Id FROM c)) SELECT Id FROM c", 465)]
    [InlineData("WITH c AS (SELECT Id FROM customers UNION ALL SELECT MAX(Id) FROM c) SELECT Id FROM c", 467)]
    [InlineData("WITH c AS (SELECT Id FROM customers UNION ALL SELECT Id + 1 FROM c) SELECT Id FROM c OPTION (MAXRECURSION 40000)", 310)]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task SqlClient_QueryEngine_RecursiveCte_Invalid_ReturnsSqlServerError(string commandText, int expectedErrorNumber)
    {
        await ExecuteQueryExpectingServerError(
            CreateQueryEngineOptions(),
            command => command.CommandText = commandText,
            expectedErrorNumber);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Insert_Values_CallsTheInsertHandler()
    {
        var products = CreateProducts();
        var recordsAffected = await ExecuteNonQuery(
            CreateWritableQueryEngineOptions(products),
            command =>
            {
                command.CommandText = """
                    INSERT INTO dbo.products (Id, Name, Price) VALUES (3, 'Webcam', 39.9), (4, @name, @price + 1)
                    """;
                _ = command.Parameters.Add(new SqlParameter("@name", SqlDbType.NVarChar, 50) { Value = "Cable" });
                _ = command.Parameters.Add(new SqlParameter("@price", SqlDbType.Decimal) { Value = 4m });
            });

        Assert.Equal(2, recordsAffected);
        Assert.Equal(["1 Keyboard 49.90 5", "2 Mouse 19.50 NULL", "3 Webcam 39.9 NULL", "4 Cable 5 NULL"], products.Select(FormatProduct));
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Insert_WithoutColumnList_UsesTheWritableColumnsInOrder()
    {
        var products = CreateProducts();
        var recordsAffected = await ExecuteNonQuery(
            CreateWritableQueryEngineOptions(products),
            command => command.CommandText = "INSERT INTO products VALUES (3, 'Pen', DEFAULT, 7); INSERT INTO products DEFAULT VALUES");

        Assert.Equal(2, recordsAffected);
        Assert.Equal(["1 Keyboard 49.90 5", "2 Mouse 19.50 NULL", "3 Pen 0 7", "0  0 NULL"], products.Select(FormatProduct));
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Insert_Select_InsertsTheRowsOfTheQuery()
    {
        var products = CreateProducts();
        await ExecuteQuery(
            CreateWritableQueryEngineOptions(products),
            command =>
            {
                command.CommandText = """
                    INSERT INTO products (Id, Name, Price) SELECT Id + 10, Name, Id FROM customers WHERE Id > 1;
                    SELECT Id, Name, Price FROM products ORDER BY Id
                    """;
            },
            """
            Id Name Price
            1 Keyboard 49.90
            2 Mouse 19.50
            12 Bob 2.00
            14 David 4.00
            """,
            expectedMaterializedQueries: null);
    }

    [Theory]
    [InlineData("INSERT INTO products (Id, Name) VALUES (3, NULL)", 515)]
    [InlineData("INSERT INTO products (Id, Price) VALUES (3, NULL)", 515)]
    [InlineData("INSERT INTO products (Id, Unknown) VALUES (3, 1)", 207)]
    [InlineData("INSERT INTO products (Id, Id) VALUES (3, 1)", 264)]
    [InlineData("INSERT INTO products (Id, Name) VALUES (3)", 109)]
    [InlineData("INSERT INTO products (Id) VALUES (3, 'x')", 110)]
    [InlineData("INSERT INTO products (Id) SELECT Id, Name FROM customers", 121)]
    [InlineData("INSERT INTO products (Id, Name) VALUES ('x', 'y')", 50004)]
    [InlineData("INSERT INTO products (Id, Name) OUTPUT inserted.Id VALUES (3, 'y')", 50004)]
    [InlineData("INSERT INTO customers (Id, Name) VALUES (3, 'x')", 50004)]
    [InlineData("UPDATE products SET Price = NULLIF(Id, 2)", 515)]
    [InlineData("UPDATE products SET Name = 'x', Name = 'y'", 264)]
    [InlineData("UPDATE products SET Total = 1", 207)]
    [InlineData("UPDATE products SET Price = Price / (Id - 2)", 8134)]
    [InlineData("UPDATE p SET Price = 1 FROM products p INNER JOIN customers c ON c.Id = p.Id", 50004)]
    [InlineData("UPDATE customers SET Name = 'x'", 50004)]
    [InlineData("DELETE FROM customers", 50004)]
    [InlineData("WITH c AS (SELECT Id FROM products) DELETE FROM c", 50004)]
    [InlineData("INSERT INTO products (Id, Name) VALUES (3, 'x'); SELECT Id FROM unknown_table", 50004)]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task SqlClient_QueryEngine_DataModification_Invalid_ReturnsErrorAndChangesNothing(string commandText, int expectedErrorNumber)
    {
        var products = CreateProducts();
        await ExecuteQueryExpectingServerError(
            CreateWritableQueryEngineOptions(products),
            command => command.CommandText = commandText,
            expectedErrorNumber);

        Assert.Equal(["1 Keyboard 49.90 5", "2 Mouse 19.50 NULL"], products.Select(FormatProduct));
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Update_AssignsTheNewValuesOfTheMatchingRows()
    {
        var products = CreateProducts();
        List<Product> updatedRows = [];
        var queryEngineOptions = CreateWritableQueryEngineOptions(products, updated: rows => updatedRows.AddRange(rows));
        var recordsAffected = await ExecuteNonQuery(
            queryEngineOptions,
            command => command.CommandText = "UPDATE products SET Price = Price * 2, Stock += 1, Name = UPPER(Name) WHERE Name LIKE 'K%'");

        Assert.Equal(1, recordsAffected);
        Assert.Equal(["1 KEYBOARD 99.80 6", "2 Mouse 19.50 NULL"], products.Select(FormatProduct));
        Assert.Same(products[0], Assert.Single(updatedRows));
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Update_SetExpressionsReadTheValuesBeforeTheStatement()
    {
        var products = CreateProducts();
        var recordsAffected = await ExecuteNonQuery(
            CreateWritableQueryEngineOptions(products),
            command => command.CommandText = "UPDATE p SET Stock = p.Id, Id = Stock FROM products AS p WHERE p.Id = 1");

        Assert.Equal(1, recordsAffected);
        Assert.Equal(["5 Keyboard 49.90 1", "2 Mouse 19.50 NULL"], products.Select(FormatProduct));
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Update_NullIfWithNullableColumn()
    {
        var products = CreateProducts();
        var recordsAffected = await ExecuteNonQuery(
            CreateWritableQueryEngineOptions(products),
            command => command.CommandText = "UPDATE products SET Price = NULLIF(Id, Stock)");

        Assert.Equal(2, recordsAffected);
        Assert.Equal(["1 Keyboard 1 5", "2 Mouse 2 NULL"], products.Select(FormatProduct));
    }

    [Theory]
    [InlineData("SELECT Id FROM products WHERE Id IN (Stock, 2)", "Id\n2")]
    [InlineData("SELECT Id FROM products WHERE Id NOT IN (Stock, 3)", "Id\n1")]
    [InlineData("SELECT Id FROM products WHERE Id IN (SELECT Stock - 3 FROM products)", "Id\n2")]
    [InlineData("SELECT Id FROM products WHERE Id NOT IN (SELECT Stock FROM products)", "Id")]
    [InlineData("SELECT Id FROM products WHERE Id NOT IN (SELECT Stock FROM products WHERE Stock IS NOT NULL)", "Id\n1\n2")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task SqlClient_QueryEngine_InList_WithNullableColumn(string commandText, string expected)
    {
        await ExecuteQuery(
            CreateWritableQueryEngineOptions(CreateProducts()),
            command => command.CommandText = commandText,
            expected,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Delete_RemovesTheMatchingRows()
    {
        var products = CreateProducts();
        await ExecuteQuery(
            CreateWritableQueryEngineOptions(products),
            command =>
            {
                command.CommandText = """
                    DELETE FROM products WHERE Price > @maxPrice;
                    SELECT Id, Name FROM products
                    """;
                _ = command.Parameters.Add(new SqlParameter("@maxPrice", SqlDbType.Decimal) { Value = 20m });
            },
            """
            Id Name
            2 Mouse
            """,
            expectedMaterializedQueries: """
                System.Collections.Generic.List`1[Product].Where(product => (product.Price > 20))
                System.Collections.Generic.List`1[Product].Select(product => new TdsProjection() {Id = product.Id, Name = product.Name})
                """);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_DeleteTop_RemovesTheGivenNumberOfRows()
    {
        var products = CreateProducts();
        var recordsAffected = await ExecuteNonQuery(
            CreateWritableQueryEngineOptions(products),
            command => command.CommandText = "DELETE TOP (1) products");

        Assert.Equal(1, recordsAffected);
        Assert.Single(products);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Delete_WithRecursiveCte_RemovesTheRowsOfTheExpression()
    {
        var products = CreateProducts();
        products.Add(new Product { Id = 3, Name = "Webcam", Price = 39.9m });
        var recordsAffected = await ExecuteNonQuery(
            CreateWritableQueryEngineOptions(products),
            command =>
            {
                command.CommandText = """
                    WITH ids (n) AS (SELECT Id FROM products WHERE Id = 2 UNION ALL SELECT n + 1 FROM ids WHERE n < 3)
                    DELETE FROM products WHERE Id IN (SELECT n FROM ids)
                    """;
            });

        Assert.Equal(2, recordsAffected);
        Assert.Equal(["1 Keyboard 49.90 5"], products.Select(FormatProduct));
    }

    [Fact]
    public async Task SqlClient_QueryEngine_DataModification_Statements_ReturnTheSumOfTheirCounts()
    {
        var products = CreateProducts();
        var recordsAffected = await ExecuteNonQuery(
            CreateWritableQueryEngineOptions(products),
            command =>
            {
                command.CommandText = """
                    INSERT INTO products (Id, Name) VALUES (3, 'Pen'), (4, 'Ink');
                    UPDATE products SET Stock = 0 WHERE Stock IS NULL;
                    SELECT Id FROM products;
                    DELETE FROM products WHERE Id = 1;
                    """;
            });

        Assert.Equal(6, recordsAffected);
        Assert.Equal(["2 Mouse 19.50 0", "3 Pen 0 0", "4 Ink 0 0"], products.Select(FormatProduct));
    }

    [Fact]
    public async Task SqlClient_QueryEngine_DataModification_SnapshotQueryRoot_LaterStatementsReadTheNewRows()
    {
        var products = CreateProducts();
        await ExecuteQuery(
            CreateWritableQueryEngineOptions(products, snapshot: true),
            command =>
            {
                command.CommandText = """
                    INSERT INTO products (Id, Name) VALUES (3, 'Pen'), (4, 'Ink');
                    DELETE FROM products WHERE Id = 3;
                    SELECT Id, Name FROM products ORDER BY Id
                    """;
            },
            """
            Id Name
            1 Keyboard
            2 Mouse
            4 Ink
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Insert_SelectWithUnionAndGroupBy_MatchesColumnsByPosition()
    {
        var products = CreateProducts();
        var recordsAffected = await ExecuteNonQuery(
            CreateWritableQueryEngineOptions(products),
            command =>
            {
                command.CommandText = """
                    INSERT INTO products (Id, Name) SELECT Id + 10, Name FROM customers WHERE Id = 1 UNION ALL SELECT Id + 20, Name FROM customers WHERE Id = 2;
                    INSERT INTO products (Id, Stock) SELECT MAX(Id), MAX(Amount) FROM orders GROUP BY Region;
                    """;
            });

        Assert.Equal(4, recordsAffected);
        Assert.Equal(["1 Keyboard 49.90 5", "2 Mouse 19.50 NULL", "11 Alice 0 NULL", "22 Bob 0 NULL", "2  0 20", "3  0 5"], products.Select(FormatProduct));
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Insert_OrderedSelect_KeepsTheSelectedNamesForOrderBy()
    {
        var products = CreateProducts();
        var recordsAffected = await ExecuteNonQuery(
            CreateWritableQueryEngineOptions(products),
            command =>
            {
                command.CommandText = """
                    INSERT INTO products (Id, Stock) SELECT TOP (1) MAX(Id) AS LastId, SUM(Amount) AS Total FROM orders GROUP BY Region ORDER BY Total DESC;
                    INSERT INTO products (Id, Name) SELECT Id + 10 AS NewId, Name FROM customers WHERE Id = 4 UNION ALL SELECT Id + 20 AS NewId, Name FROM customers WHERE Id = 4 ORDER BY NewId DESC;
                    INSERT INTO products (Id, Name) SELECT Id + 30, Name FROM customers WHERE Id = 1 ORDER BY Name;
                    INSERT INTO products (Name, Id) SELECT Name, Id + 40 FROM customers WHERE Id = 2;
                    INSERT INTO products (Id) SELECT Id + 50 AS A FROM customers WHERE Id = 1 UNION ALL SELECT Id + 60 AS B FROM customers WHERE Id = 1 ORDER BY A;
                    """;
            });

        Assert.Equal(7, recordsAffected);
        Assert.Equal(["1 Keyboard 49.90 5", "2 Mouse 19.50 NULL", "2  0 30", "24 David 0 NULL", "14 David 0 NULL", "31 Alice 0 NULL", "42 Bob 0 NULL", "51  0 NULL", "61  0 NULL"], products.Select(FormatProduct));
    }

    [Fact]
    public async Task SqlClient_QueryEngine_Insert_UnionOfStarAndColumns_RemovesDuplicateRows()
    {
        var products = CreateProducts();
        var recordsAffected = await ExecuteNonQuery(
            CreateWritableQueryEngineOptions(products),
            command => command.CommandText = "INSERT INTO products SELECT * FROM products UNION SELECT Id, Name, Price, Stock FROM products");

        Assert.Equal(2, recordsAffected);
        Assert.Equal(["1 Keyboard 49.90 5", "2 Mouse 19.50 NULL", "1 Keyboard 49.90 5", "2 Mouse 19.50 NULL"], products.Select(FormatProduct));
    }

    [Fact]
    public async Task SqlClient_QueryEngine_RecursiveCte_StarAnchorThenNamedAnchor_AreCombined()
    {
        await ExecuteQuery(
            CreateQueryEngineOptions(),
            command =>
            {
                command.CommandText = """
                    WITH c AS (
                        SELECT * FROM customers WHERE Id = 1
                        UNION
                        SELECT Id, Name FROM customers WHERE Id = 1
                        UNION ALL
                        SELECT Id + 1, Name FROM c WHERE Id < 2
                    )
                    SELECT Id, Name FROM c ORDER BY Id
                    """;
            },
            """
            Id Name
            1 Alice
            2 Alice
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_RecursiveCte_StarAnchorMembers_AreCombined()
    {
        await ExecuteQuery(
            CreateQueryEngineOptions(),
            command =>
            {
                command.CommandText = """
                    WITH c (n, label) AS (
                        SELECT * FROM customers WHERE Id = 1
                        UNION ALL
                        SELECT * FROM customers WHERE Id = 2
                        UNION ALL
                        SELECT n + 1, label FROM c WHERE n < 3
                    )
                    SELECT n, label FROM c ORDER BY n, label
                    """;
            },
            """
            n label
            1 Alice
            2 Alice
            2 Bob
            3 Alice
            3 Bob
            """,
            expectedMaterializedQueries: null);
    }

    [Fact]
    public async Task SqlClient_QueryEngine_RecursiveCte_AnchorMembersWithDifferentNames_MatchColumnsByPosition()
    {
        await ExecuteQuery(
            CreateQueryEngineOptions(),
            command =>
            {
                command.CommandText = """
                    WITH c (n) AS (
                        SELECT Id FROM customers WHERE Id = 1
                        UNION ALL
                        SELECT Id AS Other FROM customers WHERE Id = 2
                        UNION ALL
                        SELECT n + 1 FROM c WHERE n < 3
                    ),
                    d AS (
                        SELECT Id AS m FROM customers WHERE Id = 1
                        UNION ALL
                        SELECT Id + 1 FROM customers WHERE Id = 1
                        UNION ALL
                        SELECT m + 10 FROM d WHERE m < 10
                    )
                    SELECT n FROM c UNION ALL SELECT m AS n FROM d ORDER BY n
                    """;
            },
            """
            n
            1
            1
            2
            2
            2
            3
            3
            11
            12
            """,
            expectedMaterializedQueries: null);
    }

    [Theory]
    [InlineData(TdsQueryEngineResourceKind.QueryRootInsert, "INSERT INTO products (Id, Name) VALUES (3, 'x')", "INSERT")]
    [InlineData(TdsQueryEngineResourceKind.QueryRootUpdate, "UPDATE products SET Name = 'x'", "UPDATE")]
    [InlineData(TdsQueryEngineResourceKind.QueryRootDelete, "DELETE FROM products", "DELETE")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task SqlClient_QueryEngine_DataModification_Denied_ReturnsPermissionError(TdsQueryEngineResourceKind deniedResourceKind, string commandText, string permission)
    {
        var products = CreateProducts();
        var queryEngineOptions = CreateWritableQueryEngineOptions(products);
        queryEngineOptions.IsAuthorized = (context, resourceKind, resourceName) => resourceKind != deniedResourceKind;
        await ExecuteQueryExpectingServerError(
            queryEngineOptions,
            command => command.CommandText = commandText,
            expectedErrorNumber: 229,
            expectedMessageContains: $"The {permission} permission was denied on the object 'products'.");

        Assert.HasCount(2, products);
    }

    [Theory]
    [InlineData("UPDATE products SET Name = 'x' WHERE Name LIKE 'K%'")]
    [InlineData("UPDATE products SET Name = 'x' WHERE CAST(products.Name AS int) = 1")]
    [InlineData("UPDATE products SET Name = Name")]
    [InlineData("UPDATE products SET Stock = Price")]
    [InlineData("UPDATE products SET Price += 1")]
    [InlineData("UPDATE p SET Name = 'x' FROM products p WHERE p.Id = 1")]
    [InlineData("UPDATE products SET Name = 'x' WHERE EXISTS (SELECT 1 FROM customers WHERE customers.Id = products.Id)")]
    [InlineData("DELETE FROM products WHERE Id = 1")]
    [InlineData("DELETE FROM products WHERE Id = 1 OR 1 = 1")]
    [InlineData("DELETE FROM products WHERE 1 = (SELECT COUNT(*) FROM customers WHERE customers.Id = products.Id)")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task SqlClient_QueryEngine_DataModification_ReadsTheTarget_RequiresTheReadPermission(string commandText)
    {
        var products = CreateProducts();
        var queryEngineOptions = CreateWritableQueryEngineOptions(products);
        queryEngineOptions.IsAuthorized = (context, resourceKind, resourceName) => resourceKind != TdsQueryEngineResourceKind.QueryRoot || resourceName != "products";
        await ExecuteQueryExpectingServerError(
            queryEngineOptions,
            command => command.CommandText = commandText,
            expectedErrorNumber: 229,
            expectedMessageContains: "The SELECT permission was denied on the object 'products'.");

        Assert.HasCount(2, products);
    }

    [Theory]
    [InlineData("UPDATE products SET Name = 'x'")]
    [InlineData("UPDATE products SET Price = 1 + 1 WHERE 1 = 1")]
    [InlineData("INSERT INTO products (Id, Name) VALUES (3, 'x')")]
    [InlineData("DELETE FROM products")]
    public async Task QueryEngine_DataModification_DoesNotReadTheTarget_DoesNotRequireTheReadPermission(string commandText)
    {
        var queryEngineOptions = CreateWritableQueryEngineOptions(CreateProducts());
        queryEngineOptions.IsAuthorized = (context, resourceKind, resourceName) => resourceKind != TdsQueryEngineResourceKind.QueryRoot;
        var result = await ExecuteSqlBatchAsync(queryEngineOptions, commandText);
        Assert.Null(result.Error);
    }

    [Theory]
    [InlineData("SELECT Id FROM CUSTOMERS", "QueryRoot customers")]
    [InlineData("INSERT INTO PRODUCTS (Id, Name) VALUES (3, 'x')", "QueryRootInsert products")]
    [InlineData("UPDATE PRODUCTS SET Name = Name", "QueryRootUpdate products;QueryRoot products")]
    [InlineData("DELETE FROM Products WHERE Id = 1", "QueryRootDelete products;QueryRoot products")]
    public async Task QueryEngine_IsAuthorized_ReceivesTheRegisteredName(string commandText, string expectedResources)
    {
        var resources = new List<string>();
        var queryEngineOptions = CreateWritableQueryEngineOptions(CreateProducts());
        queryEngineOptions.IsAuthorized = (context, resourceKind, resourceName) =>
        {
            resources.Add($"{resourceKind} {resourceName}");
            return true;
        };
        var result = await ExecuteSqlBatchAsync(queryEngineOptions, commandText);
        Assert.Null(result.Error);
        Assert.Equal(expectedResources, string.Join(';', resources));
    }

    [Fact]
    public async Task QueryEngine_IsAuthorized_ReceivesTheRegisteredNameOfTheStoredProcedure()
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        queryEngineOptions.StoredProcedures.Add("Get_Customers", () => GetCustomers());
        queryEngineOptions.IsAuthorized = (context, resourceKind, resourceName) => resourceName != "Get_Customers";
        await ExecuteQueryExpectingServerError(
            queryEngineOptions,
            command =>
            {
                command.CommandType = CommandType.StoredProcedure;
                command.CommandText = "GET_CUSTOMERS";
            },
            expectedErrorNumber: 229,
            expectedMessageContains: "'Get_Customers'");
    }

    [Theory]
    [InlineData("SELECT CAST(Name AS int) AS X FROM customers")]
    [InlineData("SELECT Id FROM customers WHERE TAN(Name) = 0")]
    [InlineData("SELECT CAST(Name AS uniqueidentifier) AS X FROM customers")]
    public async Task QueryEngine_ConversionError_DoesNotContainTheValue(string commandText)
    {
        var result = await ExecuteSqlBatchAsync(CreateQueryEngineOptions(), commandText);
        Assert.NotNull(result.Error);
        Assert.Contains("Conversion failed", result.Error.Message);
        Assert.DoesNotContain("Alice", result.Error.Message);
    }

    [Theory]
    [InlineData("SELECT JSON_VALUE('{\"a\":1,\"a\":2}', '$.a') AS X FROM customers", "several members with the same name")]
    [InlineData("SELECT JSON_QUERY('{\"b\":{\"a\":1,\"a\":2}}', '$.b.a') AS X FROM customers", "several members with the same name")]
    [InlineData("SELECT JSON_PATH_EXISTS('{\"a\":1,\"a\":2}', '$.*') AS X FROM customers", "several members with the same name")]
    public async Task QueryEngine_JsonFunctions_DuplicateMemberNames_ReturnAnError(string commandText, string expectedMessage)
    {
        var result = await ExecuteSqlBatchAsync(CreateQueryEngineOptions(), commandText);
        Assert.Contains(expectedMessage, result.Error?.Message);
    }

    [Theory]
    [InlineData("JSON_VALUE")]
    [InlineData("JSON_QUERY")]
    [InlineData("JSON_PATH_EXISTS")]
    public async Task QueryEngine_JsonFunctions_PathThatSelectsTooManyNodes_ReturnsAnError(string functionName)
    {
        var json = string.Concat(Enumerable.Repeat("[", 60)) + "1,2,3" + string.Concat(Enumerable.Repeat("]", 60));
        var result = await ExecuteSqlBatchAsync(CreateQueryEngineOptions(), $"SELECT {functionName}('{json}', '$..*..*..*..*..*..*..*') AS X FROM customers");
        Assert.Contains("exceeded", result.Error?.Message);
    }

    [Theory]
    [InlineData("JSON_VALUE(Payload, '$[0]')")]
    [InlineData("JSON_QUERY(Payload, '$')")]
    [InlineData("JSON_PATH_EXISTS(Payload, '$[0]')")]
    [InlineData("JSON_VALUE_OR_EMPTY(Payload, '$[0]')")]
    [InlineData("JSON_VALUE_OR_EMPTY(JSON_VALUE_OR_EMPTY(Payload, '$[0]'), '$[0]')")]
    public async Task QueryEngine_JsonFunctions_AreCanceledWithTheQuery(string expression)
    {
        using var cancellationTokenSource = new CancellationTokenSource();
        var queryEngineOptions = CreateQueryEngineOptions();

        // An application can call a built-in function in its own mapping
        var jsonValue = queryEngineOptions.ScalarFunctions["JSON_VALUE"];
        queryEngineOptions.AddScalarFunction("JSON_VALUE_OR_EMPTY", arguments => System.Linq.Expressions.Expression.Coalesce(jsonValue(arguments), System.Linq.Expressions.Expression.Constant("")));

        // Ignores the token, so only the function can throw
        queryEngineOptions.MaterializeAsync = (query, _) => ValueTask.FromResult<IReadOnlyList<object?>>([.. query.Cast<object?>()]);
        queryEngineOptions.AddQueryRoot("canceled", context => Enumerable.Range(1, 1).Select(id =>
        {
            cancellationTokenSource.Cancel();
            return new JsonDocumentRow(id, "[1]");
        }).AsQueryable());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ExecuteSqlBatchAsync(queryEngineOptions, $"SELECT {expression} AS X FROM canceled", cancellationTokenSource.Token));
    }

    /// <summary>The rows are read by the query itself, and the materializer ignores the token, so only the query can throw.</summary>
    [Theory]
    [InlineData("SELECT Id FROM counted WHERE Id < 0")]
    [InlineData("SELECT TOP (1) Id FROM counted WHERE Id < 0 ORDER BY Id")]
    [InlineData("SELECT Name FROM counted GROUP BY Name HAVING COUNT(*) < 0")]
    [InlineData("SELECT c.Id FROM customers c WHERE EXISTS (SELECT 1 AS X FROM counted n WHERE n.Id < 0)")]
    [InlineData("SELECT c.Id FROM customers c WHERE NOT EXISTS (SELECT 1 AS X FROM counted n WHERE n.Id > 0 AND n.Name = c.Name)")]
    [InlineData("SELECT c.Id FROM customers c WHERE c.Id IN (SELECT n.Id FROM counted n WHERE n.Id < 0)")]
    [InlineData("SELECT d.Id FROM (SELECT Id FROM counted WHERE Id < 0) AS d")]
    [InlineData("WITH d AS (SELECT Id FROM counted WHERE Id < 0) SELECT Id FROM d")]
    [InlineData("SELECT Id FROM customers WHERE Id < 0 UNION SELECT Id FROM counted WHERE Id < 0")]
    [InlineData("SELECT a.Id FROM customers a INNER JOIN counted b ON a.Id = b.Id WHERE a.Id < 0")]
    [InlineData("UPDATE writable SET Name = 'x' WHERE Id < 0")]
    [InlineData("DELETE FROM writable WHERE Id < 0")]
    [InlineData("INSERT INTO writable (Id) SELECT Id FROM counted WHERE Id < 0")]
    [InlineData("INSERT INTO writable (Id) VALUES ((SELECT COUNT(*) FROM counted WHERE Id < 0))")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task QueryEngine_CanceledQueryThatReturnsNoRow_StopsReadingItsSources(string commandText)
    {
        using var cancellationTokenSource = new CancellationTokenSource();
        var count = 0;
        var queryEngineOptions = CreateQueryEngineOptions();
        queryEngineOptions.MaterializeAsync = (query, _) => ValueTask.FromResult<IReadOnlyList<object?>>([.. query.Cast<object?>()]);
        queryEngineOptions.AddQueryRoot("counted", context => GetRows().AsQueryable());
        queryEngineOptions.AddQueryRoot("writable", context => GetRows().AsQueryable(), new TdsQueryRootWriteHandlers<Product>
        {
            Insert = (context, rows, cancellationToken) => ValueTask.CompletedTask,
            Update = (context, rows, cancellationToken) => ValueTask.CompletedTask,
            Delete = (context, rows, cancellationToken) => ValueTask.CompletedTask,
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ExecuteSqlBatchAsync(queryEngineOptions, commandText, cancellationTokenSource.Token));
        Assert.Equal(10, count);

        IEnumerable<Product> GetRows()
        {
            for (var id = 1; id <= 1000; id++)
            {
                if (++count == 10)
                {
                    cancellationTokenSource.Cancel();
                }

                yield return new Product { Id = id, Name = "Name" };
            }
        }
    }

    /// <summary>All the keys are equal, so a join produces many rows without reading its sources again.</summary>
    [Theory]
    [InlineData("INNER JOIN")]
    [InlineData("LEFT JOIN")]
    [InlineData("RIGHT JOIN")]
#if NET11_0_OR_GREATER
    [InlineData("FULL JOIN")]
#endif
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task QueryEngine_CanceledJoinThatReturnsNoRow_StopsProducingRows(string join)
    {
        using var cancellationTokenSource = new CancellationTokenSource();
        var count = 0;
        var queryEngineOptions = CreateQueryEngineOptions();
        Func<string, bool> isSelected = _ =>
        {
            if (++count == 10)
            {
                cancellationTokenSource.Cancel();
            }

            return false;
        };
        queryEngineOptions.AddScalarFunction("IS_SELECTED", arguments => System.Linq.Expressions.Expression.Condition(
            System.Linq.Expressions.Expression.Invoke(System.Linq.Expressions.Expression.Constant(isSelected), arguments[0]),
            System.Linq.Expressions.Expression.Constant(1),
            System.Linq.Expressions.Expression.Constant(0)));
        queryEngineOptions.AddQueryRoot("rows", context => Enumerable.Range(1, 100).Select(id => new Customer(id, "Name")).ToArray().AsQueryable());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ExecuteSqlBatchAsync(queryEngineOptions, $"SELECT a.Id FROM [rows] a {join} [rows] b ON a.Name = b.Name WHERE IS_SELECTED(a.Name) = 1", cancellationTokenSource.Token));
        Assert.Equal(10, count);
    }

    [Theory]
    [InlineData("SELECT Payload.query('//b') AS X FROM canceled")]
    [InlineData("SELECT Payload.value('(//b)[1]', 'int') AS X FROM canceled")]
    [InlineData("SELECT Id FROM canceled WHERE Payload.exist('//*[count(//*) = -1]') = 1")]
    [InlineData("SELECT x.Id FROM canceled x CROSS APPLY x.Payload.nodes('//b') AS n(Item)")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task QueryEngine_XmlMethods_AreCanceledWithTheQuery(string commandText)
    {
        using var cancellationTokenSource = new CancellationTokenSource();
        var queryEngineOptions = CreateQueryEngineOptions();
        queryEngineOptions.MaterializeAsync = (query, _) => ValueTask.FromResult<IReadOnlyList<object?>>([.. query.Cast<object?>()]);

        // The source has another provider, so only the XML method can throw
        var source = Enumerable.Range(1, 1).Select(id =>
        {
            cancellationTokenSource.Cancel();
            return new XmlDocumentRow(id, "<a><b>1</b></a>");
        }).AsQueryable();
        queryEngineOptions.AddQueryRoot("canceled", context => new OtherProviderQueryable<XmlDocumentRow>(source, expression: null));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ExecuteSqlBatchAsync(queryEngineOptions, commandText, cancellationTokenSource.Token));
    }

    [Theory]
    [InlineData("<a><b><c/></b><d>1</d></a>", "/a", "<a><b><c /></b><d>1</d></a>")]
    [InlineData("<a>\n  <b> x </b>\n</a>", "/a", "<a>\n  <b> x </b>\n</a>")]
    [InlineData("<a><b>x\ny&#xD;z</b></a>", "/a", "<a><b>x\ny&#xD;z</b></a>")]
    [InlineData("<a><b c=\"1\">x</b></a>", "//@c", "c=\"1\"")]
    [InlineData("<p:a xmlns:p=\"urn:p\"><p:b/></p:a>", "/*/*", "<p:b xmlns:p=\"urn:p\" />")]
    [InlineData("<a><b/><!--c--><?d e?>f</a>", "/a/node()", "<b /><!--c--><?d e?>f")]
    [InlineData("<a><b><c/></b><b><c/></b></a>", "/a/b", "<b><c /></b><b><c /></b>")]
    [InlineData("<a>1<![CDATA[<2>]]>3<b/><![CDATA[4]]></a>", "/a", "<a>1&lt;2&gt;3<b />4</a>")]
    [InlineData("<a>1<![CDATA[<2>]]>3<b/><![CDATA[4]]></a>", "/a/text()", "1&lt;2&gt;34")]
    [InlineData("<p:a xmlns:p=\"urn:p\" xmlns=\"urn:d\"><b><p:c p:d=\"1\"/></b></p:a>", "/*/*", "<b xmlns=\"urn:d\"><p:c p:d=\"1\" xmlns:p=\"urn:p\" /></b>")]
    public async Task QueryEngine_XmlMethods_KeepTheWhitespaceOfTheDocument(string xml, string path, string expected)
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        queryEngineOptions.AddQueryRoot("documents", context => new[] { new XmlDocumentRow(1, xml) }.AsQueryable());

        var query = await ExecuteSqlBatchAsync(queryEngineOptions, $"SELECT Payload.query('{path}') AS X FROM documents");
        Assert.Null(query.Error);
        Assert.Equal<object?>(expected, Assert.Single(Assert.Single(query.ResultSets).Rows)[0]);

        var nodes = await ExecuteSqlBatchAsync(queryEngineOptions, $"SELECT n.Item AS X FROM documents d CROSS APPLY d.Payload.nodes('{path}') AS n(Item)");
        Assert.Null(nodes.Error);
        Assert.Equal<object?>(expected, string.Concat(Assert.Single(nodes.ResultSets).Rows.Select(row => row[0])));

        var value = await ExecuteSqlBatchAsync(queryEngineOptions, $"SELECT Payload.value('({path})[1]', 'xml') AS X FROM documents");
        Assert.Null(value.Error);
        Assert.StartsWith((string)Assert.Single(Assert.Single(value.ResultSets).Rows)[0]!, expected);
    }

    [Fact]
    public async Task QueryEngine_XmlMethods_NestedDocument_ReturnsATextOfTheSizeOfTheDocument()
    {
        const int Depth = 2000;
        var queryEngineOptions = CreateQueryEngineOptions();
        var xml = string.Concat(Enumerable.Repeat("<a>", Depth)) + "<b />" + string.Concat(Enumerable.Repeat("</a>", Depth));
        queryEngineOptions.AddQueryRoot("documents", context => new[] { new XmlDocumentRow(1, xml) }.AsQueryable());

        var result = await ExecuteSqlBatchAsync(queryEngineOptions, "SELECT Payload.query('/a') AS X FROM documents");
        Assert.Equal<object?>(xml, Assert.Single(Assert.Single(result.ResultSets).Rows)[0]);
    }

    [Theory]
    [InlineData("<xmlns:a />")]
    [InlineData("<a><xmlns:b>text</xmlns:b></a>")]
    public async Task QueryEngine_XmlMethods_ReservedPrefix_IsAnError(string xml)
    {
        var queryEngineOptions = CreateQueryEngineOptions();
        queryEngineOptions.AddQueryRoot("documents", context => new[] { new XmlDocumentRow(1, xml) }.AsQueryable());

        var result = await ExecuteSqlBatchAsync(queryEngineOptions, "SELECT Payload.query('/*') AS X FROM documents");
        Assert.Contains("The XML value could not be parsed", result.Error?.Message);
    }

    [Theory]
    [InlineData("SELECT Payload.query('//a') AS X FROM documents")]
    [InlineData("SELECT d.Id FROM documents d CROSS APPLY d.Payload.nodes('//a') AS n(Item)")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task QueryEngine_XmlMethods_LimitTheSizeOfTheSelectedNodes(string commandText)
    {
        // A node contains its descendants, so the size of the selected nodes is the square of the size of the document
        const int Depth = 7000;
        var queryEngineOptions = CreateQueryEngineOptions();
        var xml = string.Concat(Enumerable.Repeat("<a>", Depth)) + string.Concat(Enumerable.Repeat("</a>", Depth));
        queryEngineOptions.AddQueryRoot("documents", context => new[] { new XmlDocumentRow(1, xml) }.AsQueryable());

        var result = await ExecuteSqlBatchAsync(queryEngineOptions, commandText);
        Assert.Contains("The nodes selected by the XML methods are too large", result.Error?.Message);
    }

    [Theory]
    [InlineData("SELECT UPPER(COUNTED(Name)) AS X FROM customers WHERE Id = 1", 1)]
    [InlineData("SELECT LEN(UPPER(LTRIM(REPLACE(COUNTED(Name), 'l', 'x')))) AS X FROM customers WHERE Id = 1", 1)]
    [InlineData("SELECT ISNULL(NULLIF(COUNTED(Name), 'x'), 'y') AS X FROM customers WHERE Id = 1", 1)]
    [InlineData("SELECT IIF(Id = 1, UPPER(COUNTED(Name)), LOWER(COUNTED(Name))) AS X FROM customers WHERE Id = 1", 1)]
    [InlineData("SELECT Id AS X FROM customers WHERE Id = 1 AND (LEN(COUNTED(Name)) = 5 OR LEN(COUNTED(Name)) = 6)", 1)]
    [InlineData("SELECT Id AS X FROM customers WHERE Id = 1 AND (LEN(COUNTED(Name)) = 6 OR LEN(COUNTED(Name)) = 5)", 2)]
    [InlineData("SELECT Id AS X FROM customers WHERE Id = 0 AND UPPER(COUNTED(Name)) = 'x'", 0)]
    [InlineData("UPDATE products SET Name = UPPER(LTRIM(COUNTED(Name))) WHERE Id = 1", 1)]
    [InlineData("INSERT INTO products (Id, Name) VALUES (3, UPPER(LTRIM(COUNTED('x'))))", 1)]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task QueryEngine_EvaluatesTheArgumentsOfAFunctionOnce(string commandText, int expectedCallCount)
    {
        var callCount = 0;
        var queryEngineOptions = CreateWritableQueryEngineOptions(CreateProducts());
        Func<string?, string?> counted = value =>
        {
            callCount++;
            return value;
        };
        queryEngineOptions.AddScalarFunction("COUNTED", arguments => Expression.Invoke(Expression.Constant(counted), arguments[0]));

        var result = await ExecuteSqlBatchAsync(queryEngineOptions, commandText);
        Assert.Null(result.Error);
        Assert.Equal(expectedCallCount, callCount);
    }

    [Theory]
    [InlineData("UPPER(", "Name", ")", "ALICE", "BOB")]
    [InlineData("LTRIM(", "Name", ")", "Alice", "Bob")]
    [InlineData("REPLACE(", "Name", ", 'zz', 'y')", "Alice", "Bob")]
    [InlineData("NULLIF(", "Name", ", 'Bob')", "Alice", null)]
    [InlineData("ISNULL(", "Name", ", 'x')", "Alice", "Bob")]
    [InlineData("COALESCE(", "Name", ", 'x')", "Alice", "Bob")]
    [InlineData("CAST(", "Name", " AS nvarchar(100))", "Alice", "Bob")]
    [InlineData("IIF(Id = 1, ", "Name", ", 'other')", "Alice", "other")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task QueryEngine_NestedFunctions_AreEvaluatedInLinearTime(string prefix, string value, string suffix, string expectedAlice, string? expectedBob)
    {
        // Evaluating the argument twice at each level would never end
        const int Depth = 200;
        var expression = string.Concat(Enumerable.Repeat(prefix, Depth)) + value + string.Concat(Enumerable.Repeat(suffix, Depth));
        var result = await ExecuteSqlBatchAsync(CreateQueryEngineOptions(), $"SELECT {expression} AS X FROM nullable_customers ORDER BY Id");
        Assert.Null(result.Error);
        Assert.Equal<object?>([expectedAlice, expectedBob], Assert.Single(result.ResultSets).Rows.Take(2).Select(row => row[0]));
    }

    [Theory]
    [InlineData("SELECT ", "UPPER(", "Name", ")", " AS X FROM customers")]
    [InlineData("SELECT ", "", "Id", " + 1", " AS X FROM customers")]
    [InlineData("SELECT ", "", "Id", " - 1", " AS X FROM customers")]
    [InlineData("SELECT ", "-(", "Id", ")", " AS X FROM customers")]
    [InlineData("SELECT ", "IIF(Id = 1, ", "Id", ", 0)", " AS X FROM customers")]
    [InlineData("SELECT Id FROM customers WHERE ", "NOT (Id = 2 OR ", "Id = 1", ")", "")]
    [InlineData("SELECT Id FROM customers WHERE ", "(Id = 1 AND (Id = 1 OR ", "Id = 1", "))", "")]
    [InlineData("", "", "SELECT Id FROM customers", " UNION ALL SELECT Id FROM customers", "")]
    [InlineData("SELECT Id FROM ", "(SELECT Id FROM ", "customers", ") AS t", "")]
    [InlineData("SELECT Id FROM customers WHERE ", "Id IN (SELECT Id FROM customers WHERE ", "Id = 1", ")", "")]
    [InlineData("UPDATE products SET Name = ", "UPPER(", "Name", ")", "")]
    [InlineData("INSERT INTO products (Id, Name) VALUES (3, ", "UPPER(", "'x'", ")", ")")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task QueryEngine_StatementNestedTooDeeply_ReturnsAnError(string start, string prefix, string value, string suffix, string end)
    {
        const int Depth = 6000;
        var commandText = start + string.Concat(Enumerable.Repeat(prefix, Depth)) + value + string.Concat(Enumerable.Repeat(suffix, Depth)) + end;
        var result = await ExecuteSqlBatchAsync(CreateWritableQueryEngineOptions(CreateProducts()), commandText);
        Assert.Equal(191, result.Error?.Number);
        Assert.Empty(result.ResultSets);
    }

    [Fact]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task QueryEngine_CommonTableExpressionsThatDoubleTheQuery_ReturnAnError()
    {
        var commandText = new StringBuilder("WITH c0 AS (SELECT Id FROM customers)");
        for (var i = 1; i <= 40; i++)
        {
            commandText.Append(CultureInfo.InvariantCulture, $", c{i} AS (SELECT Id FROM c{i - 1} UNION SELECT Id FROM c{i - 1})");
        }

        commandText.Append(" SELECT Id FROM c40");
        var result = await ExecuteSqlBatchAsync(CreateQueryEngineOptions(), commandText.ToString());
        Assert.Equal(191, result.Error?.Number);
    }

    [Theory]
    [InlineData("OR", 5000, 2)]
    [InlineData("AND", 5000, 0)]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task QueryEngine_LongConditions_AreEvaluated(string logicalOperator, int count, int expectedRowCount)
    {
        var conditions = Enumerable.Range(0, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"Id = {(i < count - 2 ? -1 : i - count + 3)}"));
        var result = await ExecuteSqlBatchAsync(CreateQueryEngineOptions(), $"SELECT Id FROM customers WHERE {string.Join($" {logicalOperator} ", conditions)}");
        Assert.Null(result.Error);
        Assert.HasCount(expectedRowCount, Assert.Single(result.ResultSets).Rows);
    }

    [Theory]
    [InlineData(200, null)]
    [InlineData(300, 106)]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task QueryEngine_LimitsTheNumberOfJoinedTables(int count, int? expectedErrorNumber)
    {
        var joins = string.Concat(Enumerable.Range(1, count - 1).Select(i => string.Create(CultureInfo.InvariantCulture, $" JOIN customers t{i} ON t{i}.Id = t0.Id")));
        var result = await ExecuteSqlBatchAsync(CreateQueryEngineOptions(), $"SELECT t0.Id FROM customers t0{joins} WHERE t0.Id = 1");
        Assert.Equal(expectedErrorNumber, result.Error?.Number);
    }

    [Fact]
    public async Task QueryEngine_OtherQueryProvider_ReceivesTheSameExpression()
    {
        // The other providers translate the shapes that the engine generates, and not blocks and variables
        var queries = new List<string>();
        var queryEngineOptions = new TdsQueryEngineOptions();
        queryEngineOptions.AddQueryRoot("customers", context => new OtherProviderQueryable<Customer>(GetCustomers().AsQueryable(), expression: null));
        queryEngineOptions.MaterializeAsync = (query, _) =>
        {
            queries.Add(query.Expression.ToString());
            return ValueTask.FromResult<IReadOnlyList<object?>>([.. query.Cast<object?>()]);
        };

        var result = await ExecuteSqlBatchAsync(queryEngineOptions, "SELECT LEN(UPPER(LOWER(Name))) AS X FROM customers WHERE Id = 1");
        Assert.Null(result.Error);
        Assert.Equal<object?>(5, Assert.Single(Assert.Single(result.ResultSets).Rows)[0]);
        var query = Assert.Single(queries);
        Assert.DoesNotContain("var value", query);
        Assert.Contains("null, customer2.Name.ToLowerInvariant()).ToUpperInvariant()", query);
    }

    [Theory]
    [InlineData("CAST(1.9 AS int)", "1")]
    [InlineData("CAST(-1.9 AS int)", "-1")]
    [InlineData("CAST(CAST(2.5 AS float) AS bigint)", "2")]
    [InlineData("CAST('' AS int)", "0")]
    [InlineData("CAST(' 12 ' AS int)", "12")]
    [InlineData("CAST('0' AS bit)", "False")]
    [InlineData("CAST('-1' AS bit)", "True")]
    [InlineData("CAST('true' AS bit)", "True")]
    [InlineData("CAST('abcdef' AS varchar(3))", "abc")]
    [InlineData("CAST('abcdef' AS nvarchar(3)) + '|'", "abc|")]
    [InlineData("CAST('ab' AS char(4)) + '|'", "ab  |")]
    [InlineData("CAST('abcdef' AS nchar(4)) + '|'", "abcd|")]
    [InlineData("LEN(CAST(REPLACE('0123456789', '5', '55555555555555555555555555') AS varchar))", "30")]
    [InlineData("LEN(CAST(REPLACE('0123456789', '5', '55555555555555555555555555') AS varchar(max)))", "35")]
    [InlineData("CONVERT(varchar(2), 'abc')", "ab")]
    [InlineData("CAST(12345 AS varchar(3))", "*")]
    [InlineData("CAST(12345 AS varchar(5))", "12345")]
    [InlineData("CAST(123.456 AS decimal(5,2))", "123.46")]
    [InlineData("CAST(-123.455 AS decimal(5,2))", "-123.46")]
    [InlineData("CAST(1.5 AS decimal)", "2")]
    [InlineData("CAST('12.3' AS decimal(5,2))", "12.30")]
    [InlineData("CAST(1.23456 AS money)", "1.2346")]
    [InlineData("TRY_CAST(12345 AS decimal(4,0))", "NULL")]
    [InlineData("TRY_CAST('x' AS int)", "NULL")]
    [InlineData("CAST(NULL AS int)", "NULL")]
    [InlineData("CAST(NULL AS varchar(10))", "NULL")]
    [InlineData("CAST(NULL AS xml)", "NULL")]
    [InlineData("YEAR(CAST('20240229' AS date))", "2024")]
    [InlineData("DATEDIFF(millisecond, '2024-01-01', CAST('2024-01-01 00:00:00.1264' AS datetime2(3)))", "126")]
    [InlineData("DATEDIFF(minute, '2024-01-01 10:00', CAST('2024-01-01 10:00:31' AS smalldatetime))", "1")]
    [InlineData("DATEDIFF(day, '2024-01-01 23:59', '2024-01-02 00:01')", "1")]
    [InlineData("DATEDIFF(day, '2024-01-02 00:01', '2024-01-01 23:59')", "-1")]
    [InlineData("DATEDIFF(day, '2024-01-01 00:01', '2024-01-01 23:59')", "0")]
    [InlineData("DATEDIFF(hour, '2024-01-01 10:59', '2024-01-01 11:01')", "1")]
    [InlineData("DATEDIFF(minute, '2024-01-01 10:00:59', '2024-01-01 10:01:00')", "1")]
    [InlineData("DATEDIFF(second, '2024-01-01 10:00:00.9', '2024-01-01 10:00:01.1')", "1")]
    [InlineData("DATEDIFF(week, '2024-01-06', '2024-01-07')", "1")]
    [InlineData("DATEDIFF(week, '2024-01-07', '2024-01-13')", "0")]
    [InlineData("DATEDIFF(quarter, '2024-03-31', '2024-04-01')", "1")]
    [InlineData("DATEDIFF(quarter, '2024-01-01', '2024-03-31')", "0")]
    [InlineData("DATEDIFF(year, '2023-12-31', '2024-01-01')", "1")]
    [InlineData("DATEDIFF(day, '2024-01-31', DATEADD(month, 1.9, '2024-01-31'))", "29")]
    [InlineData("LEN('ab  ')", "2")]
    [InlineData("LEN('  ')", "0")]
    [InlineData("LEN(' a')", "2")]
    [InlineData("LEN(TRIM('\t a '))", "3")]
    [InlineData("LEN(LTRIM(' \t'))", "1")]
    [InlineData("LEN(RTRIM('a\t '))", "2")]
    [InlineData("ISJSON('1')", "0")]
    [InlineData("ISJSON('[]')", "1")]
    [InlineData("ISJSON('{}')", "1")]
    [InlineData("SUBSTRING('abc', 0, 1)", "")]
    [InlineData("SUBSTRING('abc', 0, 2)", "a")]
    [InlineData("SUBSTRING('abc', -1, 3)", "a")]
    [InlineData("SUBSTRING('abc', -5, 3)", "")]
    [InlineData("SUBSTRING('abc', 2, 2147483647)", "bc")]
    [InlineData("SUBSTRING('abc', -2147483647, 2147483647)", "")]
    [InlineData("SUBSTRING('abc', 4, 1)", "")]
    [InlineData("SUBSTRING('abc', 2, 0)", "")]
    [InlineData("CHOOSE(1.9, 'a', 'b')", "a")]
    [InlineData("CHOOSE(3, 'a', 'b')", "NULL")]
    [InlineData("CHOOSE(NULL, 'a', 'b')", "NULL")]
    [InlineData("CHOOSE(2, 1, 2.5)", "2.5")]
    [InlineData("CHOOSE(2, 'a', NULL)", "NULL")]
    [InlineData("LOG(8, 2)", "3")]
    [InlineData("ROUND(2.9, 0, 1)", "2")]
    [InlineData("ROUND(-2.9, 0, 1)", "-2")]
    [InlineData("ROUND(19.99, -1, 1)", "10")]
    [InlineData("ROUND(2.5, 0, 0)", "3")]
    [InlineData("IIF(1 = 1, 4, NULL)", "4")]
    [InlineData("IIF(1 = 2, 4, NULL)", "NULL")]
    [InlineData("IIF(1 = 1, NULL, 4)", "NULL")]
    [InlineData("IIF(1 = 2, NULL, 4)", "4")]
    [InlineData("IIF(1 = 2, 1, 2.5)", "2.5")]
    [InlineData("COALESCE(NULL, 2)", "2")]
    [InlineData("'a' + NULL", "NULL")]
    [InlineData("'a' || NULL || 'b'", "NULL")]
    [InlineData("CONCAT('a', NULL, 'b')", "ab")]
    [InlineData("1 + NULL", "NULL")]
    [InlineData("NULL * NULL", "NULL")]
    [InlineData("-NULL", "NULL")]
    [InlineData("ABS(NULL)", "NULL")]
    [InlineData("ABS(CAST(5 AS tinyint))", "5")]
    [InlineData("SQRT(NULL)", "NULL")]
    [InlineData("POWER(NULL, 2)", "NULL")]
    [InlineData("POWER(2, NULL)", "NULL")]
    [InlineData("ROUND(NULL, 2)", "NULL")]
    [InlineData("LEFT('abc', NULL)", "NULL")]
    [InlineData("RIGHT('abc', NULL)", "NULL")]
    [InlineData("SUBSTRING('abc', NULL, 1)", "NULL")]
    [InlineData("SUBSTRING('abc', 1, NULL)", "NULL")]
    [InlineData("STUFF('abc', NULL, 1, 'x')", "NULL")]
    [InlineData("YEAR(NULL)", "NULL")]
    [InlineData("EOMONTH(NULL)", "NULL")]
    [InlineData("-CAST(5 AS tinyint)", "-5")]
    [InlineData("- -CAST(5 AS tinyint)", "5")]
    [InlineData("CAST(200 AS tinyint) + CAST(100 AS tinyint)", "300")]
    [InlineData("DATEDIFF(hour, '10:59', '11:01')", "1")]
    [InlineData("CAST(2.7 AS int)", "2")]
    [InlineData("1 + '1'", "11")]
    [InlineData("LEN('a  ')", "1")]
    [InlineData("ROUND(2.7, 0, 1)", "2")]
    [InlineData("CAST(1.005 AS decimal(3, 2))", "1.01")]
    [InlineData("CAST('abc' AS char(5)) + '|'", "abc  |")]
    [InlineData("2147483647 + 2147483648", "4294967295")]
    [InlineData("CAST(2147483647 AS bigint) + 1", "2147483648")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task QueryEngine_ScalarExpression_ReturnsTheValueOfSqlServer(string expression, string expected)
    {
        var result = await ExecuteSqlBatchAsync(CreateQueryEngineOptions(), $"SELECT {expression} AS X FROM customers WHERE Id = 1");
        Assert.Null(result.Error);
        Assert.Equal(expected, FormatValue(Assert.Single(Assert.Single(result.ResultSets).Rows)[0]));
    }

    [Theory]
    [InlineData("2147483647 + 1", 8115)]
    [InlineData("-2147483647 - 2", 8115)]
    [InlineData("65536 * 65536", 8115)]
    [InlineData("CAST(9223372036854775807 AS bigint) + 1", 8115)]
    [InlineData("-CAST('-2147483648' AS int)", 8115)]
    [InlineData("ABS(CAST('-2147483648' AS int))", 8115)]
    [InlineData("Id + 2147483647", 8115)]
    [InlineData("DATEDIFF(second, '1900-01-01', '2024-01-01')", 535)]
    [InlineData("DATEDIFF(millisecond, '2024-01-01', '2025-01-01')", 535)]
    [InlineData("DATEADD(quarter, 1431655766, '2024-01-01')", 517)]
    [InlineData("EOMONTH('9999-12-01', 1)", 517)]
    [InlineData("CAST(12345 AS decimal(4,0))", 8115)]
    [InlineData("CAST(12345 AS nvarchar(3))", 8115)]
    [InlineData("CAST(1234.5 AS varchar(3))", 8115)]
    [InlineData("CAST('' AS decimal(5,2))", 50004)]
    [InlineData("CAST('a' AS varchar(0))", 50004)]
    [InlineData("CAST('a' AS nvarchar(4001))", 50004)]
    [InlineData("CAST(1 AS decimal(39,0))", 50004)]
    [InlineData("CAST(1 AS decimal(5,6))", 50004)]
    [InlineData("CAST('2024-01-01' AS datetime2(8))", 50004)]
    [InlineData("SUBSTRING('abc', 1, -1)", 537)]
    [InlineData("LEFT('abc', -1)", 537)]
    [InlineData("RIGHT('abc', -1)", 536)]
    [InlineData("SQRT(-1)", 3623)]
    [InlineData("LOG(0)", 3623)]
    [InlineData("LOG(-1)", 3623)]
    [InlineData("ACOS(2)", 3623)]
    [InlineData("EXP(1000)", 8115)]
    [InlineData("CAST(1 AS float) / 0", 8134)]
    [InlineData("CAST(1 AS float) / CAST(0 AS real)", 8134)]
    [InlineData("CAST(1e308 AS float) * 10", 8115)]
    [InlineData("CAST(1e38 AS real) * CAST(10 AS real)", 8115)]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task QueryEngine_ScalarExpression_ReturnsTheErrorOfSqlServer(string expression, int expectedErrorNumber)
    {
        var result = await ExecuteSqlBatchAsync(CreateQueryEngineOptions(), $"SELECT {expression} AS X FROM customers WHERE Id = 1");
        Assert.Equal<object?>((uint)expectedErrorNumber, result.Error?.Number);
        Assert.Empty(result.ResultSets);
    }

    [Theory]
    [InlineData("Score + 1", "101 6 NULL")]
    [InlineData("IIF(Id > 100, 4, Score)", "100 5 NULL")]
    [InlineData("IIF(Score > 10, Score, 0)", "100 0 0")]
    [InlineData("CAST(Score AS bigint)", "100 5 NULL")]
    [InlineData("Name + 'z'", "Alicez Bobz NULL")]
    [InlineData("Name || 'z' || Score", "Alicez100 Bobz5 NULL")]
    [InlineData("CONCAT(Name, 'z', Score)", "Alicez100 Bobz5 z")]
    [InlineData("ABS(Score)", "100 5 NULL")]
    [InlineData("ROUND(Score, 0)", "100 5 NULL")]
    [InlineData("POWER(Score, 1)", "100 5 NULL")]
    [InlineData("SQRT(Score * Score)", "100 5 NULL")]
    [InlineData("CEILING(Score)", "100 5 NULL")]
    [InlineData("CHOOSE(Score - 4, 'a', 'b')", "NULL a NULL")]
    [InlineData("STUFF('abcdef', Score, 1, 'x')", "NULL abcdxf NULL")]
    [InlineData("LEFT('abcdef', Score)", "abcdef abcde NULL")]
    [InlineData("RIGHT('abcdef', Score)", "abcdef bcdef NULL")]
    [InlineData("SUBSTRING('abcdef', Score, 1)", " e NULL")]
    [InlineData("SUBSTRING('abcdef', 1, Score)", "abcdef abcde NULL")]
    [InlineData("YEAR(DATEADD(day, Score, '2024-01-01'))", "2024 2024 NULL")]
    [InlineData("MONTH(EOMONTH('2024-01-01', Score))", "5 6 NULL")]
    [InlineData("(SELECT SUM(n.Score) FROM nullable_customers n WHERE n.Id = o.Id)", "100 5 NULL")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task QueryEngine_ScalarExpression_OnANullableColumn_ReturnsNullForTheNullRows(string expression, string expected)
    {
        var result = await ExecuteSqlBatchAsync(CreateQueryEngineOptions(), $"SELECT {expression} AS X FROM nullable_customers o ORDER BY Id");
        Assert.Null(result.Error);
        Assert.Equal(expected, string.Join(' ', Assert.Single(result.ResultSets).Rows.Select(row => FormatValue(row[0]))));
    }

    [Theory]
    [InlineData("IIF(Id > 100, 4, Score) IS NULL", "3")]
    [InlineData("Score NOT IN (SELECT Id FROM customers WHERE Id > 100)", "1 2 3")]
    [InlineData("NOT (Score IN (SELECT Id FROM customers WHERE Id > 100))", "1 2 3")]
    [InlineData("Score NOT IN (SELECT Id FROM customers)", "1 2")]
    [InlineData("Score IN (SELECT Id FROM customers WHERE Id > 100)", "")]
    [InlineData("Score NOT IN (SELECT Score FROM nullable_customers WHERE Score IS NULL)", "")]
    [InlineData("Score NOT IN (SELECT Score FROM nullable_customers WHERE Score = 5)", "1")]
    [InlineData("Id NOT IN (2, NULL)", "")]
    [InlineData("Id IN (2, NULL)", "2")]
    [InlineData("Id NOT IN (2)", "1 3")]
    [InlineData("Id = NULL", "")]
    [InlineData("Id <> NULL", "")]
    [InlineData("Score NOT LIKE '5%'", "1")]
    [InlineData("Id = 2.7", "")]
    [InlineData("Id < 2.7", "1 2")]
    [InlineData("2.7 > Id", "1 2")]
    [InlineData("Id IN (1, 2.7)", "1")]
    [InlineData("Id = 3000000000", "")]
    [InlineData("Id < 3000000000", "1 2 3")]
    [InlineData("Id = CAST(4294967298 AS bigint)", "")]
    [InlineData("CAST(4294967298 AS bigint) = Id", "")]
    [InlineData("Id < Id + 3000000000", "1 2 3")]
    [InlineData("Id IN (SELECT Id + 4294967296 FROM customers)", "")]
    [InlineData("NULLIF(Id, 2.7) = Id", "1 2 3")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task QueryEngine_Predicate_SelectsTheRowsOfSqlServer(string predicate, string expected)
    {
        var result = await ExecuteSqlBatchAsync(CreateQueryEngineOptions(), $"SELECT Id FROM nullable_customers WHERE {predicate} ORDER BY Id");
        Assert.Null(result.Error);
        Assert.Equal(expected, string.Join(' ', Assert.Single(result.ResultSets).Rows.Select(row => FormatValue(row[0]))));
    }

    [Theory]
    [InlineData("SELECT Name, SUM(Score) AS X FROM nullable_customers GROUP BY Name", "Alice 100,Bob 5,NULL NULL")]
    [InlineData("SELECT Name FROM nullable_customers GROUP BY Name HAVING SUM(Score) IS NULL", "NULL")]
    [InlineData("SELECT a.Name AS A, b.Name AS B, COUNT(*) AS C FROM customers a JOIN employees b ON a.Id = b.Id GROUP BY a.Name, b.Name", "Alice Alice 1,Bob Bob 1,David Dave 1")]
    [InlineData("SELECT b.Name AS B FROM customers a JOIN employees b ON a.Id = b.Id GROUP BY a.Name, b.Name HAVING a.Name = 'David'", "Dave")]
    [InlineData("SELECT b.Name AS B FROM customers a JOIN employees b ON a.Id = b.Id GROUP BY b.Name", "Alice,Bob,Dave")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task QueryEngine_GroupBy_ReturnsTheValuesOfSqlServer(string commandText, string expected)
    {
        var result = await ExecuteSqlBatchAsync(CreateQueryEngineOptions(), commandText);
        Assert.Null(result.Error);
        Assert.Equal(expected, string.Join(',', Assert.Single(result.ResultSets).Rows.Select(row => string.Join(' ', row.Select(FormatValue)))));
    }

    [Theory]
    [InlineData("SELECT b.Name AS B FROM customers a JOIN employees b ON a.Id = b.Id GROUP BY a.Name", "must appear in GROUP BY")]
    [InlineData("SELECT Name FROM customers a JOIN employees b ON a.Id = b.Id GROUP BY a.Name, b.Name", "Ambiguous")]
    [InlineData("SELECT Name FROM customers a GROUP BY a.Name, Name", "Duplicate GROUP BY column")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task QueryEngine_GroupBy_InvalidColumn_ReturnsAnError(string commandText, string expectedMessage)
    {
        var result = await ExecuteSqlBatchAsync(CreateQueryEngineOptions(), commandText);
        Assert.Contains(expectedMessage, result.Error?.Message);
    }

    [Theory]
    [InlineData("UPDATE products SET Stock += 2147483647")]
    [InlineData("UPDATE products SET Stock = Stock * 1000000000")]
    [InlineData("DELETE FROM products WHERE Stock + 2147483647 < 0")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task QueryEngine_DataModification_IntegerOverflow_ReturnsAnErrorAndChangesNothing(string commandText)
    {
        var products = CreateProducts();
        var result = await ExecuteSqlBatchAsync(CreateWritableQueryEngineOptions(products), commandText);
        Assert.Equal<object?>(8115u, result.Error?.Number);
        Assert.Equal(["1 Keyboard 49.90 5", "2 Mouse 19.50 NULL"], products.Select(FormatProduct));
    }

    [Theory]
    [InlineData("-Tiny", "-200")]
    [InlineData("-SignedTiny", "128")]
    [InlineData("-Small", "-65535")]
    [InlineData("-Medium", "-4294967295")]
    [InlineData("-Large", "-18446744073709551615")]
    [InlineData("-NullableTiny", "NULL")]
    [InlineData("Medium - 4294967296", "-1")]
    [InlineData("Medium + (-1)", "4294967294")]
    [InlineData("Large + (-1)", "18446744073709551614")]
    [InlineData("ABS(Large)", "18446744073709551615")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task QueryEngine_UnsignedColumns_CanHaveNegativeResults(string expression, string expected)
    {
        var queryEngineOptions = new TdsQueryEngineOptions();
        queryEngineOptions.AddQueryRoot("numbers", context => new[] { new NumberRow(200, sbyte.MinValue, ushort.MaxValue, uint.MaxValue, ulong.MaxValue, NullableTiny: null) }.AsQueryable());

        var result = await ExecuteSqlBatchAsync(queryEngineOptions, $"SELECT {expression} AS X FROM numbers");
        Assert.Null(result.Error);
        Assert.Equal(expected, FormatValue(Assert.Single(Assert.Single(result.ResultSets).Rows)[0]));
    }

    [Fact]
    public async Task QueryEngine_NonFiniteRowValue_CanBeUsedInAnOperation()
    {
        var queryEngineOptions = new TdsQueryEngineOptions();
        queryEngineOptions.AddQueryRoot("numbers", context => new[] { 1d, double.NaN, double.PositiveInfinity }.Select(value => new { Value = value }).ToArray().AsQueryable());

        var result = await ExecuteSqlBatchAsync(queryEngineOptions, "SELECT Value * 2 AS X FROM numbers");
        Assert.Null(result.Error);
        Assert.Equal<object?>([2d, double.NaN, double.PositiveInfinity], Assert.Single(result.ResultSets).Rows.Select(row => row[0]));
    }

    [Fact]
    public async Task QueryEngine_XmlConstant_IsParsedOnceForAllTheRows()
    {
        const int RowCount = 200;
        var xml = "<r>" + string.Concat(Enumerable.Repeat("<a>1</a>", 2000)) + "</r>";
        var queryEngineOptions = new TdsQueryEngineOptions();
        queryEngineOptions.AddQueryRoot("rows", context => Enumerable.Range(1, RowCount).Select(id => new StructRow(id)).ToArray().AsQueryable());
        var allocatedBytes = 0L;
        queryEngineOptions.MaterializeAsync = (query, _) =>
        {
            var start = GC.GetAllocatedBytesForCurrentThread();
            object?[] rows = [.. query.Cast<object?>()];
            allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - start;
            return ValueTask.FromResult<IReadOnlyList<object?>>(rows);
        };

        var result = await ExecuteSqlBatchAsync(queryEngineOptions, $"SELECT x.c.exist('/r/a') AS A, x.c.value('(/r/a)[2]', 'int') AS B FROM (SELECT Id, CAST('{xml}' AS xml) AS c FROM [rows]) x");
        Assert.Null(result.Error);
        Assert.HasCount(RowCount, Assert.Single(result.ResultSets).Rows);
        Assert.All(result.ResultSets[0].Rows, row => Assert.Equal<object?>([1, 1], row));

        // Parsing the document for each row allocates more than 100 MB
        Assert.True(allocatedBytes < 20_000_000, $"{allocatedBytes} bytes");
    }

    [Theory]
    [InlineData("Id + 1 - 2 * Id")]
    [InlineData("-Id")]
    [InlineData("LEN(LTRIM(RTRIM(TRIM(Name))))")]
    [InlineData("SQRT(CAST(Id AS float) / 2 + 1)")]
    [InlineData("Name + 'x' + Name + 'y'")]
    [InlineData("IIF(Id = 3000000000, 1, 0)")]
    [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The SQL query comes from the test data and is not user-controlled.")]
    public async Task QueryEngine_OtherQueryProvider_ReceivesTheOperatorsOfDotNet(string expression)
    {
        // A provider such as EF Core cannot translate the operations that report the errors of SQL Server
        var visitor = new EngineOperationVisitor();
        var queryEngineOptions = new TdsQueryEngineOptions();
        queryEngineOptions.AddQueryRoot("customers", context => new OtherProviderQueryable<Customer>(GetCustomers().AsQueryable(), expression: null));
        queryEngineOptions.MaterializeAsync = (query, _) =>
        {
            visitor.Visit(query.Expression);
            return ValueTask.FromResult<IReadOnlyList<object?>>([.. query.Cast<object?>()]);
        };

        var commandText = $"SELECT {expression} AS X FROM customers";
        var result = await ExecuteSqlBatchAsync(queryEngineOptions, commandText);
        Assert.Null(result.Error);
        Assert.Empty(visitor.Operations);

        var expectedResult = await ExecuteSqlBatchAsync(CreateQueryEngineOptions(), commandText);
        Assert.Equal(Assert.Single(expectedResult.ResultSets).Rows.Select(row => row[0]), Assert.Single(result.ResultSets).Rows.Select(row => row[0]));
    }

    private static async Task<TdsQueryResult> ExecuteSqlBatchAsync(TdsQueryEngineOptions options, string commandText, CancellationToken cancellationToken = default)
    {
        var context = new TdsQueryContext
        {
            RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, 1433),
            RequestType = TdsQueryRequestType.SqlBatch,
            CommandText = commandText,
            HasCompleteParameters = true,
        };
        return await TdsQueryEngine.CreateQueryHandler(options)(context, cancellationToken);
    }

    [Fact]
    public async Task Documentation_QueryEngineDataModification()
    {
        #region TdsServer_QueryEngineDataModification
        var products = new List<Product>
        {
            new() { Id = 1, Name = "Keyboard", Price = 49.90m },
        };
        var productsLock = new Lock();

        var queryEngineOptions = new TdsQueryEngineOptions();
        queryEngineOptions.AddQueryRoot(
            "products",
            context => products.AsQueryable(),
            new TdsQueryRootWriteHandlers<Product>
            {
                Insert = (context, rows, cancellationToken) =>
                {
                    lock (productsLock)
                    {
                        products.AddRange(rows);
                    }

                    return ValueTask.CompletedTask;
                },

                // The engine has already assigned the new values to the rows, so there is nothing to save
                Update = (context, rows, cancellationToken) => ValueTask.CompletedTask,
                Delete = (context, rows, cancellationToken) =>
                {
                    lock (productsLock)
                    {
                        products.RemoveAll(rows.Contains);
                    }

                    return ValueTask.CompletedTask;
                },
            });

        var options = new TdsServerOptions();
        options.AddTcpListener(port: 0, bindAddress: IPAddress.Loopback);
        using var server = new TdsServer(
            options,
            authenticationHandler: (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success()),
            queryHandler: TdsQueryEngine.CreateQueryHandler(queryEngineOptions));
        await server.StartAsync();

        await using var connection = new SqlConnection($"Server=127.0.0.1,{server.Ports[0]};User ID=app;Password=Password123!;Encrypt=Optional");
        await connection.OpenAsync();

        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO products (Id, Name, Price) VALUES (2, 'Mouse', 19.50);
            UPDATE products SET Price = Price * 0.9 WHERE Price > 40;
            """;
        var recordsAffected = await command.ExecuteNonQueryAsync();

        Assert.Equal(2, recordsAffected);
        Assert.Equal(44.910m, products[0].Price);
        #endregion
    }

    private static TdsQueryEngineOptions CreateQueryEngineOptions()
    {
        var options = new TdsQueryEngineOptions();
        options.AddQueryRoot("customers", context => GetCustomers().AsQueryable());
        options.AddQueryRoot("orders", context => GetOrders().AsQueryable());
        options.AddQueryRoot("nullable_customers", context => GetNullableCustomers().AsQueryable());
        options.AddQueryRoot("json_docs", context => GetJsonDocuments().AsQueryable());
        options.AddQueryRoot("xml_docs", context => GetXmlDocuments().AsQueryable());
        options.AddQueryRoot("employees", context => GetEmployees().AsQueryable());
        return options;
    }

    private static TdsQueryEngineOptions CreateWritableQueryEngineOptions(List<Product> products, Action<IReadOnlyList<Product>>? updated = null, bool snapshot = false)
    {
        var options = CreateQueryEngineOptions();
        options.AddQueryRoot("products", context => snapshot ? products.ToArray().AsQueryable() : products.AsQueryable(), new TdsQueryRootWriteHandlers<Product>
        {
            Insert = (context, rows, cancellationToken) =>
            {
                products.AddRange(rows);
                return ValueTask.CompletedTask;
            },
            Update = (context, rows, cancellationToken) =>
            {
                updated?.Invoke(rows);
                return ValueTask.CompletedTask;
            },
            Delete = (context, rows, cancellationToken) =>
            {
                products.RemoveAll(rows.Contains);
                return ValueTask.CompletedTask;
            },
        });
        return options;
    }

    private static List<Product> CreateProducts()
    {
        return
        [
            new Product { Id = 1, Name = "Keyboard", Price = 49.90m, Stock = 5 },
            new Product { Id = 2, Name = "Mouse", Price = 19.50m },
        ];
    }

    private static string FormatProduct(Product product)
    {
        return string.Join(' ', FormatValue(product.Id), product.Name, FormatValue(product.Price), FormatValue(product.Stock));
    }

    private static Employee[] GetEmployees()
    {
        return
        [
            new Employee(1, "Alice", null),
            new Employee(2, "Bob", 1),
            new Employee(3, "Carol", 1),
            new Employee(4, "Dave", 2),
            new Employee(5, "Eve", 4),
        ];
    }

    private static ClaimsPrincipal CreateUserContext(string userId)
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, userId),
        ],
        authenticationType: "password");
        return new ClaimsPrincipal(identity);
    }

    private static Customer[] GetCustomers()
    {
        return
        [
            new Customer(1, "Alice"),
            new Customer(2, "Bob"),
            new Customer(4, "David"),
        ];
    }

    private static Order[] GetOrders()
    {
        return
        [
            new Order(1, "North", 10),
            new Order(2, "North", 20),
            new Order(3, "South", 5),
        ];
    }

    private static NullableCustomer[] GetNullableCustomers()
    {
        return
        [
            new NullableCustomer(1, "Alice", 100),
            new NullableCustomer(2, "Bob", 5),
            new NullableCustomer(3, null, null),
        ];
    }

    private static XmlDocumentRow[] GetXmlDocuments()
    {
        return
        [
            new XmlDocumentRow(1, "<root><item id=\"1\">Alpha</item><item id=\"2\">Beta</item></root>"),
            new XmlDocumentRow(2, "<root><item id=\"3\">Gamma</item></root>"),
        ];
    }

    private static JsonDocumentRow[] GetJsonDocuments()
    {
        return
        [
            new JsonDocumentRow(1, """{"name":"Alice","address":{"city":"Paris"},"items":[1,2]}"""),
            new JsonDocumentRow(2, """{"name":"Bob"}"""),
            new JsonDocumentRow(3, "{ invalid }"),
            new JsonDocumentRow(4, null),
        ];
    }

    private static async Task ExecuteQuery(TdsQueryEngineOptions queryEngineOptions, Action<SqlCommand> configureCommand, string expected, string? expectedMaterializedQueries, ClaimsPrincipal? userContext = null)
    {
        var materializedQueries = new List<string>();
        var materializeAsync = queryEngineOptions.MaterializeAsync;
        queryEngineOptions.MaterializeAsync = async (query, cancellationToken) =>
        {
            materializedQueries.Add(NormalizeMaterializedQuery(query.ToString() ?? string.Empty));
            return await materializeAsync(query, cancellationToken);
        };

        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master", userContext)),
            TdsQueryEngine.CreateQueryHandler(queryEngineOptions));

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        var actualResult = await ExecuteWithTransientSqlRetry(async () =>
        {
            await using var connection = new SqlConnection(CreateConnectionString(port));
            await connection.OpenAsync();

            await using var command = connection.CreateCommand();
            configureCommand(command);

            await using var reader = await command.ExecuteReaderAsync();
            return await ReadResultAsync(reader);
        });

        Assert.Equal(NormalizeMultilineString(expected), actualResult);
        if (expectedMaterializedQueries is not null)
        {
            var actualMaterializedQueries = NormalizeMultilineString(string.Join('\n', materializedQueries));
            AssertMaterializedQueries(expectedMaterializedQueries, actualMaterializedQueries);
        }
    }

    private static async Task<int> ExecuteNonQuery(TdsQueryEngineOptions queryEngineOptions, Action<SqlCommand> configureCommand)
    {
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master")),
            TdsQueryEngine.CreateQueryHandler(queryEngineOptions));

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        return await ExecuteWithTransientSqlRetry(async () =>
        {
            await using var connection = new SqlConnection(CreateConnectionString(port));
            await connection.OpenAsync();

            await using var command = connection.CreateCommand();
            configureCommand(command);
            return await command.ExecuteNonQueryAsync();
        });
    }

    private static async Task ExecuteQueryExpectingServerError(TdsQueryEngineOptions queryEngineOptions, Action<SqlCommand> configureCommand, int expectedErrorNumber = 50004, string? expectedMessageContains = null, ClaimsPrincipal? userContext = null)
    {
        var options = new TdsServerOptions();
        options.AddTcpListener(0, IPAddress.Loopback);

        using var server = new TdsServer(
            options,
            (context, cancellationToken) => ValueTask.FromResult(TdsAuthenticationResult.Success("master", userContext)),
            TdsQueryEngine.CreateQueryHandler(queryEngineOptions));

        await server.StartAsync();
        var port = Assert.Single(server.Ports);

        var exception = await ExecuteWithTransientSqlRetry(async () =>
        {
            await using var connection = new SqlConnection(CreateConnectionString(port));
            await connection.OpenAsync();

            await using var command = connection.CreateCommand();
            configureCommand(command);

            return await Assert.ThrowsAsync<SqlException>(() => command.ExecuteReaderAsync());
        });

        Assert.Equal(expectedErrorNumber, exception.Number);
        if (!string.IsNullOrEmpty(expectedMessageContains))
        {
            Assert.Contains(expectedMessageContains, exception.Message);
        }
    }

    private static async Task<T> ExecuteWithTransientSqlRetry<T>(Func<Task<T>> action)
    {
        const int MaxAttempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await action();
            }
            catch (SqlException ex) when (attempt < MaxAttempts && IsTransientSqlOpenFailure(ex))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt));
            }
        }
    }

    private static bool IsTransientSqlOpenFailure(SqlException exception)
    {
        if (exception.Number != -2)
        {
            return false;
        }

        var hasTimeout = exception.Message.Contains("Connection Timeout Expired", StringComparison.OrdinalIgnoreCase);
        var hasPreLogin = exception.Message.Contains("pre-login", StringComparison.OrdinalIgnoreCase);
        return hasTimeout && hasPreLogin;
    }

    private static void AssertMaterializedQueries(string expectedMaterializedQueries, string actualMaterializedQueries)
    {
        var expected = NormalizeMultilineString(expectedMaterializedQueries);
        Assert.Equal(expected, actualMaterializedQueries);
    }

    private static string NormalizeMaterializedQuery(string query)
    {
        query = query.Replace(typeof(TdsQueryEngineTests).FullName + "+", "", StringComparison.Ordinal);
        query = RemoveGeneratedTypeSuffix(query, "TdsProjection");

        return RemoveGeneratedTypeSuffix(query, "TdsCarrier");
    }

    private static string RemoveGeneratedTypeSuffix(string value, string typeName)
    {
        var index = value.IndexOf(typeName, StringComparison.Ordinal);
        if (index < 0)
        {
            return value;
        }

        var builder = new StringBuilder(value.Length);
        var startIndex = 0;
        while (index >= 0)
        {
            builder.Append(value, startIndex, index + typeName.Length - startIndex);

            var endIndex = index + typeName.Length;
            while (endIndex < value.Length && char.IsDigit(value[endIndex]))
            {
                endIndex++;
            }

            startIndex = endIndex;
            index = value.IndexOf(typeName, startIndex, StringComparison.Ordinal);
        }

        builder.Append(value, startIndex, value.Length - startIndex);

        return builder.ToString();
    }

    private static async Task<string> ReadResultAsync(SqlDataReader reader)
    {
        // Result sets are separated by an empty line
        var lines = new List<string>();
        do
        {
            if (lines.Count > 0)
            {
                lines.Add(string.Empty);
            }

            if (reader.FieldCount > 0)
            {
                lines.Add(string.Join(' ', Enumerable.Range(0, reader.FieldCount).Select(reader.GetName)));
            }

            while (await reader.ReadAsync())
            {
                var values = Enumerable.Range(0, reader.FieldCount)
                    .Select(index => FormatValue(reader.GetValue(index)));
                lines.Add(string.Join(' ', values));
            }
        }
        while (await reader.NextResultAsync());

        return string.Join('\n', lines);
    }

    private static string FormatValue(object? value)
    {
        return value is null or DBNull ? "NULL" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static string NormalizeMultilineString(string value)
    {
        return value.ReplaceLineEndings("\n").Trim();
    }

    private static string CreateConnectionString(int port, string userName = "sa", string password = "Password123!", string encrypt = "Optional", bool trustServerCertificate = true)
    {
        return $"Server={IPAddress.Loopback},{port};User ID={userName};Password={password};Database=master;Encrypt={encrypt};TrustServerCertificate={(trustServerCertificate ? "True" : "False")};Pooling=False;Connect Timeout=5";
    }

    private sealed record Customer(int Id, string Name);

    private sealed record Order(int Id, string Region, int Amount);

    private readonly record struct StructRow(int Id);

    /// <summary>A query provider that is not the one of LINQ to objects, which runs the queries.</summary>
    private sealed class OtherProviderQueryable<T>(IQueryable<T>? source, Expression? expression) : IOrderedQueryable<T>, IQueryProvider, IOtherProviderQueryable
    {
        private Expression? _expression = expression;

        public Type ElementType => typeof(T);

        public Expression Expression => _expression ??= Expression.Constant(this, typeof(IQueryable<T>));

        public IQueryProvider Provider => this;

        public IQueryable Source => source!;

        public IQueryable CreateQuery(Expression expression)
        {
            var elementType = expression.Type.GetInterfaces().Append(expression.Type).First(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IQueryable<>)).GetGenericArguments()[0];
            return (IQueryable)Activator.CreateInstance(typeof(OtherProviderQueryable<>).MakeGenericType(elementType), [null, expression])!;
        }

        public IQueryable<TElement> CreateQuery<TElement>(Expression expression) => new OtherProviderQueryable<TElement>(source: null, expression);

        public object? Execute(Expression expression) => Array.Empty<T>().AsQueryable().Provider.Execute(new SourceVisitor().Visit(expression));

        public TResult Execute<TResult>(Expression expression) => Array.Empty<T>().AsQueryable().Provider.Execute<TResult>(new SourceVisitor().Visit(expression));

        public IEnumerator<T> GetEnumerator() => Array.Empty<T>().AsQueryable().Provider.CreateQuery<T>(new SourceVisitor().Visit(Expression)).GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private interface IOtherProviderQueryable
    {
        IQueryable Source { get; }
    }

    private sealed class SourceVisitor : ExpressionVisitor
    {
        protected override Expression VisitConstant(ConstantExpression node) => node.Value is IOtherProviderQueryable queryable ? Expression.Constant(queryable.Source, node.Type) : node;
    }

    private sealed class EngineOperationVisitor : ExpressionVisitor
    {
        public List<string> Operations { get; } = [];

        [return: NotNullIfNotNull(nameof(node))]
        public override Expression? Visit(Expression? node)
        {
            if (node?.NodeType is ExpressionType.AddChecked or ExpressionType.SubtractChecked or ExpressionType.MultiplyChecked or ExpressionType.NegateChecked or ExpressionType.ConvertChecked)
            {
                Operations.Add(node.NodeType.ToString());
            }

            return base.Visit(node);
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType?.Name is "EngineExpressions")
            {
                Operations.Add(node.Method.Name);
            }

            return base.VisitMethodCall(node);
        }
    }

    private sealed record NumberRow(byte Tiny, sbyte SignedTiny, ushort Small, uint Medium, ulong Large, byte? NullableTiny);

    private sealed record NullableCustomer(int Id, string? Name, int? Score);

    private sealed record Employee(int Id, string Name, int? ManagerId);

    #region TdsServer_QueryEngineProduct
    internal sealed class Product
    {
        public int Id { get; set; }

        public string Name { get; set; } = "";

        public decimal Price { get; set; }

        public int? Stock { get; set; }
    }
    #endregion

    private sealed record JsonDocumentRow(int Id, string? Payload);

    private sealed record XmlDocumentRow(int Id, string Payload);

    private sealed record Ticket(int Id, TicketStatus Status);

    private sealed record Shipment(int Id, DateTime ShippedAt);

    private enum TicketStatus
    {
        Open,
        Closed,
    }
}
