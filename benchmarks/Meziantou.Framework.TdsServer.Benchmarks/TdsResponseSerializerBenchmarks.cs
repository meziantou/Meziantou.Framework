using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Tds.Handler;
using Meziantou.Framework.Tds.Protocol;

namespace Meziantou.Framework.Tds.Benchmarks;

[MemoryDiagnoser]
public class TdsResponseSerializerBenchmarks
{
    private const int RowCount = 1000;

    private TdsQueryResult _result = null!;

    public enum ResultShape
    {
        /// <summary>Int32, NVarChar, Guid, Decimal, DateTime2 and a nullable NChar.</summary>
        Mixed,

        /// <summary>Four NVarChar columns and a VarChar column.</summary>
        Text,
    }

    [Params(ResultShape.Mixed, ResultShape.Text)]
    public ResultShape Shape { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var resultSet = new TdsResultSet();
        if (Shape is ResultShape.Mixed)
        {
            resultSet.Columns.Add(new TdsColumn("Id", TdsColumnType.Int32, isNullable: false));
            resultSet.Columns.Add(new TdsColumn("Name", TdsColumnType.NVarChar));
            resultSet.Columns.Add(new TdsColumn("Key", TdsColumnType.Guid));
            resultSet.Columns.Add(new TdsColumn("Price", TdsColumnType.Decimal));
            resultSet.Columns.Add(new TdsColumn("Created", TdsColumnType.DateTime2));
            resultSet.Columns.Add(new TdsColumn("Code", TdsColumnType.NChar));
            for (var i = 0; i < RowCount; i++)
            {
                resultSet.Rows.Add([i, "Customer name " + i, new Guid(i, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10), i * 1.25m, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(i), i % 7 == 0 ? null : "C" + (i % 100)]);
            }
        }
        else
        {
            resultSet.Columns.Add(new TdsColumn("C0", TdsColumnType.NVarChar));
            resultSet.Columns.Add(new TdsColumn("C1", TdsColumnType.NVarChar));
            resultSet.Columns.Add(new TdsColumn("C2", TdsColumnType.NVarChar));
            resultSet.Columns.Add(new TdsColumn("C3", TdsColumnType.NVarChar));
            resultSet.Columns.Add(new TdsColumn("C4", TdsColumnType.VarChar));
            for (var i = 0; i < RowCount; i++)
            {
                resultSet.Rows.Add(["value " + i, "another value with é " + i, "x", i % 5 == 0 ? null : new string('z', i % 50), "ascii " + i]);
            }
        }

        _result = new TdsQueryResult();
        _result.ResultSets.Add(resultSet);
    }

    [Benchmark]
    public byte[] CreateQueryResponse() => TdsResponseSerializer.CreateQueryResponse(_result, payloadSizePerPacket: 4088, TdsClientProtocol.Latest);
}
