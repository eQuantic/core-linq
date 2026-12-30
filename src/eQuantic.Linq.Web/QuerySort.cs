using System.Linq.Expressions;
using eQuantic.Linq.Expressions;
using eQuantic.Linq.Expressions.Nodes;
using eQuantic.Linq.Web.Syntax;

namespace eQuantic.Linq.Web;

/// <summary>One parsed ordering segment: a key selector over the root entity plus a direction.</summary>
/// <typeparam name="T">Root entity type.</typeparam>
public sealed class QuerySort<T>
{
    private readonly Func<QueryStringOptions, LambdaExpression>? _resolve;
    private LambdaExpression? _keySelector;

    internal QuerySort(string path, SortDirection direction, LambdaExpression keySelector)
    {
        Path = path;
        Direction = direction;
        _keySelector = keySelector;
    }

    private QuerySort(string path, SortDirection direction, Func<QueryStringOptions, LambdaExpression> resolve)
    {
        Path = path;
        Direction = direction;
        _resolve = resolve;
    }

    /// <summary>Original path text (e.g. <c>customer.name</c>), or an empty text when the key is computed.</summary>
    public string Path { get; }

    /// <summary>Sort direction.</summary>
    public SortDirection Direction { get; }

    /// <summary>Typed key selector (<c>T → TKey</c>).</summary>
    public LambdaExpression KeySelector => _keySelector ??= _resolve!(QueryStringOptions.Default);

    /// <summary>
    /// Parses an ordering expression, e.g. <c>total:desc,customer.name</c>
    /// (direction defaults to ascending; paths support navigation and method segments).
    /// </summary>
    /// <param name="orderBy">Ordering expression.</param>
    /// <param name="options">Syntax options; defaults apply when omitted.</param>
    public static IReadOnlyList<QuerySort<T>> Parse(string orderBy, QueryStringOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(orderBy))
        {
            throw new ArgumentException("Ordering expression is empty.", nameof(orderBy));
        }

        options ??= QueryStringOptions.Default;
        return Read(orderBy, options.RootParameterName).Select(sort => sort.With(options)).ToList();
    }

    /// <summary>The sort with its path resolved by the given options, when it was read without any.</summary>
    internal QuerySort<T> With(QueryStringOptions options) =>
        _resolve is null ? this : new QuerySort<T>(Path, Direction, _resolve(options));

    /// <summary>Reads the text alone. A path is resolved when its key selector is asked for, or by <see cref="With"/>.</summary>
    internal static IReadOnlyList<QuerySort<T>> Read(string orderBy, string parameterName)
    {
        var reader = new SyntaxReader(orderBy);
        var sorts = new List<QuerySort<T>>();

        while (true)
        {
            reader.SkipWhitespace();
            var start = reader.Position;
            var node = FilterSyntaxParser.ParsePath(reader, parameterName, depth: 0);
            var pathText = orderBy.Substring(start, reader.Position - start).Trim();

            var direction = SortDirection.Ascending;
            if (reader.TryConsume(':'))
            {
                var directionText = reader.ReadIdentifier();
                direction = directionText.ToLowerInvariant() switch
                {
                    "asc" or "ascending" => SortDirection.Ascending,
                    "desc" or "descending" => SortDirection.Descending,
                    _ => throw reader.Error($"unknown sort direction '{directionText}' (expected asc or desc)"),
                };
            }

            sorts.Add(new QuerySort<T>(pathText, direction, options => options.Serializer.ToLambda(
                new ExpressionModel
                {
                    Parameters = [new ParameterNode { Name = parameterName }],
                    Body = node,
                    Reach = options.Reach,
                },
                typeof(T))));

            if (!reader.TryConsume(','))
            {
                break;
            }
        }

        if (!reader.End)
        {
            throw reader.Error("unexpected trailing content");
        }

        return sorts;
    }
}
