using System.Linq.Expressions;
using System.Reflection;
using eQuantic.Linq.Expressions.Rewriting;

namespace eQuantic.Linq.Expressions.Conversion;

/// <summary>
/// Puts the <see cref="Enumerable"/> operator back where C# 14 bound an array to a span
/// (<c>array.Contains(value)</c> is <c>MemoryExtensions.Contains(ReadOnlySpan&lt;T&gt;, T)</c> there). No LINQ provider
/// translates a span, no strict reader accepts its type, and the same line under C# 13 is the operator itself.
/// </summary>
internal sealed class SpanRewriter : ExpressionVisitor
{
    private static readonly MethodInfo[] Operators =
    [
        .. typeof(Enumerable).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => method.Name is nameof(Enumerable.Contains) or nameof(Enumerable.SequenceEqual)),
    ];

    private readonly bool _evaluatedNext;

    private SpanRewriter(bool evaluatedNext)
    {
        _evaluatedNext = evaluatedNext;
    }

    /// <summary>Rewrites every span operator that has a sequence one.</summary>
    /// <param name="expression">Expression to rewrite.</param>
    /// <param name="evaluatedNext">
    /// Whether what reads no parameter is evaluated right after. An array that is null is an empty span, and an error to
    /// the sequence operator, so one that is known by then is written as the empty array it stood for.
    /// </param>
    public static Expression Rewrite(Expression expression, bool evaluatedNext = false) =>
        new SpanRewriter(evaluatedNext).Visit(expression)!;

    // A node of another library is opened only when it can be: the converter says what it does with the others.
    protected override Expression VisitExtension(Expression node) =>
        node.NodeType == ExpressionType.Extension && node.CanReduce ? base.VisitExtension(node) : node;

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        var visited = (MethodCallExpression)base.VisitMethodCall(node);
        if (visited.Method.DeclaringType?.FullName != "System.MemoryExtensions" || !visited.Method.IsGenericMethod)
        {
            return visited;
        }

        var element = visited.Method.GetGenericArguments();
        if (element.Length != 1)
        {
            return visited;
        }

        var sequence = typeof(IEnumerable<>).MakeGenericType(element[0]);
        var arguments = visited.Arguments.Select(argument => Sequence(argument, sequence)).ToArray();
        if (Array.IndexOf(arguments, null) >= 0)
        {
            return visited;
        }

        foreach (var candidate in Operators)
        {
            if (candidate.Name != visited.Method.Name || candidate.GetParameters().Length != arguments.Length)
            {
                continue;
            }

            var method = candidate.MakeGenericMethod(element);
            if (method.GetParameters().Zip(arguments, (parameter, argument) => parameter.ParameterType.IsAssignableFrom(argument!.Type)).All(fits => fits))
            {
                return Expression.Call(method, arguments!);
            }
        }

        return visited;
    }

    /// <summary>The array under a span, the argument itself when it is no span, or null for a span made some other way.</summary>
    private Expression? Sequence(Expression argument, Type sequence)
    {
        if (!IsSpan(argument.Type))
        {
            return argument;
        }

        var source = argument;
        while (IsSpan(source.Type))
        {
            switch (source)
            {
                case MethodCallExpression { Object: null, Method.Name: "op_Implicit", Arguments: { Count: 1 } operands }:
                    source = operands[0];
                    break;
                case UnaryExpression { NodeType: ExpressionType.Convert, Method.Name: "op_Implicit" } conversion:
                    source = conversion.Operand;
                    break;
                default:
                    return null;
            }
        }

        if (!sequence.IsAssignableFrom(source.Type))
        {
            return null;
        }

        return _evaluatedNext && source is not NewArrayExpression && source.Type.IsArray && !ParameterFinder.Reads(source)
            ? Expression.Coalesce(source, Expression.Constant(Array.CreateInstance(source.Type.GetElementType()!, 0), source.Type))
            : source;
    }

    private static bool IsSpan(Type type) =>
        type.IsGenericType && type.GetGenericTypeDefinition().FullName is "System.ReadOnlySpan`1" or "System.Span`1";
}
