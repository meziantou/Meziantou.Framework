namespace Meziantou.AspNetCore.Components.Tests.TestComponents;

public sealed class StaticFormModel
{
    public string? Name { get; set; }

    public DateTime Date { get; set; }

    public DayOfWeek Day { get; set; }

    public DayOfWeek? OptionalDay { get; set; }

    public Guid Id { get; set; }

    public Uri? Url { get; set; }

    public TimeSpan Duration { get; set; }

    public bool Enabled { get; set; }

    public static StaticFormModel Create() => new()
    {
        Name = "Ada",
        Date = new DateTime(2024, 1, 2, 3, 4, 0, DateTimeKind.Unspecified),
        Day = DayOfWeek.Friday,
        OptionalDay = DayOfWeek.Monday,
        Id = Guid.Parse("3f2504e0-4f89-11d3-9a0c-0305e82c3301"),
        Url = new Uri("https://example.com/a"),
        Duration = TimeSpan.FromMinutes(90),
        Enabled = true,
    };

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Name}|{Date:yyyy-MM-ddTHH:mm}|{Day}|{OptionalDay}|{Id}|{Url}|{Duration}|{Enabled}");
}
