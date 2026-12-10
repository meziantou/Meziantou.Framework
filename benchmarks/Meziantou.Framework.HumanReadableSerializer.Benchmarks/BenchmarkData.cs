namespace Meziantou.Framework.HumanReadableSerializer.Benchmarks;

public static class BenchmarkData
{
    public static IReadOnlyList<Order> CreateOrders(int count)
    {
        var orders = new List<Order>(count);
        for (var i = 0; i < count; i++)
        {
            orders.Add(new Order
            {
                Id = i,
                Reference = "ORD-" + i.ToString("D6", System.Globalization.CultureInfo.InvariantCulture),
                CreatedAt = new DateTime(2024, 1, 1, 10, 0, 0, DateTimeKind.Utc).AddMinutes(i),
                Status = (OrderStatus)(i % 3),
                IsPaid = i % 2 == 0,
                Total = 12.5m + i,
                Customer = new Customer { Name = "Customer " + i, Email = "customer" + i + "@example.com" },
                Lines =
                [
                    new OrderLine { Product = "Keyboard", Quantity = 1, UnitPrice = 49.99m },
                    new OrderLine { Product = "Mouse", Quantity = 2, UnitPrice = 19.99m },
                ],
                Notes = i % 4 == 0 ? "Leave at the door\nRing twice" : null,
            });
        }

        return orders;
    }

    public static IReadOnlyList<string> CreateStrings(int count)
    {
        var values = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            values.Add("The quick brown fox jumps over the lazy dog " + i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return values;
    }

    public static IReadOnlyList<Measurement> CreateMeasurements(int count)
    {
        var values = new List<Measurement>(count);
        for (var i = 0; i < count; i++)
        {
            values.Add(new Measurement
            {
                Index = i,
                Value = i * 1.37,
                Timestamp = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(i),
                Duration = TimeSpan.FromMilliseconds(i * 17),
            });
        }

        return values;
    }

    public static IReadOnlyList<DateValues> CreateDates(int count)
    {
        var values = new List<DateValues>(count);
        var start = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
        for (var i = 0; i < count; i++)
        {
            var value = start.AddSeconds(i);
            var valueWithFraction = value.AddTicks(1 + (i * 1234567L % TimeSpan.TicksPerSecond));
            var offset = TimeSpan.FromMinutes(((i % 57) - 28) * 30);
            values.Add(new DateValues
            {
                Utc = DateTime.SpecifyKind(value, DateTimeKind.Utc),
                UtcWithFraction = DateTime.SpecifyKind(valueWithFraction, DateTimeKind.Utc),
                Unspecified = value,
                UnspecifiedWithFraction = valueWithFraction,
                Offset = new DateTimeOffset(value, offset),
                OffsetWithFraction = new DateTimeOffset(valueWithFraction, offset),
            });
        }

        return values;
    }

    public static Dictionary<string, int> CreateDictionary(int count)
    {
        var values = new Dictionary<string, int>(count, StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
        {
            values.Add("key" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), i);
        }

        return values;
    }

    public static string CreateMultilineText(int lines)
    {
        var sb = new System.Text.StringBuilder();
        for (var i = 0; i < lines; i++)
        {
            sb.Append("Line ").Append(i).Append(": some text with\ta tab and trailing space ").Append('\n');
        }

        return sb.ToString();
    }

    public sealed class Order
    {
        public int Id { get; set; }
        public string? Reference { get; set; }
        public DateTime CreatedAt { get; set; }
        public OrderStatus Status { get; set; }
        public bool IsPaid { get; set; }
        public decimal Total { get; set; }
        public Customer? Customer { get; set; }
        public IReadOnlyList<OrderLine> Lines { get; set; } = [];
        public string? Notes { get; set; }
    }

    public sealed class DateValues
    {
        public DateTime Utc { get; set; }
        public DateTime UtcWithFraction { get; set; }
        public DateTime Unspecified { get; set; }
        public DateTime UnspecifiedWithFraction { get; set; }
        public DateTimeOffset Offset { get; set; }
        public DateTimeOffset OffsetWithFraction { get; set; }
    }

    public sealed class Measurement
    {
        public int Index { get; set; }
        public double Value { get; set; }
        public DateTime Timestamp { get; set; }
        public TimeSpan Duration { get; set; }
    }

    public sealed class Customer
    {
        public string? Name { get; set; }
        public string? Email { get; set; }
    }

    public sealed class OrderLine
    {
        public string? Product { get; set; }
        public int Quantity { get; set; }
        public decimal UnitPrice { get; set; }
    }

    public enum OrderStatus
    {
        Pending,
        Shipped,
        Delivered,
    }
}
