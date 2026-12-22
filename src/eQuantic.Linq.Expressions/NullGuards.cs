using System.Collections;
using System.Linq.Expressions;
using System.Reflection;
using eQuantic.Linq.Expressions.Conversion;

namespace eQuantic.Linq.Expressions;

/// <summary>
/// Rewrites predicates with C# <c>?.</c>-style null propagation for in-memory execution: every
/// member access, instance call, array access or sequence operator over something that may be null
/// (anything deeper than the lambda parameter) is guarded, value results are lifted to
/// <see cref="Nullable{T}"/>, and a boolean body coalesces to <see langword="false"/>. A nullable value
/// keeps its own members: <c>HasValue</c> answers, and <c>Value</c> is missing when it has none. Relational
/// providers translate nulls natively and should receive the unguarded tree.
/// </summary>
public static class NullGuards
{
    /// <summary>Applies null propagation to a typed predicate.</summary>
    /// <typeparam name="T">Root entity type.</typeparam>
    /// <param name="predicate">Predicate to guard.</param>
    public static Expression<Func<T, bool>> Apply<T>(Expression<Func<T, bool>> predicate) =>
        (Expression<Func<T, bool>>)Apply((LambdaExpression)predicate);

    /// <summary>Applies null propagation to any lambda (sort keys, selectors, predicates).</summary>
    /// <param name="lambda">Lambda to guard.</param>
    public static LambdaExpression Apply(LambdaExpression lambda)
    {
        if (lambda is null)
        {
            throw new ArgumentNullException(nameof(lambda));
        }

        // A null array is an empty span to C# 14 and an error to the operator it is written as, which is then guarded.
        var body = new Rewriter().Visit(SpanRewriter.Rewrite(lambda.Body))!;

        // Lifted boolean predicates coalesce to false; other lifted results keep their lifted type
        // unless the delegate demands the original (then we fall back to default(T)).
        if (body.Type != lambda.ReturnType)
        {
            body = lambda.ReturnType == typeof(bool) && body.Type == typeof(bool?)
                ? Expression.Coalesce(body, Expression.Constant(false))
                : Expression.Coalesce(body, Expression.Default(lambda.ReturnType));
        }

        return Expression.Lambda(lambda.Type, body, lambda.Name, lambda.TailCall, lambda.Parameters);
    }

    /// <summary>
    /// What a node may turn into is its own type or, once a value may be missing, that type lifted. Each step of a path is
    /// held in a variable and read once: written twice (is it null, read it), a path would double with every step.
    /// </summary>
    private sealed class Rewriter : ExpressionVisitor
    {
        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Expression is null)
            {
                return node;
            }

            var receiver = Visit(node.Expression)!;
            if (IsNullable(node.Expression.Type))
            {
                return node.Member.Name == nameof(Nullable<int>.Value) ? receiver : Expression.MakeMemberAccess(receiver, node.Member);
            }

            return Read(receiver, held => Expression.MakeMemberAccess(held, node.Member));
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            var parameters = Definition(node.Method).GetParameters();
            if (node.Object is null)
            {
                // The sequence operators refuse a null sequence. Any other static method, an extension included, may have
                // been written to take one.
                var isOperator = node.Method.DeclaringType == typeof(Enumerable) || node.Method.DeclaringType == typeof(Queryable);
                return WithValues(node.Arguments, index => isOperator && IsSequence(parameters[index].ParameterType),
                    arguments => Expression.Call(node.Method, arguments));
            }

            var receiver = Visit(node.Object)!;
            Expression Call(Expression held) => WithValues(node.Arguments, index => IsTextRefusingNull(node.Method, parameters[index]),
                arguments => Expression.Call(held, node.Method, arguments));

            return IsNullable(node.Object.Type) ? Call(receiver) : Read(receiver, Call);
        }

        protected override Expression VisitIndex(IndexExpression node) =>
            Read(Visit(node.Object)!, held => WithValues(node.Arguments, _ => false, arguments => Expression.MakeIndex(held, node.Indexer, arguments)));

        protected override Expression VisitInvocation(InvocationExpression node) =>
            WithValues(node.Arguments, _ => false, arguments => node.Update(Visit(node.Expression)!, arguments));

        protected override Expression VisitBinary(BinaryExpression node)
        {
            var left = Visit(node.Left)!;
            if (node.NodeType == ExpressionType.ArrayIndex)
            {
                return Read(left, held => WithValues([node.Right], _ => false, index => Expression.ArrayIndex(held, index[0])));
            }

            var right = Visit(node.Right)!;
            if (left.Type == node.Left.Type && right.Type == node.Right.Type)
            {
                return node.Update(left, node.Conversion, right);
            }

            // Two-valued logic: a missing test is one that did not pass.
            if (node.Type == typeof(bool) && node.Left.Type == typeof(bool)
                && node.NodeType is ExpressionType.AndAlso or ExpressionType.OrElse or ExpressionType.And or ExpressionType.Or)
            {
                return node.Update(OrDefault(left, typeof(bool)), node.Conversion, OrDefault(right, typeof(bool)));
            }

            if (node.NodeType == ExpressionType.Coalesce)
            {
                return node.Conversion is null
                    ? Expression.Coalesce(left, right)
                    : node.Update(left, node.Conversion, OrDefault(right, node.Right.Type));
            }

            // Both lifted, so a comparison with a missing value answers as `?.` would.
            return Expression.MakeBinary(node.NodeType, Lift(left), Lift(right), node.IsLiftedToNull, node.Method);
        }

        protected override Expression VisitUnary(UnaryExpression node)
        {
            var operand = Visit(node.Operand)!;
            switch (node.NodeType)
            {
                case ExpressionType.ArrayLength:
                    return Read(operand, Expression.ArrayLength);
                case ExpressionType.Not when node.Type == typeof(bool):
                    return node.Update(OrDefault(operand, node.Operand.Type));
                case ExpressionType.Convert or ExpressionType.ConvertChecked when IsMissable(node, operand):
                    return Expression.MakeUnary(node.NodeType, operand, Lifted(node.Type), node.Method);
                default:
                    return node.Update(operand);
            }
        }

        protected override Expression VisitConditional(ConditionalExpression node)
        {
            var test = OrDefault(Visit(node.Test)!, typeof(bool));
            var (then, otherwise) = (Visit(node.IfTrue)!, Visit(node.IfFalse)!);
            return then.Type == node.IfTrue.Type && otherwise.Type == node.IfFalse.Type
                ? node.Update(test, then, otherwise)
                : Expression.Condition(test, Lift(then), Lift(otherwise));
        }

        protected override Expression VisitLambda<T>(Expression<T> node) =>
            node.Update(OrDefault(Visit(node.Body)!, node.Body.Type), node.Parameters);

        // A value made of a missing one is missing. An object is made all the same, with the default in its place: it is
        // what a projection returns.
        protected override Expression VisitNew(NewExpression node) => node.Type.IsValueType
            ? WithValues(node.Arguments, _ => false, node.Update)
            : node.Update(OrDefaults(node.Arguments));

        protected override Expression VisitMemberInit(MemberInitExpression node) =>
            node.Update(node.NewExpression.Update(OrDefaults(node.NewExpression.Arguments)), Visit(node.Bindings, VisitMemberBinding));

        protected override Expression VisitListInit(ListInitExpression node) =>
            node.Update(node.NewExpression.Update(OrDefaults(node.NewExpression.Arguments)), Visit(node.Initializers, VisitElementInit));

        protected override MemberAssignment VisitMemberAssignment(MemberAssignment node) =>
            node.Update(OrDefault(Visit(node.Expression)!, node.Expression.Type));

        protected override ElementInit VisitElementInit(ElementInit node) => node.Update(OrDefaults(node.Arguments));

        protected override Expression VisitNewArray(NewArrayExpression node) => node.Update(OrDefaults(node.Expressions));

        /// <summary>Reads something off a receiver, which makes the answer missing when the receiver is.</summary>
        private static Expression Read(Expression receiver, Func<Expression, Expression> read) =>
            CanBeNull(receiver) ? Hold(receiver, read) : read(receiver);

        /// <summary>Uses the values of a node's operands, which makes the answer missing when one of them is.</summary>
        private Expression WithValues(IReadOnlyList<Expression> operands, Func<int, bool> refusesNull,
            Func<IReadOnlyList<Expression>, Expression> use)
        {
            var values = new Expression[operands.Count];
            return From(0);

            Expression From(int index)
            {
                if (index == operands.Count)
                {
                    return use(values);
                }

                var value = Visit(operands[index])!;
                if (value.Type != operands[index].Type && IsNullable(value.Type) || refusesNull(index) && CanBeNull(value))
                {
                    return Hold(value, held =>
                    {
                        values[index] = held;
                        return From(index + 1);
                    });
                }

                values[index] = value;
                return From(index + 1);
            }
        }

        private static Expression Hold(Expression value, Func<Expression, Expression> use)
        {
            var held = Expression.Variable(value.Type);
            var nullable = IsNullable(held.Type);
            var used = use(nullable ? Expression.Property(held, nameof(Nullable<int>.Value)) : held);
            if (PartialEvaluator.IsByRefLike(used.Type))
            {
                // A span is never missing, and has no lifted form.
                return use(value);
            }

            var result = Lift(used);
            Expression present = nullable
                ? Expression.Property(held, nameof(Nullable<int>.HasValue))
                : Expression.ReferenceNotEqual(held, Expression.Constant(null, held.Type));
            return Expression.Block(result.Type, [held], Expression.Assign(held, value),
                Expression.Condition(present, result, Expression.Default(result.Type)));
        }

        private Expression[] OrDefaults(IEnumerable<Expression> operands) =>
            operands.Select(operand => OrDefault(Visit(operand)!, operand.Type)).ToArray();

        private static Expression OrDefault(Expression expression, Type type) =>
            expression.Type != type && Nullable.GetUnderlyingType(expression.Type) == type
                ? Expression.Coalesce(expression, Expression.Default(type))
                : expression;

        private static Expression Lift(Expression expression) =>
            Lifted(expression.Type) is var lifted && lifted == expression.Type ? expression : Expression.Convert(expression, lifted);

        private static Type Lifted(Type type) =>
            type.IsValueType && !IsNullable(type) ? typeof(Nullable<>).MakeGenericType(type) : type;

        /// <summary>Whether a conversion to a value type has nothing to convert when its operand is null.</summary>
        private static bool IsMissable(UnaryExpression conversion, Expression operand) =>
            conversion.Type.IsValueType && !IsNullable(conversion.Type)
            && (IsNullable(operand.Type) || (!operand.Type.IsValueType && conversion.Method is null && CanBeNull(operand)));

        private static bool CanBeNull(Expression expression) =>
            (!expression.Type.IsValueType || IsNullable(expression.Type))
            && expression is not (ParameterExpression or ConstantExpression { Value: not null } or NewExpression or MemberInitExpression
                or ListInitExpression or NewArrayExpression or LambdaExpression or UnaryExpression { NodeType: ExpressionType.Quote });

        /// <summary>
        /// Whether a method of text throws when it is given null here. Comparing takes one, <c>Split</c> takes no separator,
        /// and <c>Replace</c> removes the text it was to put something in place of.
        /// </summary>
        private static bool IsTextRefusingNull(MethodInfo method, ParameterInfo parameter) =>
            method.DeclaringType == typeof(string) && parameter.ParameterType == typeof(string)
            && method.Name switch
            {
                nameof(string.Equals) or nameof(string.CompareTo) or nameof(string.Split) => false,
                nameof(string.Replace) => parameter.Position == 0,
                _ => true,
            };

        private static bool IsSequence(Type type) => type != typeof(string) && typeof(IEnumerable).IsAssignableFrom(type);

        private static bool IsNullable(Type type) => Nullable.GetUnderlyingType(type) is not null;

        private static MethodInfo Definition(MethodInfo method) => method.IsGenericMethod ? method.GetGenericMethodDefinition() : method;
    }
}
