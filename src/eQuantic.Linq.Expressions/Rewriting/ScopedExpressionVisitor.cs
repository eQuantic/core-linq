using System.Linq.Expressions;

namespace eQuantic.Linq.Expressions.Rewriting;

/// <summary>
/// A visitor that knows which parameters belong to the expression itself (declared by a nested lambda, a block or a
/// catch) and which ones it reads from outside. Declarations are not visited: only reads are.
/// </summary>
internal abstract class ScopedExpressionVisitor : ExpressionVisitor
{
    private readonly List<ParameterExpression> _bound = [];

    /// <summary>A parameter read that no enclosing node of the expression declares.</summary>
    protected abstract Expression VisitFree(ParameterExpression node);

    /// <summary>Whether an enclosing node of the expression declares the parameter, at the point being visited.</summary>
    protected bool IsDeclared(ParameterExpression parameter) => _bound.Contains(parameter);

    protected sealed override Expression VisitParameter(ParameterExpression node) =>
        IsDeclared(node) ? node : VisitFree(node);

    protected override Expression VisitLambda<T>(Expression<T> node) =>
        Bound(node.Parameters, () => node.Update(Visit(node.Body)!, node.Parameters));

    protected override Expression VisitBlock(BlockExpression node) =>
        Bound(node.Variables, () => node.Update(node.Variables, Visit(node.Expressions)));

    protected override CatchBlock VisitCatchBlock(CatchBlock node) =>
        Bound(node.Variable is null ? [] : [node.Variable], () => node.Update(node.Variable, Visit(node.Filter), Visit(node.Body)!));

    private T Bound<T>(IReadOnlyCollection<ParameterExpression> parameters, Func<T> visit)
    {
        _bound.AddRange(parameters);
        try
        {
            return visit();
        }
        finally
        {
            _bound.RemoveRange(_bound.Count - parameters.Count, parameters.Count);
        }
    }
}
