using System.Linq.Expressions;

namespace eQuantic.Linq.Expressions.Rewriting;

/// <summary>Puts expressions in place of parameters, all of them at once, so two parameters can change places.</summary>
internal sealed class ParameterReplacer : ScopedExpressionVisitor
{
    private readonly IReadOnlyDictionary<ParameterExpression, Expression> _replacements;

    private ParameterReplacer(IReadOnlyDictionary<ParameterExpression, Expression> replacements)
    {
        _replacements = replacements;
    }

    public static Expression Replace(Expression body, ParameterExpression parameter, Expression replacement) =>
        Replace(body, new Dictionary<ParameterExpression, Expression> { [parameter] = replacement });

    public static Expression Replace(Expression body, IReadOnlyDictionary<ParameterExpression, Expression> replacements) =>
        new ParameterReplacer(replacements).Visit(body)!;

    protected override Expression VisitFree(ParameterExpression node) =>
        _replacements.TryGetValue(node, out var replacement) ? replacement : node;
}
