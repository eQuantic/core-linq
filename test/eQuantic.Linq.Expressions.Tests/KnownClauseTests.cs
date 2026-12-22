using System.Linq.Expressions;
using eQuantic.Linq.Expressions.Tests.Support;
using eQuantic.Linq.Expressions.Tests.TestModel;

namespace eQuantic.Linq.Expressions.Tests;

/// <summary>
/// A clause that is known before any row is read decides as C# runs it: the operand that would not run is
/// neither evaluated nor written, so the usual optional filter survives the value it guards being null.
/// </summary>
[TestFixture]
public class KnownClauseTests
{
    /// <summary>The body as it is written, and the proof that it answers what the compiled original does for every row.</summary>
    private static string Written(LambdaExpression predicate)
    {
        var serializer = Verify.Serializer();
        var body = ((LambdaExpression)serializer.ToExpression(serializer.ToNode(predicate))).Body;
        Verify.Executes(predicate, TestData.Orders.Select(order => Verify.Args(order)).ToArray());
        return body.ToString();
    }

    private static string Of(Expression<Func<Order, bool>> predicate) => Written(predicate);

    [Test]
    public void A_captured_null_guards_its_own_members()
    {
        Customer? wanted = null;
        Assert.That(Of(o => wanted == null || o.Customer.Name == wanted.Name), Is.EqualTo("True"));
        Assert.That(Of(o => wanted != null && o.Customer.Name == wanted.Name), Is.EqualTo("False"));
        Assert.That(Of(o => o.Id > 2 && (wanted == null || o.Customer.Name == wanted.Name)), Is.EqualTo("(o.Id > 2)"));
        Assert.That(Of(o => o.Id > 2 || (wanted != null && o.Customer.Name == wanted.Name)), Is.EqualTo("(o.Id > 2)"));

        wanted = new Customer { Name = "Alice" };
        Assert.That(Of(o => wanted == null || o.Customer.Name == wanted.Name), Is.EqualTo("(o.Customer.Name == \"Alice\")"));
        Assert.That(Of(o => wanted != null && o.Customer.Name == wanted.Name), Is.EqualTo("(o.Customer.Name == \"Alice\")"));
    }

    [Test]
    public void A_nullable_value_guards_its_own_value()
    {
        int? max = null;
        Assert.That(Of(o => !max.HasValue || o.Id <= max.Value), Is.EqualTo("True"));
        Assert.That(Of(o => max == null || o.Id <= max), Is.EqualTo("True"));

        max = 2;
        Assert.That(Of(o => !max.HasValue || o.Id <= max.Value), Is.EqualTo("(o.Id <= 2)"));
    }

    [Test]
    public void An_empty_list_guards_its_own_membership()
    {
        int[]? ids = null;
        Assert.That(Of(o => ids == null || ids.Length == 0 || ids.Contains(o.Id)), Is.EqualTo("True"));

        ids = [];
        Assert.That(Of(o => !ids.Any() || ids.Contains(o.Id)), Is.EqualTo("True"));

        ids = [1, 3];
        Assert.That(Of(o => ids == null || ids.Length == 0 || ids.Contains(o.Id)), Does.Contain("Contains").And.Contain("o.Id"));
        // Known through the list itself, whichever Contains the compiler bound.
        Assert.That(Of(o => ids.Contains(1) || o.Id == 4), Is.EqualTo("True"));
    }

    [Test]
    public void A_choice_writes_the_branch_that_runs()
    {
        Customer? wanted = null;
        Assert.That(Of(o => wanted == null ? o.Id > 2 : o.Customer.Name == wanted.Name), Is.EqualTo("(o.Id > 2)"));

        wanted = new Customer { Name = "Bruno" };
        Assert.That(Of(o => wanted == null ? o.Id > 2 : o.Customer.Name == wanted.Name), Is.EqualTo("(o.Customer.Name == \"Bruno\")"));

        // The two branches have the choice's type, not their own.
        object? first = null;
        Expression<Func<Order, object>> chosen = o => first == null ? o.Customer : (object)o.Items;
        Assert.That(Verify.RoundTrip(chosen).Body.Type, Is.EqualTo(typeof(object)));
    }

    [Test]
    public void A_fallback_writes_what_is_left()
    {
        string? name = null;
        Customer? wanted = null;
        Assert.That(Of(o => o.Customer.Name == (name ?? o.Notes)), Is.EqualTo("(o.Customer.Name == o.Notes)"));

        name = "Alice";
        Assert.That(Of(o => o.Customer.Name == (name ?? wanted!.Name + o.Notes)), Is.EqualTo("(o.Customer.Name == \"Alice\")"));

        int? top = null;
        Assert.That(Of(o => o.Priority < (top ?? o.Id)), Is.EqualTo("(o.Priority < o.Id)"));
        top = 3;
        Assert.That(Of(o => o.Priority < (top ?? o.Id)), Is.EqualTo("(o.Priority < 3)"));

        // The fallback has a wider type, so the compiler converts the value on its way out.
        Assert.That(Of(o => o.Total < (top ?? o.Total + 1m)), Is.EqualTo("(o.Total < 3)"));
        top = null;
        Assert.That(Of(o => o.Total < (top ?? o.Total + 1m)), Is.EqualTo("(o.Total < (o.Total + 1))"));
    }

    [Test]
    public void The_seeds_of_a_composed_predicate_leave_no_trace()
    {
        Assert.That(Written(PredicateBuilder.True<Order>().AndAlso(o => o.Id > 2)), Is.EqualTo("(o.Id > 2)").Or.EqualTo("(_.Id > 2)"));
        Assert.That(Written(PredicateBuilder.False<Order>().OrElse(o => o.Id > 2)), Is.EqualTo("(o.Id > 2)").Or.EqualTo("(_.Id > 2)"));
    }

    [Test]
    public void A_row_that_runs_first_still_runs()
    {
        // C# reads the row before it meets the known operand, and that read may throw: only what follows it goes.
        var all = true;
        var none = false;
        Assert.That(Of(o => o.Id > 2 || all), Is.EqualTo("((o.Id > 2) OrElse True)"));
        Assert.That(Of(o => o.Id > 2 && none), Is.EqualTo("((o.Id > 2) AndAlso False)"));
        Assert.That(Of(o => o.Id > 2 && all), Is.EqualTo("(o.Id > 2)"));
        Assert.That(Of(o => o.Id > 2 || none), Is.EqualTo("(o.Id > 2)"));
    }

    [Test]
    public void What_surrounds_a_clause_that_is_gone_is_read_again()
    {
        Customer? wanted = null;
        Assert.That(Of(o => !(wanted == null || o.Customer.Name == wanted.Name)), Is.EqualTo("False"));
        Assert.That(Of(o => o.Id > 2 && !(wanted != null && o.Customer.Name == wanted.Name)), Is.EqualTo("(o.Id > 2)"));
        Assert.That(Of(o => (wanted == null ? 2 : o.Customer.Age) < o.Id), Is.EqualTo("(2 < o.Id)"));
    }

    [Test]
    public void A_guard_that_needs_a_lambda_or_a_comparer_is_known_too()
    {
        string[] names = ["alice"];
        var since = new DateTime(2026, 1, 1);
        Assert.That(Of(o => !names.Any(n => n.StartsWith("z")) || o.Id == 1), Is.EqualTo("True"));
        Assert.That(Of(o => !names.Contains("ALICE", StringComparer.OrdinalIgnoreCase) || o.Id == 1), Is.EqualTo("(o.Id == 1)"));
        Assert.That(Of(o => new DateTime(2020, 1, 1) > since || o.Id == 1), Is.EqualTo("(o.Id == 1)"));

        // It reads the row through the lambda, so nothing is known before one.
        Assert.That(Of(o => names.Any(n => n == o.Customer.Name) || o.Id == 1), Does.StartWith("("));
        Assert.That(Of(o => names.Any(n => n == o.Customer.Name) || o.Id == 1), Does.Contain("OrElse (o.Id == 1)"));
    }

    [Test]
    public void The_operators_that_run_both_sides_lose_only_what_changes_nothing()
    {
        var all = true;
        var none = false;
        Assert.That(Of(o => all & o.Id > 2), Is.EqualTo("(o.Id > 2)"));
        Assert.That(Of(o => none | o.Id > 2), Is.EqualTo("(o.Id > 2)"));
        Assert.That(Of(o => none & o.Id > 2), Is.EqualTo("(False And (o.Id > 2))"));
        Assert.That(Of(o => all | o.Id > 2), Is.EqualTo("(True Or (o.Id > 2))"));
    }

    [Test]
    public void A_remote_query_is_never_run_to_know_a_guard()
    {
        var orders = TestData.OrdersQuery;
        Expression<Func<Order, bool>> predicate = o => orders.Any() && o.Id > 2;

        var body = (BinaryExpression)((LambdaExpression)eQuantic.Linq.Expressions.Conversion.PartialEvaluator.Eval(predicate)).Body;
        Assert.That(body.Left, Is.InstanceOf<MethodCallExpression>());
    }

    [Test]
    public void Three_valued_operators_are_left_alone()
    {
        bool? unknown = null;
        var yes = Expression.Constant(true, typeof(bool?));
        var parameter = Expression.Parameter(typeof(Order), "o");
        var id = Expression.Convert(Expression.GreaterThan(Expression.Property(parameter, nameof(Order.Id)), Expression.Constant(2)), typeof(bool?));
        foreach (var body in new[]
                 {
                     Expression.AndAlso(Expression.Constant(unknown, typeof(bool?)), id), Expression.OrElse(yes, id),
                     Expression.AndAlso(id, yes),
                 })
        {
            Verify.Executes(Expression.Lambda<Func<Order, bool?>>(body, parameter),
                TestData.Orders.Select(order => Verify.Args(order)).ToArray());
        }
    }

    [Test]
    public void A_branch_that_does_run_still_fails_with_its_reason()
    {
        Customer? wanted = null;
        var serializer = Verify.Serializer();

        var failure = Assert.Throws<ExpressionSerializationException>(() =>
            serializer.ToNode((Expression<Func<Order, bool>>)(o => o.Customer.Name == wanted!.Name)));
        Assert.That(failure!.Message, Does.Contain("Failed to locally evaluate"));
        Assert.That(failure.InnerException, Is.InstanceOf<NullReferenceException>());

        Assert.Throws<ExpressionSerializationException>(() =>
            serializer.ToNode((Expression<Func<Order, bool>>)(o => wanted != null || o.Customer.Name == wanted!.Name)));
    }

    [Test]
    public void A_nested_condition_is_read_the_same_way()
    {
        Customer? wanted = null;
        Assert.That(Of(o => o.Items.Any(i => wanted == null || i.Product == wanted.Name)), Is.EqualTo("o.Items.Any(i => True)"));

        var model = Verify.Serializer().ToModel<Order, bool>(o => wanted == null || o.Customer.Name == wanted.Name);
        Assert.That(TestData.OrdersQuery.Where(model.ToPredicate(Verify.Serializer())).Count(), Is.EqualTo(TestData.Orders.Count));
    }
}
