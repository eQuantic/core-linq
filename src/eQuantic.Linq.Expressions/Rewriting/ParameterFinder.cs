using System.Linq.Expressions;

namespace eQuantic.Linq.Expressions.Rewriting;

/// <summary>Whether an expression reads a parameter it does not declare: any of them, or one in particular.</summary>
internal sealed class ParameterFinder : ScopedExpressionVisitor
{
    private readonly ParameterExpression? _parameter;
    private bool _found;

    private ParameterFinder(ParameterExpression? parameter)
    {
        _parameter = parameter;
    }

    public static bool Reads(Expression expression, ParameterExpression? parameter = null)
    {
        var finder = new ParameterFinder(parameter);
        finder.Visit(expression);
        return finder._found;
    }

    public override Expression? Visit(Expression? node) => _found ? node : base.Visit(node);

    protected override Expression VisitFree(ParameterExpression node)
    {
        _found |= _parameter is null || node == _parameter;
        return node;
    }
}
