using System.Globalization;
using System.Net;
using System.Numerics;
using eQuantic.Linq.Web;

namespace eQuantic.Linq.Expressions.Tests;

/// <summary>A value that arrives as text means the same whatever the server's time zone and culture.</summary>
[TestFixture]
[NonParallelizable]
public class QueryStringValueTests
{
    public class Visit
    {
        public DateTime At { get; set; }
        public DateTime? Left { get; set; }
        public DateTimeOffset Seen { get; set; }
        public DateOnly Day { get; set; }
        public DateOnly? Back { get; set; }
        public TimeOnly Hour { get; set; }
        public TimeSpan Length { get; set; }
        public Uri? Page { get; set; }
        public Version? Release { get; set; }
        public IPAddress? Address { get; set; }
        public BigInteger Points { get; set; }
        public Half Ratio { get; set; }
        public Temperature Heat { get; set; }
        public Plate? Plate { get; set; }
        public decimal Total { get; set; }
        public double Weight { get; set; }
        public string? Name { get; set; }
        public Level Level { get; set; }
        public Level? Reached { get; set; }
        public bool Open { get; set; }
        public bool? Paid { get; set; }
        public Guid Id { get; set; }
        public List<string> Tags { get; set; } = [];
    }

    public enum Level : byte
    {
        Low = 1,
        Middle = 5,
        High = 200,
    }

    /// <summary>A type of the host's own, read by the pattern the framework's types follow.</summary>
    public readonly record struct Temperature(decimal Degrees) : IComparable<Temperature>
    {
        public static Temperature Parse(string text, IFormatProvider? provider) =>
            text.EndsWith("C", StringComparison.Ordinal)
                ? new Temperature(decimal.Parse(text.TrimEnd('C'), provider))
                : throw new FormatException("A temperature ends with C.");

        public int CompareTo(Temperature other) => Degrees.CompareTo(other.Degrees);
    }

    /// <summary>Only the one-argument <c>Parse</c>, and an ordering that is not on the type's surface.</summary>
    public sealed record Plate(string Text) : IComparable<Plate>
    {
        public static Plate Parse(string text) => new(text.ToUpperInvariant());

        int IComparable<Plate>.CompareTo(Plate? other) => string.CompareOrdinal(Text, other?.Text);
    }

    private string? _zone;
    private CultureInfo _culture = null!;

    [OneTimeSetUp]
    public void A_server_far_from_utc_that_writes_decimals_with_a_comma()
    {
        _zone = Environment.GetEnvironmentVariable("TZ");
        _culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("pt-BR");
        if (!OperatingSystem.IsWindows())
        {
            Environment.SetEnvironmentVariable("TZ", "America/Sao_Paulo");
            TimeZoneInfo.ClearCachedData();
            Assert.That(TimeZoneInfo.Local.BaseUtcOffset, Is.EqualTo(TimeSpan.FromHours(-3)), "the fixture's time zone did not take");
        }
    }

    [OneTimeTearDown]
    public void Put_the_process_back()
    {
        Environment.SetEnvironmentVariable("TZ", _zone);
        TimeZoneInfo.ClearCachedData();
        CultureInfo.CurrentCulture = _culture;
    }

    [SetUp]
    public void Culture() => CultureInfo.CurrentCulture = new CultureInfo("pt-BR");

    private static object? Constant(string filter)
    {
        var binary = (System.Linq.Expressions.BinaryExpression)QueryFilter.Parse<Visit>(filter, new QueryStringOptions()).Body;
        return ((System.Linq.Expressions.ConstantExpression)binary.Right).Value;
    }

    private static bool Matches(string filter, Visit visit) =>
        new[] { visit }.AsQueryable().WhereQueryString(filter, new QueryStringOptions()).Any();

    [TestCase("at:eq(2026-01-02T03:04:05Z)", "2026-01-02T03:04:05.0000000Z")]
    [TestCase("at:eq(2026-01-02T03:04:05+02:00)", "2026-01-02T01:04:05.0000000Z")]
    [TestCase("at:eq(2026-01-02T03:04:05)", "2026-01-02T03:04:05.0000000")]
    [TestCase("at:eq(2026-01-02)", "2026-01-02T00:00:00.0000000")]
    [TestCase("left:eq(2026-07-02T03:04:05.123Z)", "2026-07-02T03:04:05.1230000Z")]
    [TestCase("seen:eq(2026-01-02T03:04:05Z)", "2026-01-02T03:04:05.0000000+00:00")]
    [TestCase("seen:eq(2026-01-02T03:04:05+02:00)", "2026-01-02T01:04:05.0000000+00:00")]
    [TestCase("seen:eq(2026-01-02T03:04:05)", "2026-01-02T03:04:05.0000000+00:00")]
    public void A_date_keeps_the_instant_it_names(string filter, string expected)
    {
        Assert.That(((IFormattable)Constant(filter)!).ToString("O", CultureInfo.InvariantCulture), Is.EqualTo(expected));
    }

    [Test]
    public void Dates_in_a_list_too()
    {
        var visit = new Visit { At = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc) };
        Assert.That(Matches("at:in(2026-01-02T03:04:05Z|2026-01-03)", visit), Is.True);
        Assert.That(Matches("at:in(2026-01-02T03:04:05-03:00)", visit), Is.False);
    }

    [TestCase("day:eq(2026-01-02)")]
    [TestCase("day:gte(2026-01-01),day:lt(2026-01-03)")]
    [TestCase("back:eq(2026-01-05)")]
    [TestCase("day:in(2026-01-01|2026-01-02)")]
    [TestCase("hour:gte(08:00),hour:lt(18:30)")]
    [TestCase("length:eq(1.02:03:04)")]
    [TestCase("page:eq(https://auth.equantic.tech/docs)")]
    [TestCase("release:eq(7.5.0),release:gt(7.4)")]
    [TestCase("address:in(10.0.0.1)")]
    [TestCase("points:gt(99999999999999999999)")]
    [TestCase("ratio:eq(0.5)")]
    [TestCase("heat:eq(21.5C)")]
    [TestCase("plate:eq(ab12)")]
    [TestCase("total:eq(1234.5)")]
    [TestCase("weight:eq(0.1)")]
    [TestCase("id:eq(8a7d1c1e-6b1e-4d3c-9a77-0f5f6a1f0001)")]
    public void Any_type_that_reads_its_text(string filter)
    {
        Assert.That(Matches(filter, Sample()), Is.True);
        Assert.That(Matches(filter, new Visit()), Is.False);
    }

    [TestCase("name:gt(M)", true)]
    [TestCase("name:gt(Nora)", false)]
    [TestCase("name:gte(Nora)", true)]
    [TestCase("name:lt(Z)", true)]
    [TestCase("name:lte(Mia)", false)]
    [TestCase("level:gt(Low)", true)]
    [TestCase("level:gte(High)", false)]
    [TestCase("level:lt(High),level:lte(Middle)", true)]
    [TestCase("reached:gte(Middle)", true)]
    [TestCase("open:gt(false)", true)]
    [TestCase("paid:gte(true)", true)]
    [TestCase("paid:lt(true)", false)]
    [TestCase("heat:gt(20C)", true)]
    [TestCase("heat:gt(21.5C)", false)]
    [TestCase("plate:gt(AA11)", true)]
    [TestCase("plate:lt(AA11)", false)]
    public void Any_type_that_has_an_order(string filter, bool expected) =>
        Assert.That(Matches(filter, Sample()), Is.EqualTo(expected));

    [Test]
    public void What_is_missing_is_neither_before_nor_after()
    {
        foreach (var filter in new[] { "name:gt(A)", "name:lt(Z)", "reached:gt(Low)", "reached:lt(High)", "paid:lt(true)", "paid:gte(false)", "plate:lt(Z)" })
        {
            Assert.That(Matches(filter, new Visit()), Is.False, filter);
        }
    }

    [Test]
    public void An_order_is_written_as_a_provider_reads_it()
    {
        Assert.That(QueryFilter.Parse<Visit>("name:gt(M)").ToString(), Is.EqualTo("x => (x.Name.CompareTo(\"M\") > 0)"));
        Assert.That(QueryFilter.Parse<Visit>("level:gt(Low)").ToString(), Is.EqualTo("x => (Convert(x.Level, Int32) > 1)"));
    }

    [TestCase("at:eq(yesterday)")]
    [TestCase("day:eq(2026-13-01)")]
    [TestCase("page:eq(http://)")]
    [TestCase("heat:eq(21.5)")]
    [TestCase("total:eq(ten)")]
    [TestCase("total:eq(99999999999999999999999999999999999)")]
    [TestCase("open:eq(maybe)")]
    [TestCase("level:eq(Highest)")]
    [TestCase("tags:gt(1)")]
    [TestCase("page:gt(https://a)")]
    [TestCase("total:eq(null)")]
    [TestCase("total:ct(1)")]
    public void A_value_or_an_order_the_type_does_not_have_is_refused_as_documented(string filter)
    {
        foreach (var options in new[] { new QueryStringOptions(), new QueryStringOptions().UseStrictSerializer(typeof(Visit)) })
        {
            Assert.That(() => QueryFilter.Parse<Visit>(filter, options), Throws.InstanceOf<ExpressionSerializationException>());
        }
    }

    [Test]
    public void What_the_builder_writes_the_parser_reads_back()
    {
        var utc = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc).AddTicks(1234567);
        var local = utc.ToLocalTime();
        var bare = DateTime.SpecifyKind(utc, DateTimeKind.Unspecified);
        var seen = new DateTimeOffset(bare, TimeSpan.FromHours(5));

        Assert.That(Constant(new QueryFilterBuilder<Visit>().Where(x => x.At, FilterOperator.Equal, utc).ToString()), Is.EqualTo(utc));
        Assert.That(Constant(new QueryFilterBuilder<Visit>().Where(x => x.At, FilterOperator.Equal, local).ToString()), Is.EqualTo(utc));
        Assert.That(Constant(new QueryFilterBuilder<Visit>().Where(x => x.At, FilterOperator.Equal, bare).ToString()), Is.EqualTo(bare));
        Assert.That(Constant(new QueryFilterBuilder<Visit>().Where(x => x.Seen, FilterOperator.Equal, seen).ToString()), Is.EqualTo(seen));
        Assert.That(((DateTime)Constant(new QueryFilterBuilder<Visit>().Where(x => x.At, FilterOperator.Equal, local).ToString())!).Kind,
            Is.EqualTo(DateTimeKind.Utc));

        var hour = new TimeOnly(8, 9, 10, 11).Add(TimeSpan.FromTicks(7));
        Assert.That(Constant(new QueryFilterBuilder<Visit>().Where(x => x.Hour, FilterOperator.Equal, hour).ToString()), Is.EqualTo(hour));
        Assert.That(Constant(new QueryFilterBuilder<Visit>().Where(x => x.Weight, FilterOperator.Equal, 0.1 + 0.2).ToString()), Is.EqualTo(0.1 + 0.2));
    }

    private static Visit Sample() => new()
    {
        At = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc),
        Day = new DateOnly(2026, 1, 2),
        Back = new DateOnly(2026, 1, 5),
        Hour = new TimeOnly(9, 30),
        Length = new TimeSpan(1, 2, 3, 4),
        Page = new Uri("https://auth.equantic.tech/docs"),
        Release = new Version(7, 5, 0),
        Address = IPAddress.Parse("10.0.0.1"),
        Points = BigInteger.Parse("100000000000000000000"),
        Ratio = (Half)0.5,
        Heat = new Temperature(21.5m),
        Plate = new Plate("AB12"),
        Total = 1234.5m,
        Weight = 0.1,
        Name = "Nora",
        Level = Level.Middle,
        Reached = Level.High,
        Open = true,
        Paid = true,
        Id = Guid.Parse("8a7d1c1e-6b1e-4d3c-9a77-0f5f6a1f0001"),
    };
}
