using System.Linq.Expressions;
using eQuantic.Linq.Expressions.Nodes;
using eQuantic.Linq.Web;
using eQuantic.Linq.Web.Specification;

namespace eQuantic.Linq.Expressions.Tests;

/// <summary>
/// What a caller reaches through a query string: the public members of what is queried, and methods that only compute.
/// Every refusal holds with the default options and with a strict serializer, wherever the text is accepted.
/// </summary>
[TestFixture]
public class QueryStringReachTests
{
    public class Account
    {
        private readonly List<string> _log = [];

        // The usual pair: a private field a camelCase query must not take for the property.
        private string name = "field";

        public string Name { get => name; set => name = value; }
        public decimal Total { get; set; }
        public DateTime? At { get; set; }
        public List<string> Tags { get; set; } = ["vip"];
        public HashSet<string> Marks { get; set; } = ["a"];
        public string[] Codes { get; set; } = ["x"];
        public Dictionary<string, string> Attributes { get; set; } = new() { ["tier"] = "gold" };
        public List<Entry> Entries { get; set; } = [new Entry { Amount = 5m }];
        public Account? Parent { get; set; }
        public string Sealed { private get; set; } = "sealed";
        public Kind Kind { get; set; } = Kind.Some;

        private string Secret { get; set; } = "top";
        internal string Hash { get; set; } = "hash";
        protected string Inner { get; set; } = "inner";

        public IReadOnlyList<string> Log() => _log;
        public bool Close() => Done("close");
        public bool IsLate() => Total > 10m;
        public bool IsOver(decimal limit) => Total > limit;
        private bool Wipe() => Done("wipe");
        private bool Done(string what)
        {
            _log.Add(what);
            return true;
        }

        internal static void Use(Account account) => _ = account.Secret + account.Wipe();
    }

    public class Entry
    {
        public decimal Amount { get; set; }
        internal decimal Cost { get; set; } = 1m;
    }

    public enum Kind
    {
        None,
        Some,
        Other,
    }

    private static readonly Dictionary<string, Func<QueryStringOptions>> Hosts = new()
    {
        ["default"] = () => new QueryStringOptions(),
        ["strict"] = () => new QueryStringOptions().UseStrictSerializer(typeof(Account), typeof(Entry), typeof(Kind)),
    };

    private static IEnumerable<string> HostNames => Hosts.Keys;

    private static List<Account> Run(string filter, Account account, QueryStringOptions options) =>
        new[] { account }.AsQueryable().WhereQueryString(filter, options).ToList();

    private static readonly string[] Refused =
    [
        // members that are not public
        "secret:sw(t)", "hash:sw(h)", "inner:sw(i)", "sealed:sw(s)", "parent.secret:sw(t)", "entries.any(cost:gt(0)):eq(true)", "entries.sum(cost):gt(0)",
        // methods that do something, or that belong to the entity
        "close():eq(true)", "wipe():eq(true)", "isLate():eq(true)", "log().count:gte(0)", "toString():ct(a)",
        "tags.remove(vip):eq(true)", "marks.add(b):eq(true)", "attributes.remove(tier):eq(true)", "marks.removeWhere(x):gt(0)",
        // the process
        "getType().assembly.location:ct(a)", "getType().name:eq(Account)", "name.getType().name:eq(String)", "memberwiseClone():neq(null)",
        // memory a caller sizes
        "name.padLeft(100000000).length:gt(5)", "name.padRight(100000000).length:gt(5)", "total.toString(N999999999).length:gt(5)",
        "name.replace(a,aaaaaaaaaa).replace(a,aaaaaaaaaa).length:gt(5)", "name.insert(0,aaaa).length:gt(5)",
        // a static member read as if it belonged to the row
        "name.empty:eq(a)",
    ];

    [Test]
    public void A_filter_is_refused(
        [ValueSource(nameof(HostNames))] string host, [ValueSource(nameof(Refused))] string filter)
    {
        var options = Hosts[host]();
        var account = new Account { Name = "Ana" };

        Assert.Throws<TypeResolutionException>(() => Run(filter, account, options));
        Assert.Throws<TypeResolutionException>(() => EntityQuery.Parse<Account>($"filter={Uri.EscapeDataString(filter)}", options));
        Assert.Throws<TypeResolutionException>(() => new QueryStringSpecification<Account>(filter, options).SatisfiedBy());
        Assert.Throws<TypeResolutionException>(() =>
            new QueryFilterCollection<Account>([QueryFilter.ParseModel<Account>(filter)]).ToPredicate(options));
        Assert.That(account.Log(), Is.Empty, "a method ran");
        Assert.That(account.Tags, Is.EqualTo(new[] { "vip" }));
    }

    [Test]
    public void A_sort_and_a_projection_are_refused_too([ValueSource(nameof(HostNames))] string host)
    {
        var options = Hosts[host]();
        var accounts = new[] { new Account() }.AsQueryable();
        foreach (var path in new[] { "secret", "hash", "close()", "wipe()", "getType().name", "name.padLeft(100000000)", "parent.secret" })
        {
            Assert.Throws<TypeResolutionException>(() => accounts.OrderByQueryString(path, options), $"orderBy={path}");
            Assert.Throws<TypeResolutionException>(() => accounts.SelectQueryString(path, options), $"select={path}");
            Assert.Throws<TypeResolutionException>(() => EntityQuery.Parse<Account>($"orderBy={path}", options), $"orderBy={path}");
            Assert.Throws<TypeResolutionException>(() => EntityQuery.Parse<Account>($"select={path}", options), $"select={path}");
        }
    }

    [Test]
    public void What_is_not_public_answers_as_what_does_not_exist()
    {
        // The two answers differing would tell a caller which private names exist.
        string Message(string name) => Assert.Throws<TypeResolutionException>(() => QueryFilter.Parse<Account>($"{name}:eq(a)"))!.Message;

        Assert.That(Message("secret"), Is.EqualTo(Message("nothing").Replace("nothing", "secret")));
        Assert.That(Message("wipe()"), Is.EqualTo(Message("nothing()").Replace("nothing", "wipe")));
        Assert.That(Message("close()"), Is.EqualTo(Message("nothing()").Replace("nothing", "close")));
    }

    [TestCase("name:eq(Ana)")]
    [TestCase("name.toLower():ct(an)")]
    [TestCase("name.toUpperInvariant().trim():eq(ANA)")]
    [TestCase("name.substring(0,2):eq(An)")]
    [TestCase("name.length:eq(3)")]
    [TestCase("name.indexOf(a):eq(2)")]
    [TestCase("name.split(n,None).length:eq(2)")]
    [TestCase("name:sw(A),name:ew(a),name:nct(z)")]
    [TestCase("total:gt(15),total.toString():eq(20)")]
    [TestCase("at.value.year:eq(2026)")]
    [TestCase("at.value.date:lt(2027-01-01)")]
    [TestCase("at.value.addDays(1).month:eq(2)")]
    [TestCase("at.hasValue:eq(true)")]
    [TestCase("tags:ct(vip)")]
    [TestCase("tags.contains(vip):eq(true)")]
    [TestCase("tags.count:eq(1),tags.count():eq(1)")]
    [TestCase("tags.indexOf(vip):eq(0)")]
    [TestCase("marks:ct(a)")]
    [TestCase("codes:ct(x),codes.first():eq(x)")]
    [TestCase("attributes.containsKey(tier):eq(true)")]
    [TestCase("entries:any(amount:gt(1))")]
    [TestCase("entries.sum(amount):eq(5),entries.max(amount):eq(5),entries.count(amount:gt(1)):eq(1)")]
    [TestCase("entries.first().amount:eq(5)")]
    [TestCase("entries.longCount():eq(1),entries.elementAt(0).amount:eq(5),entries.single().amount:eq(5)")]
    [TestCase("entries.lastOrDefault().amount:eq(5),entries.singleOrDefault().amount:eq(5),entries.elementAtOrDefault(0).amount:eq(5)")]
    [TestCase("tags.distinct().count():eq(1),tags.skip(1).count():eq(0),tags.take(1).count():eq(1)")]
    [TestCase("name.remove(1):eq(A),name.trimStart().trimEnd():eq(Ana),name.startsWith(A):eq(true),name.endsWith(a):eq(true)")]
    [TestCase("name.equals(Ana):eq(true),name.compareTo(Ana):eq(0),name.lastIndexOf(a):eq(2)")]
    [TestCase("attributes.containsValue(gold):eq(true),attributes.get_Item(tier):eq(gold)")]
    [TestCase("kind:in(Some|Other),kind:neq(None)")]
    [TestCase("kind.toString():eq(Some)")]
    public void What_only_computes_is_applied(string filter)
    {
        foreach (var host in Hosts.Values)
        {
            var account = new Account { Name = "Ana", Total = 20m, At = new DateTime(2026, 1, 31) };
            Assert.That(Run(filter, account, host()), Has.Count.EqualTo(1), filter);
        }
    }

    [Test]
    public void A_host_allows_a_method_of_its_own()
    {
        foreach (var host in Hosts.Values)
        {
            var options = host().AllowMethods(typeof(Account), nameof(Account.IsLate), nameof(Account.IsOver));
            Assert.That(Run("isLate():eq(true),isOver(15):eq(true)", new Account { Total = 20m }, options), Has.Count.EqualTo(1));
            Assert.That(Run("isLate():eq(true)", new Account { Total = 2m }, options), Is.Empty);
            Assert.Throws<TypeResolutionException>(() => Run("close():eq(true)", new Account(), options));
        }

        // One of the framework's, for a host that wants it.
        var replacing = new QueryStringOptions().AllowMethods(typeof(string), nameof(string.Replace));
        Assert.That(Run("name.replace(-,x):eq(axb)", new Account { Name = "a-b" }, replacing), Has.Count.EqualTo(1));
    }

    [Test]
    public void A_bound_sort_is_resolved_by_the_options_of_the_host()
    {
        Assert.That(QuerySortCollection<Account>.TryParse("isLate():desc,name", null, out var sorts), Is.True);
        Assert.Throws<TypeResolutionException>(() => sorts!.ToSorts());
        Assert.Throws<TypeResolutionException>(() => _ = sorts![0].KeySelector);

        foreach (var host in Hosts.Values)
        {
            var resolved = sorts!.ToSorts(host().AllowMethods(typeof(Account), nameof(Account.IsLate)));
            Assert.That(resolved.Select(sort => (sort.Path, sort.Direction)),
                Is.EqualTo(new[] { ("isLate()", SortDirection.Descending), ("name", SortDirection.Ascending) }));
            Assert.That(resolved[0].KeySelector.Compile().DynamicInvoke(new Account { Total = 20m }), Is.True);
            Assert.Throws<TypeResolutionException>(() => sorts!.ToSorts(host()));
        }
    }

    [Test]
    public void Allowing_what_is_not_there_is_refused_at_once()
    {
        var options = new QueryStringOptions();
        Assert.Throws<ArgumentException>(() => options.AllowMethods(typeof(Account), "Wipe"));
        Assert.Throws<ArgumentException>(() => options.AllowMethods(typeof(Account), "Nothing"));
    }

    [Test]
    public void The_methods_of_a_configured_holder_were_allowed_by_the_host()
    {
        var serializer = new ExpressionSerializer();
        serializer.Options.ExtensionMethodTypes.Add(typeof(TestModel.StringDomainExtensions));
        var options = new QueryStringOptions { Serializer = serializer };

        Assert.That(Run("name.containsIgnoreCase(AN):eq(true)", new Account { Name = "Ana" }, options), Has.Count.EqualTo(1));
    }

    [Test]
    public void Nested_paths_are_as_limited_as_nested_filters()
    {
        var nested = string.Concat(Enumerable.Repeat("entries.sum(", 5000)) + "amount" + new string(')', 5000) + ":gt(1)";
        Assert.Throws<QueryStringParseException>(() => QueryFilter.Parse<Account>(nested));
    }

    [Test]
    public void A_payload_of_trusted_transport_still_reaches_everything()
    {
        // The default serializer writes any lambda, a private member included, and reads it back.
        var parameter = Expression.Parameter(typeof(Account), "x");
        var secret = Expression.Lambda<Func<Account, bool>>(
            Expression.Equal(Expression.Property(parameter, typeof(Account).GetProperty("Secret", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!),
                Expression.Constant("top")), parameter);
        var field = Expression.Lambda<Func<Account, bool>>(
            Expression.Equal(Expression.Field(parameter, "name"), Expression.Constant("field")), parameter);

        foreach (var lambda in new[] { secret, field })
        {
            var serializer = new ExpressionSerializer();
            Assert.That(serializer.FromJson<Func<Account, bool>>(serializer.ToJson(lambda)).Compile()(new Account()), Is.True);
            var model = serializer.ToModel<Account, bool>(lambda);
            Assert.That(serializer.ToPredicate(serializer.ModelFromJson<Account>(serializer.ToJson(model))).Compile()(new Account()), Is.True);
        }
    }

    [Test]
    public void A_camel_case_name_is_the_property_and_not_its_field()
    {
        var body = (BinaryExpression)QueryFilter.Parse<Account>("name:eq(a)").Body;
        Assert.That(((MemberExpression)body.Left).Member.Name, Is.EqualTo("Name"));

        // A payload written by hand reads the same way.
        var model = new ExpressionSerializer().ModelFromJson<Account>(
            """{"body":{"$type":"binary","nodeType":"Equal","left":{"$type":"member","member":{"name":"name"},"expression":{"$type":"parameter","name":"x"}},"right":{"$type":"constant","value":"a"}}}""");
        var left = (MemberExpression)((BinaryExpression)model.ToPredicate().Body).Left;
        Assert.That(left.Member.Name, Is.EqualTo("Name"));
    }

    [Test]
    public void The_names_callers_ask_for_are_not_kept()
    {
        void Ask(int from, int count)
        {
            for (var index = from; index < from + count; index++)
            {
                var name = $"nothing{index}";
                Assert.Throws<TypeResolutionException>(() => QueryFilter.Parse<Account>($"{name}:eq(a)"));
            }
        }

        Ask(0, 200);
        var before = GC.GetTotalMemory(forceFullCollection: true);
        Ask(1000, 20_000);
        var kept = GC.GetTotalMemory(forceFullCollection: true) - before;
        Assert.That(kept, Is.LessThan(500_000), "20 000 unknown names stayed in memory");
    }
}
