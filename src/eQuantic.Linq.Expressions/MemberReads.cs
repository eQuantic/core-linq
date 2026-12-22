using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using eQuantic.Linq.Expressions.Rewriting;

namespace eQuantic.Linq.Expressions;

/// <summary>One chain of members an expression reads off a parameter (<c>x.Customer.Name</c>).</summary>
public sealed class MemberRead
{
    internal MemberRead(IReadOnlyList<MemberInfo> members)
    {
        Members = members;
        Path = string.Join(".", members.Select(member => member.Name));
    }

    /// <summary>The properties and fields gone through, from the parameter on. Casts between them are not steps.</summary>
    public IReadOnlyList<MemberInfo> Members { get; }

    /// <summary>The member read off the parameter itself (<c>Customer</c>).</summary>
    public MemberInfo Root => Members[0];

    /// <summary>The dotted path (<c>Customer.Name</c>).</summary>
    public string Path { get; }

    /// <inheritdoc />
    public override string ToString() => Path;
}

/// <summary>What an expression reads off a parameter: each chain of members once, in the order they first appear.</summary>
public sealed class MemberReads : IReadOnlyList<MemberRead>
{
    private readonly IReadOnlyList<MemberRead> _reads;

    private MemberReads(IReadOnlyList<MemberRead> reads, bool readsWhole)
    {
        _reads = reads;
        ReadsWhole = readsWhole;
    }

    /// <summary>
    /// Whether the parameter is also used as it is (<c>x =&gt; x</c>, <c>x.IsLate()</c>, <c>Check(x)</c>), so the list
    /// does not say everything that may be read.
    /// </summary>
    public bool ReadsWhole { get; }

    /// <inheritdoc />
    public int Count => _reads.Count;

    /// <inheritdoc />
    public MemberRead this[int index] => _reads[index];

    /// <inheritdoc />
    public IEnumerator<MemberRead> GetEnumerator() => _reads.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal static MemberReads Of(Expression expression, ParameterExpression parameter)
    {
        var collector = new Collector(parameter);
        collector.Visit(expression);
        return new MemberReads(collector.Reads, collector.ReadsWhole);
    }

    private sealed class Collector(ParameterExpression parameter) : ScopedExpressionVisitor
    {
        public List<MemberRead> Reads { get; } = [];

        public bool ReadsWhole { get; private set; }

        protected override Expression VisitMember(MemberExpression node)
        {
            var members = new List<MemberInfo>();
            Expression? current = node;
            while (current is MemberExpression member)
            {
                members.Add(member.Member);
                current = WithoutCasts(member.Expression);
            }

            if (current != parameter || IsDeclared(parameter))
            {
                return base.VisitMember(node);
            }

            members.Reverse();
            if (!Reads.Any(read => read.Members.SequenceEqual(members)))
            {
                Reads.Add(new MemberRead(members));
            }

            return node;
        }

        protected override Expression VisitFree(ParameterExpression node)
        {
            ReadsWhole |= node == parameter;
            return node;
        }

        private static Expression? WithoutCasts(Expression? expression)
        {
            while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs } cast)
            {
                expression = cast.Operand;
            }

            return expression;
        }
    }
}
