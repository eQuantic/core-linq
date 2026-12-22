using System.Linq.Expressions;
using System.Reflection;
using eQuantic.Linq.Expressions.Conversion;
using eQuantic.Linq.Expressions.Rewriting;

namespace eQuantic.Linq.Expressions;

/// <summary>
/// The rewriting a library writes when it translates expressions of its own: putting an expression in place of a
/// parameter, telling what an expression reads, and evaluating what it does not. A parameter that a nested lambda, a
/// block or a <c>catch</c> declares belongs to it, and is neither replaced nor counted as read.
/// </summary>
public static class RewritingExtensions
{
    // ---------------------------------------------------------------- parameters

    /// <summary>Puts an expression in place of a parameter.</summary>
    /// <param name="expression">Expression to rewrite, usually the body of a lambda.</param>
    /// <param name="parameter">Parameter to replace.</param>
    /// <param name="replacement">What takes its place, of the parameter's type or one that derives from it.</param>
    public static Expression ReplaceParameter(this Expression expression, ParameterExpression parameter, Expression replacement)
    {
        NotNull(parameter, nameof(parameter));
        NotNull(replacement, nameof(replacement));
        return ReplaceParameters(expression, new Dictionary<ParameterExpression, Expression> { [parameter] = replacement });
    }

    /// <summary>Puts expressions in place of several parameters, all at once, so two of them can change places.</summary>
    /// <param name="expression">Expression to rewrite, usually the body of a lambda.</param>
    /// <param name="replacements">What takes the place of each parameter.</param>
    public static Expression ReplaceParameters(this Expression expression, IReadOnlyDictionary<ParameterExpression, Expression> replacements)
    {
        NotNull(expression, nameof(expression));
        NotNull(replacements, nameof(replacements));
        foreach (var pair in replacements)
        {
            if (!pair.Key.Type.IsAssignableFrom(pair.Value.Type))
            {
                throw new ArgumentException(
                    $"'{pair.Value}' is a '{pair.Value.Type}' and cannot take the place of the parameter '{pair.Key.Name}', a '{pair.Key.Type}'.",
                    nameof(replacements));
            }
        }

        return ParameterReplacer.Replace(expression, replacements);
    }

    /// <summary>
    /// The body of a lambda with its arguments written in: <c>c =&gt; c.Name</c> over <c>o.Customer</c> is
    /// <c>o.Customer.Name</c>. LINQ providers translate it, as they do not an <c>Invoke</c>.
    /// </summary>
    /// <param name="lambda">Lambda to write in.</param>
    /// <param name="arguments">One argument for each of its parameters.</param>
    public static Expression Inline(this LambdaExpression lambda, params Expression[] arguments)
    {
        NotNull(lambda, nameof(lambda));
        NotNull(arguments, nameof(arguments));
        if (arguments.Length != lambda.Parameters.Count)
        {
            throw new ArgumentException(
                $"The lambda has {lambda.Parameters.Count} parameters and was given {arguments.Length} arguments.", nameof(arguments));
        }

        return ReplaceParameters(
            lambda.Body,
            lambda.Parameters.Select((parameter, index) => (parameter, index)).ToDictionary(pair => pair.parameter, pair => arguments[pair.index]));
    }

    /// <summary>Whether an expression reads any parameter it does not declare. Without one, it has a value already.</summary>
    /// <param name="expression">Expression to look into.</param>
    public static bool ReadsParameter(this Expression expression) =>
        ParameterFinder.Reads(NotNull(expression, nameof(expression)));

    /// <summary>Whether an expression reads the given parameter.</summary>
    /// <param name="expression">Expression to look into.</param>
    /// <param name="parameter">Parameter to look for.</param>
    public static bool ReadsParameter(this Expression expression, ParameterExpression parameter) =>
        ParameterFinder.Reads(NotNull(expression, nameof(expression)), NotNull(parameter, nameof(parameter)));

    // ---------------------------------------------------------------- members

    /// <summary>The members an expression reads off a parameter, each chain once, and whether it uses the parameter whole.</summary>
    /// <param name="expression">Expression to look into.</param>
    /// <param name="parameter">Parameter the members are read off.</param>
    public static MemberReads GetMemberReads(this Expression expression, ParameterExpression parameter) =>
        MemberReads.Of(NotNull(expression, nameof(expression)), NotNull(parameter, nameof(parameter)));

    /// <summary>The members a lambda of one parameter reads off it, each chain once, and whether it uses it whole.</summary>
    /// <param name="lambda">Lambda to look into.</param>
    public static MemberReads GetMemberReads(this LambdaExpression lambda)
    {
        NotNull(lambda, nameof(lambda));
        return lambda.Parameters.Count == 1
            ? MemberReads.Of(lambda.Body, lambda.Parameters[0])
            : throw new ArgumentException(
                $"The lambda has {lambda.Parameters.Count} parameters: ask its body for the members of one of them.", nameof(lambda));
    }

    // ---------------------------------------------------------------- values and spans

    /// <summary>
    /// Evaluates every part that reads no parameter and writes its value in, as the serializer does before it converts
    /// an expression: captured variables become constants, a clause that is known gives its place to what C# would go on
    /// to run, and the span form of <c>Contains</c> becomes <see cref="Enumerable"/>'s. Queries, comparers and objects
    /// created on the spot stay as they are written.
    /// </summary>
    /// <param name="expression">Expression to evaluate.</param>
    /// <param name="keep">
    /// Tells an expression that has no value here, although it reads no parameter: a function that only the store runs
    /// (<c>EF.Constant(…)</c>, a driver's own methods). It stays as it is written, with everything around it that needs its value.
    /// </param>
    /// <exception cref="ExpressionSerializationException">A part threw while it was evaluated.</exception>
    public static Expression EvaluateValues(this Expression expression, Func<Expression, bool>? keep = null) =>
        PartialEvaluator.Eval(NotNull(expression, nameof(expression)), keep);

    /// <inheritdoc cref="EvaluateValues(Expression, Func{Expression, bool})"/>
    /// <typeparam name="TDelegate">Delegate type of the lambda.</typeparam>
    public static Expression<TDelegate> EvaluateValues<TDelegate>(this Expression<TDelegate> expression, Func<Expression, bool>? keep = null) =>
        (Expression<TDelegate>)PartialEvaluator.Eval(NotNull(expression, nameof(expression)), keep);

    /// <summary>
    /// Puts <c>Enumerable.Contains</c> and <c>Enumerable.SequenceEqual</c> back where C# 14 bound an array to a span,
    /// which no LINQ provider translates. Nothing is evaluated.
    /// </summary>
    /// <param name="expression">Expression to rewrite.</param>
    public static Expression ReplaceSpans(this Expression expression) =>
        SpanRewriter.Rewrite(NotNull(expression, nameof(expression)));

    /// <inheritdoc cref="ReplaceSpans(Expression)"/>
    /// <typeparam name="TDelegate">Delegate type of the lambda.</typeparam>
    public static Expression<TDelegate> ReplaceSpans<TDelegate>(this Expression<TDelegate> expression) =>
        (Expression<TDelegate>)SpanRewriter.Rewrite(NotNull(expression, nameof(expression)));

    /// <summary>
    /// The value of an expression that reads no parameter: a constant, a captured variable, a call over them. What the
    /// expression throws comes out as it is. A query (<c>db.Orders.Count()</c>) runs.
    /// </summary>
    /// <param name="expression">Expression to evaluate.</param>
    /// <exception cref="ArgumentException">The expression reads a parameter, or has no value.</exception>
    public static object? GetValue(this Expression expression)
    {
        NotNull(expression, nameof(expression));
        if (TryRead(expression, out var value))
        {
            return value;
        }

        if (expression.ReadsParameter())
        {
            throw new ArgumentException($"'{expression}' reads a parameter, so it has no value of its own.", nameof(expression));
        }

        if (expression.Type == typeof(void))
        {
            throw new ArgumentException($"'{expression}' returns nothing.", nameof(expression));
        }

        var lambda = Expression.Lambda<Func<object?>>(Expression.Convert(SpanRewriter.Rewrite(expression, evaluatedNext: source => !source.ReadsParameter()), typeof(object)));
#if NETSTANDARD2_0
        return lambda.Compile()();
#else
        return lambda.Compile(preferInterpretation: true)();
#endif
    }

    // A constant and the fields of a closure, which is most of what is asked, need no compiling.
    private static bool TryRead(Expression expression, out object? value)
    {
        value = null;
        if (expression is ConstantExpression constant)
        {
            value = constant.Value;
            return true;
        }

        if (expression is not MemberExpression { Member: FieldInfo field, Expression: { } owner }
            || !TryRead(owner, out var instance) || instance is null)
        {
            return false;
        }

        value = field.GetValue(instance);
        return true;
    }

    private static T NotNull<T>(T value, string name)
        where T : class =>
        value ?? throw new ArgumentNullException(name);
}
