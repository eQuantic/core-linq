using System.Linq.Expressions;
using eQuantic.Linq.Expressions.Tests.TestModel;

namespace eQuantic.Linq.Expressions.Tests;

/// <summary>What a JSON payload can and cannot ask of a strict serializer.</summary>
[TestFixture]
public class StrictPayloadTests
{
    public class Vault
    {
        public int Id { get; set; }
        public List<int> Numbers { get; set; } = [1];
        public HashSet<int> Marks { get; set; } = [1];
        public int Rank { get; private set; }
        public readonly int Floor;
        public Order Order { get; private set; } = new();
        public List<int> Codes { get; } = [];
        public bool IsOpen() => Id > 0;
        private string Secret { get; set; } = "top";
        private bool Wipe() => true;

        public static Expression<Func<Vault, bool>> ReadsSecret => x => x.Secret == "top";
        public static Expression<Func<Vault, bool>> CallsWipe => x => x.Wipe();
        public static Expression<Func<Vault, Vault>> SetsRank => x => new Vault { Rank = 9 };
    }

    private static readonly ExpressionSerializer Strict = ExpressionSerializer.CreateSecure(typeof(Vault), typeof(Order));

    private static void Refuses(LambdaExpression lambda, string what)
    {
        var json = ExpressionSerializer.Default.ToJson(lambda);
        Assert.That(() => ExpressionSerializer.Default.FromJson(json), Throws.Nothing, $"{what}: the payload itself is sound");
        Assert.That(() => Strict.FromJson(json), Throws.InstanceOf<ExpressionSerializationException>(), what);
    }

    [Test]
    public void Members_that_are_not_public()
    {
        Refuses(Vault.ReadsSecret, "a private property");
        Refuses(Vault.CallsWipe, "a private method");
        Refuses(Vault.SetsRank, "a private setter");
    }

    [Test]
    public void A_member_that_can_only_be_read_is_not_set_and_what_it_holds_can_be_filled()
    {
        var x = Expression.Parameter(typeof(Vault), "x");
        Refuses(Expression.Lambda<Func<Vault, Vault>>(Expression.MemberInit(Expression.New(typeof(Vault)),
            Expression.Bind(typeof(Vault).GetField(nameof(Vault.Floor))!, Expression.Constant(9))), x), "a readonly field");

        Expression<Func<Vault, Vault>> fills = v => new Vault { Id = 1, Order = { Id = v.Id }, Codes = { 1, 2 } };
        var made = ((Expression<Func<Vault, Vault>>)Strict.FromJson(ExpressionSerializer.Default.ToJson(fills))).Compile()(new Vault { Id = 7 });
        Assert.That((made.Order.Id, made.Codes.Count), Is.EqualTo((7, 2)));
    }

    [Test]
    public void The_casings_of_a_method_are_not_remembered()
    {
        var json = ExpressionSerializer.Default.ToJson((Expression<Func<string, bool>>)(x => x.EndsWith("zz")));
        Assert.That(json, Does.Contain("\"EndsWith\""));
        foreach (var name in new[] { "endsWith", "ENDSWITH", "eNDSwITH" })
        {
            Assert.That(() => Strict.FromJson(json.Replace("\"EndsWith\"", $"\"{name}\"")), Throws.Nothing, "any casing is read");
        }

        var remembered = (System.Collections.IDictionary)typeof(ExpressionSerializer).Assembly
            .GetType("eQuantic.Linq.Expressions.Runtime.ReflectionCache", throwOnError: true)!
            .GetField("ResolvedMethods", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
        Assert.That(remembered.Keys.Cast<string>().Where(key => key.Contains("::endsWith") || key.Contains("::ENDSWITH") || key.Contains("::eNDSwITH")), Is.Empty);
    }

    [Test]
    public void The_type_system()
    {
        Refuses((Expression<Func<Vault, bool>>)(x => x.GetType() == null), "GetType");
    }

    [Test]
    public void Calls_that_change_what_they_are_called_on()
    {
        Refuses((Expression<Func<Vault, bool>>)(x => x.Numbers.Remove(1)), "List.Remove");
        Refuses((Expression<Func<Vault, bool>>)(x => x.Marks.Add(2)), "HashSet.Add");
        Refuses((Expression<Action<Vault>>)(x => x.Numbers.Clear()), "List.Clear");
    }

    [Test]
    public void Statements_and_assignments()
    {
        var x = Expression.Parameter(typeof(Vault), "x");
        var forever = Expression.Label(typeof(bool), "never");
        Refuses(Expression.Lambda<Func<Vault, bool>>(Expression.Loop(Expression.Default(typeof(int)), forever), x), "a loop");
        Refuses(Expression.Lambda<Func<Vault, int>>(Expression.Assign(Expression.Property(x, nameof(Vault.Id)), Expression.Constant(9)), x), "an assignment");
        Refuses(Expression.Lambda<Func<Vault, int>>(Expression.PostIncrementAssign(Expression.Property(x, nameof(Vault.Id))), x), "an increment");
    }

    [Test]
    public void A_block_that_assigns_only_its_own_variables_is_accepted()
    {
        // What a null-guarded expression is written as.
        var guarded = ((Expression<Func<Vault, bool>>)(x => x.Numbers.Contains(1))).WithNullGuards();
        Assert.That(guarded.ToString(), Does.Contain("{"), "the fixture is a block");
        var read = (Expression<Func<Vault, bool>>)Strict.FromJson(ExpressionSerializer.Default.ToJson(guarded));
        Assert.That(read.Compile()(new Vault()), Is.True);
        Assert.That(read.Compile()(new Vault { Numbers = null! }), Is.False);
    }

    [Test]
    public void A_host_can_accept_statements_again()
    {
        var x = Expression.Parameter(typeof(Vault), "x");
        var json = ExpressionSerializer.Default.ToJson(Expression.Lambda<Func<Vault, int>>(
            Expression.Assign(Expression.Property(x, nameof(Vault.Id)), Expression.Constant(9)), x));
        var serializer = ExpressionSerializer.CreateSecure([typeof(Vault)], null, options => options.AllowStatements = true);
        Assert.That(() => serializer.FromJson(json), Throws.Nothing);
    }

    [Test]
    public void What_a_filter_is_made_of_is_accepted()
    {
        int[] ids = [1, 3];
        foreach (var lambda in new LambdaExpression[]
                 {
                     (Expression<Func<Vault, bool>>)(x => x.Id > 1 && x.Numbers.Contains(1) && x.IsOpen()),
                     (Expression<Func<Vault, bool>>)(x => ids.Contains(x.Id) || x.Numbers.Any(n => n > 1)),
                     (Expression<Func<Vault, bool>>)(x => new List<int> { 1, x.Id }.Contains(1)),
                     (Expression<Func<Vault, object>>)(x => new { x.Id, Many = x.Numbers.Count > 1 }),
                     (Expression<Func<Vault, string>>)(x => x.Id.ToString() + "a"),
                 })
        {
            Assert.That(() => Strict.FromJson(Strict.ToJson(lambda)), Throws.Nothing, lambda.ToString());
        }
    }
}
