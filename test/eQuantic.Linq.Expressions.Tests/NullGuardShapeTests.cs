using System.Diagnostics;
using System.Linq.Expressions;

namespace eQuantic.Linq.Expressions.Tests;

/// <summary>
/// Every shape a predicate reads a path through, over a row with the value and over one with a null on the way:
/// a comparison sees the missing value, a test of it is false, and nothing throws.
/// </summary>
[TestFixture]
public class NullGuardShapeTests
{
    public class Row
    {
        public string? Name { get; set; }
        public int Age { get; set; }
        public DateTime? At { get; set; }
        public decimal? Price { get; set; }
        public string[]? Tags { get; set; }
        public List<Item>? Items { get; set; }
        public Dictionary<string, string>? Attributes { get; set; }
        public Row? Parent { get; set; }
        public Kind Kind { get; set; }
    }

    public class Item
    {
        public string? Product { get; set; }
        public decimal Price { get; set; }
    }

    public enum Kind
    {
        None,
        Some,
    }

    private static readonly Row Full = new()
    {
        Name = "Ana",
        Age = 30,
        At = new DateTime(2026, 5, 4),
        Price = 10m,
        Tags = ["a", "b"],
        Items = [new Item { Product = "Book", Price = 2m }, new Item { Price = 3m }],
        Attributes = new Dictionary<string, string> { ["tier"] = "gold" },
        Kind = Kind.Some,
        Parent = new Row { Name = "Bia", Age = 60, At = new DateTime(2025, 1, 1), Tags = ["c"], Items = [new Item { Price = 9m }], Kind = Kind.Some },
    };

    private static readonly Row Empty = new();

    private static void Answers(Expression<Func<Row, bool>> predicate, bool full, bool empty)
    {
        var guarded = predicate.WithNullGuards().Compile();
        Assert.That(guarded(Full), Is.EqualTo(full), $"{predicate} over the full row");
        Assert.That(guarded(Empty), Is.EqualTo(empty), $"{predicate} over the empty row");
    }

    [Test]
    public void A_nullable_value_keeps_its_own_members()
    {
        Answers(x => x.At.HasValue, full: true, empty: false);
        Answers(x => !x.At.HasValue, full: false, empty: true);
        Answers(x => x.At!.Value.Year == 2026, full: true, empty: false);
        Answers(x => x.At!.Value > new DateTime(2026, 1, 1), full: true, empty: false);
        Answers(x => x.Price.GetValueOrDefault() == 0m, full: false, empty: true);
        Answers(x => x.Price.GetValueOrDefault(7m) == 7m, full: false, empty: true);
        Answers(x => (x.Price ?? 1m) == 1m, full: false, empty: true);
        Answers(x => x.At.ToString() == "", full: false, empty: true);
        Answers(x => x.At == null, full: false, empty: true);
    }

    [Test]
    public void A_nullable_value_behind_a_null()
    {
        Answers(x => x.Parent!.At.HasValue, full: true, empty: false);
        Answers(x => x.Parent!.At!.Value.Year == 2025, full: true, empty: false);
        Answers(x => x.Parent!.At == null, full: false, empty: true);
        Answers(x => x.Parent!.Parent!.At.HasValue, full: false, empty: false);
    }

    [Test]
    public void An_array()
    {
        Answers(x => x.Tags![0] == "a", full: true, empty: false);
        Answers(x => x.Tags![0].Length == 1, full: true, empty: false);
        Answers(x => x.Tags!.Length > 0, full: true, empty: false);
        Answers(x => x.Tags!.Length != 0, full: true, empty: true);
        Answers(x => x.Tags!.Contains("a"), full: true, empty: false);
        Answers(x => Enumerable.Contains(x.Tags!, "a"), full: true, empty: false);
        Answers(x => !x.Tags!.Contains("a"), full: false, empty: true);
        Answers(x => x.Parent!.Tags!.Contains("c"), full: true, empty: false);
    }

    [Test]
    public void A_sequence()
    {
        Answers(x => x.Items!.Any(), full: true, empty: false);
        Answers(x => x.Items!.Any(i => i.Price > 2), full: true, empty: false);
        Answers(x => x.Items!.Count() == 0, full: false, empty: false);
        Answers(x => x.Items!.Count == 0, full: false, empty: false);
        Answers(x => x.Items!.Count() == 2, full: true, empty: false);
        Answers(x => x.Items!.Sum(i => i.Price) == 5m, full: true, empty: false);
        Answers(x => x.Items!.Where(i => i.Price > 2).Select(i => i.Price).Max() == 3m, full: true, empty: false);
        Answers(x => x.Parent!.Items!.All(i => i.Price == 9m), full: true, empty: false);
        Answers(x => x.Attributes!["tier"] == "gold", full: true, empty: false);
        Answers(x => x.Attributes!.ContainsKey("tier"), full: true, empty: false);
    }

    [Test]
    public void The_rows_of_a_sequence_have_paths_of_their_own()
    {
        // The second item has no product.
        Answers(x => x.Items!.Any(i => i.Product!.StartsWith("B")), full: true, empty: false);
        Answers(x => x.Items!.All(i => i.Product!.Length > 0), full: false, empty: false);
        Answers(x => x.Items!.Sum(i => i.Product!.Length) == 4, full: true, empty: false);
        Answers(x => x.Items!.Count(i => i.Product!.Length == 4) == 1, full: true, empty: false);
        Answers(x => x.Items!.OrderBy(i => i.Product!.Length).First().Price == 3m, full: true, empty: false);
    }

    [Test]
    public void A_missing_value_given_to_a_call_makes_its_answer_missing()
    {
        int[] ages = [0, 60];
        Answers(x => ages.Contains(x.Parent!.Age), full: true, empty: false);
        Answers(x => Math.Abs(x.Parent!.Age) == 0, full: false, empty: false);
        Answers(x => x.Name!.Substring(x.Parent!.Age - 60) == "Ana", full: true, empty: false);
        Answers(x => new DateTime(1960 + x.Parent!.Age, 1, 1).Year == 2020, full: true, empty: false);
        Answers(x => string.IsNullOrEmpty(x.Parent!.Name), full: false, empty: true);
        Answers(x => "Bianca".StartsWith(x.Parent!.Name!), full: true, empty: false);
        Answers(x => "Bia".Equals(x.Parent!.Name), full: true, empty: false);
        Answers(x => "a-b".Replace(x.Parent!.Name!, "") == "a-b", full: true, empty: false);
    }

    [Test]
    public void Text_that_takes_a_null_is_given_it()
    {
        Answers(x => x.Age.ToString().Replace("0", null) == "3", full: true, empty: false);
        Answers(x => "a-b".Replace("-", x.Name) == "ab", full: false, empty: true);
        Answers(x => "a b".Split(x.Name).Length == 1, full: true, empty: true);
    }

    [Test]
    public void Operators_over_a_missing_value()
    {
        Answers(x => x.Parent!.Age + 1 > 60, full: true, empty: false);
        Answers(x => -x.Parent!.Age < 0, full: true, empty: false);
        Answers(x => x.Parent!.Age != 1, full: true, empty: true);
        Answers(x => x.Parent!.Kind == Kind.None, full: false, empty: false);
        Answers(x => (x.Price ?? x.Parent!.Age) == 10m, full: true, empty: false);
        Answers(x => (long)x.Parent!.Age == 60L, full: true, empty: false);
        Answers(x => (x.Parent!.Tags!.Contains("c") ? x.Parent!.Age : x.Age) == 60, full: true, empty: false);
        Answers(x => (x.Parent!.Age > 1 ? x.Parent!.Name : x.Name) == null, full: false, empty: true);
        Answers(x => x.Parent!.Tags!.Contains("c") | x.Age == 0, full: true, empty: true);
        Answers(x => x.Parent!.Tags!.Contains("c") & x.Age == 0, full: false, empty: false);
        Answers(x => x.Parent!.Name + x.Parent!.Age == "Bia60", full: true, empty: false);
        Answers(x => (object)x.Parent!.Age is int, full: true, empty: false);
    }

    [Test]
    public void A_long_path_reads_each_step_once()
    {
        // Each step written twice (is it null, read it) would double the work of the step before: 2^40 reads here.
        var row = Expression.Parameter(typeof(Row), "x");
        Expression path = row;
        for (var step = 0; step < 40; step++)
        {
            path = Expression.Property(path, nameof(Row.Parent));
        }

        var predicate = Expression.Lambda<Func<Row, bool>>(
            Expression.Equal(Expression.Property(path, nameof(Row.Name)), Expression.Constant("Ana")), row);
        var watch = Stopwatch.StartNew();
        var answer = Task.Run(() => predicate.WithNullGuards().Compile()(Full));

        Assert.That(answer.Wait(TimeSpan.FromSeconds(10)), Is.True, "the guarded path never finished compiling");
        Assert.That(answer.Result, Is.False);
        TestContext.Out.WriteLine(watch.Elapsed);
    }

    [Test]
    public void A_selector_reads_a_missing_value_as_its_default()
    {
        Expression<Func<Row, int>> key = x => x.Parent!.Age;
        Expression<Func<Row, object>> shape = x => new { x.Parent!.Age, x.Parent!.Name };
        Expression<Func<Row, int[]>> array = x => new[] { x.Parent!.Age, x.Age };

        Assert.That(((Func<Row, int>)NullGuards.Apply(key).Compile())(Empty), Is.Zero);
        Assert.That(((Func<Row, object>)NullGuards.Apply(shape).Compile())(Empty), Is.EqualTo(new { Age = 0, Name = (string?)null }));
        Assert.That(((Func<Row, int[]>)NullGuards.Apply(array).Compile())(Empty), Is.EqualTo(new[] { 0, 0 }));
    }
}
