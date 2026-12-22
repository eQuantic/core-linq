using System.Linq.Expressions;
using eQuantic.Linq.Expressions.Tests.Support;
using eQuantic.Linq.Expressions.Tests.TestModel;

namespace eQuantic.Linq.Expressions.Tests;

/// <summary>
/// C# 14 reads <c>array.Contains(value)</c> over a span. No reader of a payload and no LINQ provider knows spans,
/// and the same line under C# 13 is a call to <see cref="Enumerable"/>: that is the one form written.
/// </summary>
[TestFixture]
public class SpanTests
{
    private static readonly string[] Names = ["Alice", "Carla"];

    private static MethodCallExpression Call(LambdaExpression lambda)
    {
        var serializer = Verify.Serializer();
        return (MethodCallExpression)((LambdaExpression)serializer.ToExpression(serializer.ToNode(lambda))).Body;
    }

    [Test]
    public void The_compiler_binds_an_array_to_a_span()
    {
        // The premise of the tests below: when it stops holding, they prove nothing.
        Expression<Func<Order, bool>> lambda = o => Names.Contains(o.Customer.Name);
        Assert.That(((MethodCallExpression)lambda.Body).Method.DeclaringType, Is.EqualTo(typeof(MemoryExtensions)));
    }

    [Test]
    public void Contains_over_an_array_has_one_form()
    {
        Expression<Func<Order, bool>> captured = o => Names.Contains(o.Customer.Name);
        Expression<Func<Order, bool>> inline = o => new[] { 1, 3 }.Contains(o.Id);
        Expression<Func<Order, bool>> classic = o => Enumerable.Contains(Names, o.Customer.Name);

        Assert.That(Call(captured).Method.DeclaringType, Is.EqualTo(typeof(Enumerable)));
        Assert.That(((ConstantExpression)Call(captured).Arguments[0]).Value, Is.EqualTo(Names));
        Assert.That(Call(inline).Method.DeclaringType, Is.EqualTo(typeof(Enumerable)));
        Assert.That(Verify.Serializer().ToJson(captured), Is.EqualTo(Verify.Serializer().ToJson(classic)));

        Verify.Executes(captured, TestData.Orders.Select(order => Verify.Args(order)).ToArray());
        Verify.Executes(inline, TestData.Orders.Select(order => Verify.Args(order)).ToArray());
    }

    [Test]
    public void An_array_that_is_null_holds_nothing()
    {
        // A null array is an empty span: the line answers false, where the sequence operator would throw.
        string[]? names = null;
        Expression<Func<Order, bool>> lambda = o => names!.Contains(o.Customer.Name);

        Assert.That(((ConstantExpression)Call(lambda).Arguments[0]).Value, Is.Empty);
        Verify.Executes(lambda, TestData.Orders.Select(order => Verify.Args(order)).ToArray());

        Expression<Func<Order, bool>> guard = o => names!.Contains("Alice") || o.Id == 1;
        Verify.Executes(guard, TestData.Orders.Select(order => Verify.Args(order)).ToArray());
    }

    [Test]
    public void Two_arrays_are_compared_the_same_way()
    {
        var wanted = new[] { "gift" };
        Expression<Func<Order, bool>> lambda = o => o.Notes!.Split(new[] { ' ' }).SequenceEqual(wanted);

        Assert.That(((MethodCallExpression)lambda.Body).Method.DeclaringType, Is.EqualTo(typeof(MemoryExtensions)));
        Assert.That(Call(lambda).Method.DeclaringType, Is.EqualTo(typeof(Enumerable)));
        Verify.Executes(lambda, TestData.Orders.Where(o => o.Notes is not null).Select(order => Verify.Args(order)).ToArray());
    }

    [Test]
    public void It_does_not_depend_on_evaluating_the_captured_values()
    {
        var serializer = Verify.Serializer(o => o.EnablePartialEvaluation = false);
        Expression<Func<Order, bool>> lambda = o => new[] { 1, 3 }.Contains(o.Id);

        var call = (MethodCallExpression)((LambdaExpression)serializer.ToExpression(serializer.ToNode(lambda))).Body;
        Assert.That(call.Method.DeclaringType, Is.EqualTo(typeof(Enumerable)));
    }

    [Test]
    public void A_strict_reader_takes_what_a_strict_writer_wrote()
    {
        var secure = ExpressionSerializer.CreateSecure(typeof(Order), typeof(Customer));
        Expression<Func<Order, bool>> lambda = o => Names.Contains(o.Customer.Name);

        var fromJson = secure.FromJson<Func<Order, bool>>(secure.ToJson(lambda));
        var fromModel = secure.ToModel<Order, bool>(lambda).ToPredicate(secure);

        Assert.That(TestData.OrdersQuery.Where(fromJson).Select(o => o.Id), Is.EqualTo(TestData.OrdersQuery.Where(lambda).Select(o => o.Id)));
        Assert.That(TestData.OrdersQuery.Where(fromModel).Select(o => o.Id), Is.EqualTo(TestData.OrdersQuery.Where(lambda).Select(o => o.Id)));
    }

    [Test]
    public void A_payload_that_carries_the_span_form_is_still_read()
    {
        // What 3.7.1 wrote for `o => new[] { 1, 3 }.Contains(o.Id)`.
        var json = File.ReadAllText(Path.Combine(TestContext.CurrentContext.TestDirectory, "Payloads", "span-contains-3.7.1.json"));
        var predicate = Verify.Serializer().FromJson<Func<Order, bool>>(json);

        Assert.That(TestData.OrdersQuery.AsEnumerable().Where(predicate.Compile()).Select(o => o.Id), Is.EqualTo(new[] { 1, 3 }));
    }
}
