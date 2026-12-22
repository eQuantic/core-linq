using System.Linq.Expressions;
using eQuantic.Linq.Expressions.Comparison;
using eQuantic.Linq.Expressions.Tests.TestModel;

namespace eQuantic.Linq.Expressions.Tests;

/// <summary>The rewriting the libraries around this one build their own translations with.</summary>
[TestFixture]
public class RewritingTests
{
    private static Expression<Func<Order, T>> Of<T>(Expression<Func<Order, T>> lambda) => lambda;

    // ---------------------------------------------------------------- parameters

    [Test]
    public void A_predicate_moves_onto_a_member()
    {
        Expression<Func<Customer, bool>> named = c => c.Name == "Ana" && c.Email != null;
        var customer = Of(o => o.Customer);

        var moved = Expression.Lambda<Func<Order, bool>>(named.Body.ReplaceParameter(named.Parameters[0], customer.Body), customer.Parameters);
        var expected = Of(o => o.Customer.Name == "Ana" && o.Customer.Email != null);

        Assert.That(ExpressionEqualityComparer.Instance.Equals(moved, expected), Is.True, moved.ToString());
        Assert.That(ExpressionEqualityComparer.Instance.Equals(named.Inline(customer.Body), expected.Body.ReplaceParameter(expected.Parameters[0], customer.Parameters[0])), Is.True);
    }

    [Test]
    public void Two_parameters_change_places()
    {
        Expression<Func<int, int, bool>> less = (a, b) => a < b;
        var exchanged = less.Body.ReplaceParameters(new Dictionary<ParameterExpression, Expression>
        {
            [less.Parameters[0]] = less.Parameters[1],
            [less.Parameters[1]] = less.Parameters[0],
        });

        Assert.That(exchanged.ToString(), Is.EqualTo("(b < a)"));
        Assert.That(less.Inline(Expression.Constant(1), Expression.Constant(2)).ToString(), Is.EqualTo("(1 < 2)"));
    }

    [Test]
    public void A_replacement_keeps_what_a_nested_lambda_declares()
    {
        var x = Expression.Parameter(typeof(int), "x");
        // x + (x => x)(2): the inner x is another variable that happens to be the same object.
        var inner = Expression.Lambda<Func<int, int>>(x, x);
        var body = Expression.Add(x, Expression.Invoke(inner, Expression.Constant(2)));

        var replaced = body.ReplaceParameter(x, Expression.Constant(10));

        Assert.That(Expression.Lambda<Func<int>>(replaced).Compile()(), Is.EqualTo(12));
    }

    [Test]
    public void A_replacement_of_another_type_is_refused_where_it_is_made()
    {
        Expression<Func<Customer, string>> name = c => c.Name;
        Assert.Throws<ArgumentException>(() => name.Body.ReplaceParameter(name.Parameters[0], Expression.Constant(1)));
        Assert.Throws<ArgumentException>(() => name.Inline());
    }

    [Test]
    public void Whether_a_parameter_is_read()
    {
        var any = Of(o => o.Items.Any(i => i.Price > 1m));
        var call = (MethodCallExpression)any.Body;
        var inner = (LambdaExpression)call.Arguments[1];

        Assert.That(any.Body.ReadsParameter(any.Parameters[0]), Is.True);
        Assert.That(any.Body.ReadsParameter(), Is.True);
        Assert.That(inner.Body.ReadsParameter(any.Parameters[0]), Is.False);
        Assert.That(inner.Body.ReadsParameter(), Is.True, "outside its lambda, i is read");
        Assert.That(inner.ReadsParameter(), Is.False, "inside, the lambda declares it");
        Assert.That(any.ReadsParameter(), Is.False);

        var wanted = "Ana";
        Assert.That(Of(o => wanted).Body.ReadsParameter(), Is.False);
    }

    // ---------------------------------------------------------------- members

    private static string Reads<T>(Expression<Func<Order, T>> lambda)
    {
        var reads = lambda.GetMemberReads();
        return string.Join(", ", reads.Select(read => read.Path)) + (reads.ReadsWhole ? " + whole" : string.Empty);
    }

    [Test]
    public void The_members_read_off_a_parameter()
    {
        var other = new Order();
        Assert.Multiple(() =>
        {
            Assert.That(Reads(x => x.Customer.Name == "a" && x.Total > 1 && x.Customer.Name != "b"), Is.EqualTo("Customer.Name, Total"));
            Assert.That(Reads(x => x.Customer == null || x.Customer.Name == "a"), Is.EqualTo("Customer, Customer.Name"));
            Assert.That(Reads(x => x.Items.Any(i => i.Price > x.Total)), Is.EqualTo("Items, Total"));
            Assert.That(Reads(x => x.DeliveredAt!.Value.Year), Is.EqualTo("DeliveredAt.Value.Year"));
            Assert.That(Reads(x => x.Priority), Is.EqualTo("Priority"));
            Assert.That(Reads(x => new { x.Id, Name = x.Customer.Name.ToUpper() }), Is.EqualTo("Id, Customer.Name"));
            Assert.That(Reads(x => ((object)x.Customer).ToString()), Is.EqualTo("Customer"));
            Assert.That(Reads(x => ((Customer)(object)x.Customer).Name), Is.EqualTo("Customer.Name"), "a cast is not a step");
            Assert.That(Reads(x => (x.Customer as object as Customer)!.Name), Is.EqualTo("Customer.Name"));
            Assert.That(Reads(x => x), Is.EqualTo(" + whole"));
            Assert.That(Reads(x => x.Equals(other) || x.Id == 1), Is.EqualTo("Id + whole"));
            Assert.That(Reads(x => other.Id + DateTime.UtcNow.Year), Is.EqualTo(string.Empty), "neither the row nor a parameter");
        });
    }

    [Test]
    public void A_read_says_which_members_it_goes_through()
    {
        var read = Of(x => x.Customer.Name).GetMemberReads().Single();

        Assert.That(read.Members.Select(member => member.Name), Is.EqualTo(new[] { "Customer", "Name" }));
        Assert.That(read.Root.Name, Is.EqualTo("Customer"));
        Assert.That(read.Members[1].DeclaringType, Is.EqualTo(typeof(Customer)));
        Assert.That(read.ToString(), Is.EqualTo("Customer.Name"));
    }

    [Test]
    public void Members_of_the_parameter_asked_for_alone()
    {
        Expression<Func<Order, Customer, bool>> pair = (o, c) => o.Customer.Id == c.Id && c.IsVip;

        Assert.That(pair.Body.GetMemberReads(pair.Parameters[0]).Select(read => read.Path), Is.EqualTo(new[] { "Customer.Id" }));
        Assert.That(pair.Body.GetMemberReads(pair.Parameters[1]).Select(read => read.Path), Is.EqualTo(new[] { "Id", "IsVip" }));
        Assert.Throws<ArgumentException>(() => pair.GetMemberReads(), "a lambda of two parameters has to say which");
    }

    // ---------------------------------------------------------------- values and spans

    [Test]
    public void Ready_for_a_driver()
    {
        string[] names = ["Ana", "Bruno"];
        var evaluated = Of(x => names.Contains(x.Customer.Name)).EvaluateValues();

        var call = (MethodCallExpression)evaluated.Body;
        Assert.That(call.Method.DeclaringType, Is.EqualTo(typeof(Enumerable)));
        Assert.That(((ConstantExpression)call.Arguments[0]).Value, Is.SameAs(names));
        Assert.That(evaluated.Compile()(new Order { Customer = new Customer { Name = "Ana" } }), Is.True);
    }

    [Test]
    public void Values_are_evaluated_and_known_clauses_go()
    {
        Customer? wanted = null;
        var minimum = 10m;

        Assert.That(Of(x => (wanted == null || x.Customer.Name == wanted.Name) && x.Total > minimum * 2).EvaluateValues().ToString(),
            Is.EqualTo("x => (x.Total > 20)"));
        Assert.That(((Expression)Of(x => minimum).Body).EvaluateValues(), Is.InstanceOf<ConstantExpression>());

        // A lambda with no parameter stays a lambda.
        Expression<Func<decimal>> none = () => minimum;
        Assert.That(none.EvaluateValues().ToString(), Is.EqualTo("() => 10"));
    }

    private static class Store
    {
        /// <summary>What a driver declares for its translator to find: it has no value anywhere else.</summary>
        public static T Constant<T>(T value) => throw new InvalidOperationException($"{value} runs in the store alone.");
    }

    [Test]
    public void What_only_the_store_runs_stays_as_it_is_written()
    {
        string? wanted = null;
        var minimum = 5m;
        static bool Keep(Expression node) => node is MethodCallExpression call && call.Method.DeclaringType == typeof(Store);

        Assert.That(Of(x => (wanted == null || x.Customer.Name == wanted) && x.Total > Store.Constant(minimum + 1)).EvaluateValues(Keep).ToString(),
            Is.EqualTo("x => (x.Total > Constant(6))"), "what it is given is evaluated");
        Assert.That(Of(x => Store.Constant(true) || x.Total > minimum).EvaluateValues(Keep).ToString(),
            Is.EqualTo("x => (Constant(True) OrElse (x.Total > 5))"), "a clause that needs its value is not known");
        Assert.That(Of(x => (Store.Constant(wanted) ?? "a") == x.Customer.Name).EvaluateValues(Keep).ToString(),
            Is.EqualTo("x => ((Constant(null) ?? \"a\") == x.Customer.Name)"));
        Assert.Throws<ExpressionSerializationException>(() => Of(x => x.Total > Store.Constant(minimum)).EvaluateValues());
    }

    [Test]
    public void An_array_only_the_store_has_is_searched_as_it_is_written()
    {
        int[] ids = [1, 2];
        int[]? none = null;
        static bool Keep(Expression node) => node is MethodCallExpression call && call.Method.DeclaringType == typeof(Store);

        var kept = (MethodCallExpression)Of(x => Store.Constant(ids).Contains(x.Id)).EvaluateValues(Keep).Body;
        Assert.That(kept.Method.DeclaringType, Is.EqualTo(typeof(Enumerable)));
        Assert.That(kept.Arguments[0], Is.InstanceOf<MethodCallExpression>(), kept.ToString());

        var known = (MethodCallExpression)Of(x => none!.Contains(x.Id)).EvaluateValues(Keep).Body;
        Assert.That(((ConstantExpression)known.Arguments[0]).Value, Is.Empty, "a null array is still an empty span");
    }

    [Test]
    public void Spans_alone_keep_the_variable()
    {
        int[] ids = [1, 2];
        var rewritten = Of(x => ids.Contains(x.Id)).ReplaceSpans();

        Assert.That(((MethodCallExpression)rewritten.Body).Method.DeclaringType, Is.EqualTo(typeof(Enumerable)));
        Assert.That(((MethodCallExpression)rewritten.Body).Arguments[0], Is.InstanceOf<MemberExpression>(), "nothing was evaluated");
        Assert.That(((Expression)rewritten).ReplaceSpans(), Is.SameAs(rewritten), "nothing left to rewrite");
    }

    [Test]
    public void The_value_of_what_reads_no_parameter()
    {
        var order = new Order { Total = 5m };
        int[] ids = [3, 4];

        Assert.That(((Expression<Func<decimal>>)(() => order.Total + 1)).Body.GetValue(), Is.EqualTo(6m));
        Assert.That(((Expression<Func<bool>>)(() => ids.Any(id => id > 3))).Body.GetValue(), Is.True);
        Assert.That(((Expression<Func<List<int>>>)(() => new List<int> { 1, 2 })).Body.GetValue(), Is.EqualTo(new[] { 1, 2 }));
        Assert.That(((Expression<Func<bool>>)(() => ids.Contains(4))).Body.GetValue(), Is.True, "a span has a value too, once it is a sequence");
        Assert.That(Expression.Constant(null, typeof(string)).GetValue(), Is.Null);

        var lambda = Of(x => x.Total + 1);
        Assert.That(() => lambda.Body.GetValue(), Throws.ArgumentException.With.Message.Contains("x.Total"));
        Assert.That(((Func<Order, decimal>)lambda.GetValue()!)(order), Is.EqualTo(6m), "the value of a lambda is its delegate");
    }

    [Test]
    public void What_the_value_throws_comes_out_as_it_is()
    {
        Customer? none = null;
        Assert.Throws<NullReferenceException>(() => ((Expression<Func<string>>)(() => none!.Name)).Body.GetValue());
    }

    [Test]
    public void A_path_written_by_a_caller_reaches_public_members_alone()
    {
        Assert.That(MemberPathExtensions.ToSelector<Order>("customer.name").Body.ToString(), Is.EqualTo("x.Customer.Name"));
        Assert.Throws<TypeResolutionException>(() => MemberPathExtensions.ToSelector<QueryStringReachTests.Account>("secret"));
        Assert.Throws<TypeResolutionException>(() =>
            new[] { new QueryStringReachTests.Account() }.AsQueryable().OrderByPath("parent.secret"));
    }
}
