using System.Collections;
using System.Linq.Expressions;
using eQuantic.Linq.Expressions.Rewriting;

namespace eQuantic.Linq.Expressions.Conversion;

/// <summary>
/// Funcletizer: evaluates every maximal sub-tree that does not depend on lambda parameters and replaces it
/// with a constant. This folds compiler-generated closures (<c>&lt;&gt;c__DisplayClass</c> captures, <c>this</c>
/// references) into serializable values while deliberately preserving structural nodes (object creation,
/// lambdas, quotes, statement trees) so the reconstructed expression keeps its shape.
/// <para>
/// A clause known this way decides as C# runs it: the operand of <c>&amp;&amp;</c>, <c>||</c>, <c>?:</c> or <c>??</c> that
/// would not run is not evaluated either, and what is left takes the operator's place
/// (<c>wanted == null || x.Name == wanted.Name</c> is <c>true</c> when <c>wanted</c> is null).
/// </para>
/// </summary>
internal static class PartialEvaluator
{
    /// <param name="expression">Expression to evaluate.</param>
    /// <param name="keep">Tells an expression that stays as it is written, with everything around it that needs its value.</param>
    public static Expression Eval(Expression expression, Func<Expression, bool>? keep = null)
    {
        expression = SpanRewriter.Rewrite(expression, evaluatedNext: source => KnownBeforeAnyRow.Is(source, keep));
        while (true)
        {
            var evaluator = new SubtreeEvaluator(new Nominator(keep).Nominate(expression), keep);
            expression = evaluator.Visit(expression)!;

            // What was around a clause that is gone may be known now too (`!(true || x.Paid)`).
            if (!evaluator.Folded)
            {
                return expression;
            }
        }
    }

    private static bool CanBeEvaluatedLocally(Expression expression)
    {
        switch (expression.NodeType)
        {
            case ExpressionType.Parameter:
            case ExpressionType.Lambda:
            case ExpressionType.Quote:
            case ExpressionType.Extension:
            case ExpressionType.Dynamic:
            case ExpressionType.Throw:

            // Object creation stays structural: remote providers depend on the shape and
            // per-evaluation instantiation semantics must be preserved.
            case ExpressionType.New:
            case ExpressionType.MemberInit:
            case ExpressionType.ListInit:
            case ExpressionType.NewArrayInit:
            case ExpressionType.NewArrayBounds:
            case ExpressionType.Default:

            // Statement/control-flow nodes are never folded.
            case ExpressionType.Block:
            case ExpressionType.Loop:
            case ExpressionType.Switch:
            case ExpressionType.Try:
            case ExpressionType.Label:
            case ExpressionType.Goto:
            case ExpressionType.DebugInfo:
            case ExpressionType.RuntimeVariables:

            // Assignments have side effects on variables in scope.
            case ExpressionType.Assign:
            case ExpressionType.AddAssign:
            case ExpressionType.AddAssignChecked:
            case ExpressionType.SubtractAssign:
            case ExpressionType.SubtractAssignChecked:
            case ExpressionType.MultiplyAssign:
            case ExpressionType.MultiplyAssignChecked:
            case ExpressionType.DivideAssign:
            case ExpressionType.ModuloAssign:
            case ExpressionType.AndAssign:
            case ExpressionType.OrAssign:
            case ExpressionType.ExclusiveOrAssign:
            case ExpressionType.LeftShiftAssign:
            case ExpressionType.RightShiftAssign:
            case ExpressionType.PowerAssign:
            case ExpressionType.PreIncrementAssign:
            case ExpressionType.PreDecrementAssign:
            case ExpressionType.PostIncrementAssign:
            case ExpressionType.PostDecrementAssign:
                return false;
        }

        // Queryable roots must survive as constants so they can be re-bound remotely.
        if (expression is ConstantExpression { Value: IQueryable })
        {
            return false;
        }

        // Query pipelines carry remote-execution semantics: no Queryable operator — including
        // scalar aggregates like Count()/Sum() — may be collapsed into its local result.
        if (expression is MethodCallExpression call
            && (call.Method.DeclaringType == typeof(Queryable) || typeof(IQueryable).IsAssignableFrom(call.Type)))
        {
            return false;
        }

        // Comparer references (StringComparer.OrdinalIgnoreCase, EqualityComparer<T>.Default, …)
        // must stay structural: folding them would produce constants with no portable value.
        if (IsComparerLike(expression.Type))
        {
            return false;
        }

        // ByRefLike types (Span<T>/ReadOnlySpan<T>) cannot be boxed to object, so Evaluate — which
        // boxes the folded value via Expression.Convert(node, typeof(object)) — would throw. This
        // surfaces when `array.Contains(x)` binds to MemoryExtensions.Contains(ReadOnlySpan<T>, T)
        // through an implicit array→span conversion (op_Implicit) whose node type is ReadOnlySpan<T>.
        // Keeping such nodes structural still folds their evaluable operands (e.g. a captured array).
        if (IsByRefLike(expression.Type))
        {
            return false;
        }

        return true;
    }

    internal static bool IsByRefLike(Type type)
    {
#if NETSTANDARD2_0
        // Type.IsByRefLike is unavailable on netstandard2.0. Ref-struct types carry a compiler-emitted
        // [IsByRefLikeAttribute] marker in metadata (declared on the generic definition, so it surfaces
        // for constructed types like ReadOnlySpan<int>); detect it by name without loading the attribute.
        foreach (var attribute in type.GetCustomAttributesData())
        {
            if (attribute.AttributeType.FullName == "System.Runtime.CompilerServices.IsByRefLikeAttribute")
            {
                return true;
            }
        }

        return false;
#else
        return type.IsByRefLike;
#endif
    }

    private static bool IsComparerLike(Type type) =>
        typeof(IComparer).IsAssignableFrom(type)
        || typeof(IEqualityComparer).IsAssignableFrom(type)
        || ImplementsGenericInterface(type, typeof(IComparer<>))
        || ImplementsGenericInterface(type, typeof(IEqualityComparer<>));

    private static bool ImplementsGenericInterface(Type type, Type definition)
    {
        if (type.IsInterface && type.IsGenericType && type.GetGenericTypeDefinition() == definition)
        {
            return true;
        }

        foreach (var contract in type.GetInterfaces())
        {
            if (contract.IsGenericType && contract.GetGenericTypeDefinition() == definition)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Bottom-up pass that marks every node whose whole sub-tree can be evaluated locally.</summary>
    private sealed class Nominator : ExpressionVisitor
    {
        private readonly HashSet<Expression> _candidates = [];
        private readonly Func<Expression, bool>? _keep;
        private bool _cannotBeEvaluated;

        public Nominator(Func<Expression, bool>? keep)
        {
            _keep = keep;
        }

        public HashSet<Expression> Nominate(Expression expression)
        {
            Visit(expression);
            return _candidates;
        }

        public override Expression? Visit(Expression? node)
        {
            if (node is null)
            {
                return null;
            }

            var saved = _cannotBeEvaluated;
            _cannotBeEvaluated = false;

            base.Visit(node);

            if (!_cannotBeEvaluated)
            {
                if (CanBeEvaluatedLocally(node) && _keep?.Invoke(node) != true)
                {
                    _candidates.Add(node);
                }
                else
                {
                    _cannotBeEvaluated = true;
                }
            }

            _cannotBeEvaluated |= saved;
            return node;
        }
    }

    /// <summary>
    /// Whether an expression has a value before any row is read, although it holds nodes that stay structural where they
    /// are written: <c>ids.Any(id => id > 3)</c>, a comparer, an object created on the spot.
    /// </summary>
    private sealed class KnownBeforeAnyRow : ScopedExpressionVisitor
    {
        private readonly Func<Expression, bool>? _keep;
        private bool _known = true;

        private KnownBeforeAnyRow(Func<Expression, bool>? keep)
        {
            _keep = keep;
        }

        public static bool Is(Expression expression, Func<Expression, bool>? keep)
        {
            var visitor = new KnownBeforeAnyRow(keep);
            visitor.Visit(expression);
            return visitor._known;
        }

        public override Expression? Visit(Expression? node)
        {
            if (node is null || !_known)
            {
                return node;
            }

            _known = _keep?.Invoke(node) != true && node.NodeType switch
            {
                ExpressionType.Parameter or ExpressionType.Lambda or ExpressionType.Quote or ExpressionType.New or ExpressionType.MemberInit
                    or ExpressionType.ListInit or ExpressionType.NewArrayInit or ExpressionType.NewArrayBounds or ExpressionType.Default =>
                    !IsByRefLike(node.Type),
                _ => CanBeEvaluatedLocally(node) || IsComparerLike(node.Type),
            };
            return _known ? base.Visit(node) : node;
        }

        protected override Expression VisitFree(ParameterExpression node)
        {
            _known = false;
            return node;
        }
    }

    /// <summary>
    /// Top-down pass that replaces maximal nominated sub-trees with their evaluated constants, and the operators whose
    /// first operand turned out to be one with what C# would go on to run.
    /// </summary>
    private sealed class SubtreeEvaluator : ExpressionVisitor
    {
        private readonly HashSet<Expression> _candidates;
        private readonly Func<Expression, bool>? _keep;

        public SubtreeEvaluator(HashSet<Expression> candidates, Func<Expression, bool>? keep)
        {
            _candidates = candidates;
            _keep = keep;
        }

        /// <summary>Whether an operator gave its place to one of its operands.</summary>
        public bool Folded { get; private set; }

        public override Expression? Visit(Expression? node)
        {
            if (node is null)
            {
                return null;
            }

            if (_candidates.Contains(node))
            {
                return Evaluate(node);
            }

            return base.Visit(node);
        }

        protected override Expression VisitBinary(BinaryExpression node)
        {
            if (node.NodeType == ExpressionType.Coalesce)
            {
                return VisitCoalesce(node);
            }

            // Two-valued logic only: a lifted operator goes on after a null, and one with a method of its own is that method.
            if (node.Type != typeof(bool) || node.Left.Type != typeof(bool) || node.Method is not null)
            {
                return base.VisitBinary(node);
            }

            bool neutral;
            switch (node.NodeType)
            {
                case ExpressionType.AndAlso or ExpressionType.And:
                    neutral = true;
                    break;
                case ExpressionType.OrElse or ExpressionType.Or:
                    neutral = false;
                    break;
                default:
                    return base.VisitBinary(node);
            }

            var left = VisitFirst(node.Left);
            if (left is ConstantExpression { Value: bool known })
            {
                if (known == neutral)
                {
                    return Fold(Visit(node.Right)!);
                }

                if (node.NodeType is ExpressionType.AndAlso or ExpressionType.OrElse)
                {
                    return Fold(left);
                }
            }

            // The left operand reads the row and runs first, whatever the right one is: it stays, and only a right operand
            // that changes nothing goes.
            var right = Visit(node.Right)!;
            return right is ConstantExpression { Value: bool last } && last == neutral
                ? Fold(left)
                : node.Update(left, node.Conversion, right);
        }

        protected override Expression VisitConditional(ConditionalExpression node)
        {
            var test = VisitFirst(node.Test);
            return test is ConstantExpression { Value: bool known } && node.Type != typeof(void)
                ? Fold(As(Visit(known ? node.IfTrue : node.IfFalse)!, node.Type))
                : node.Update(test, Visit(node.IfTrue)!, Visit(node.IfFalse)!);
        }

        private Expression VisitCoalesce(BinaryExpression node)
        {
            var left = VisitFirst(node.Left);
            if (left is not ConstantExpression known)
            {
                return node.Update(left, node.Conversion, Visit(node.Right)!);
            }

            if (known.Value is null)
            {
                return Fold(As(Visit(node.Right)!, node.Type));
            }

            if (node.Conversion is not { } conversion)
            {
                return Fold(Expression.Constant(known.Value, node.Type));
            }

            var value = Expression.Constant(known.Value, conversion.Parameters[0].Type);
            return Fold(As(Eval(ParameterReplacer.Replace(conversion.Body, conversion.Parameters[0], value), _keep), node.Type));
        }

        /// <summary>The operand C# runs first, as a constant when no row is needed to know it.</summary>
        private Expression VisitFirst(Expression operand) =>
            !_candidates.Contains(operand) && KnownBeforeAnyRow.Is(operand, _keep) ? Evaluate(operand) : Visit(operand)!;

        private Expression Fold(Expression left)
        {
            Folded = true;
            return left;
        }

        private static Expression As(Expression expression, Type type) =>
            expression.Type == type ? expression : Expression.Convert(expression, type);

        private static Expression Evaluate(Expression node)
        {
            if (node.NodeType == ExpressionType.Constant || node.Type == typeof(void))
            {
                return node;
            }

            try
            {
                var lambda = Expression.Lambda<Func<object?>>(Expression.Convert(node, typeof(object)));
#if NETSTANDARD2_0
                var factory = lambda.Compile();
#else
                // One-shot evaluation: the interpreter avoids paying JIT compilation per folded sub-tree.
                var factory = lambda.Compile(preferInterpretation: true);
#endif
                return Expression.Constant(factory(), node.Type);
            }
            catch (Exception exception) when (exception is not ExpressionSerializationException)
            {
                throw new ExpressionSerializationException(
                    $"Failed to locally evaluate sub-expression '{node}'. " +
                    "Disable partial evaluation or remove the failing captured value.",
                    exception);
            }
        }
    }
}
