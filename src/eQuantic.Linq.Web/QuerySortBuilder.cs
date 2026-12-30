using System.Linq.Expressions;
using System.Text;
using eQuantic.Linq.Expressions;

namespace eQuantic.Linq.Web;

/// <summary>Entry points for building typed query-string sort expressions in code.</summary>
public static class QuerySortBuilder
{
    /// <summary>Starts an empty sort builder for <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">Root entity being ordered.</typeparam>
    public static QuerySortBuilder<T> For<T>() => new();

    /// <summary>Parses an ordering expression (<c>total:desc,customer.name</c>) into a builder.</summary>
    /// <typeparam name="T">Root entity being ordered.</typeparam>
    /// <param name="orderBy">Ordering expression.</param>
    /// <param name="options">Query-string options; defaults apply when omitted.</param>
    public static QuerySortBuilder<T> Parse<T>(string orderBy, QueryStringOptions? options = null) =>
        new(QuerySort<T>.Parse(orderBy, options));
}

/// <summary>
/// Builds query-string sort expressions from typed member selectors and round-trips them:
/// <c>ToString()</c> produces the <c>orderBy</c> value (<c>total:desc,customer.name</c>), and
/// <see cref="QuerySortBuilder.Parse{T}"/> reads one back into a builder. Fills the gap left by the
/// internal <see cref="QuerySort{T}"/> constructor — sorts can once again be authored in code.
/// </summary>
/// <remarks>
/// A key may also be computed (<c>o =&gt; o.Price * o.Quantity</c>), for a sort that is applied where it was built or travels as a
/// <see cref="QueryModel{T}"/>. The query-string syntax has no word for one: its sort has an empty <see cref="QuerySort{T}.Path"/>,
/// and <see cref="ToString"/> throws.
/// </remarks>
/// <typeparam name="T">Root entity being ordered.</typeparam>
public sealed class QuerySortBuilder<T>
{
    private readonly List<QuerySort<T>> _sorts = [];

    internal QuerySortBuilder()
    {
    }

    internal QuerySortBuilder(IEnumerable<QuerySort<T>> sorts) => _sorts.AddRange(sorts);

    /// <summary>Appends an ascending sort by the selected key (the primary sort).</summary>
    /// <typeparam name="TKey">Key type.</typeparam>
    /// <param name="selector">The key: a member (<c>o =&gt; o.Customer.Name</c>), or a value computed from the entity.</param>
    public QuerySortBuilder<T> OrderBy<TKey>(Expression<Func<T, TKey>> selector) =>
        Add(selector, SortDirection.Ascending);

    /// <summary>Appends a descending sort by the selected key (the primary sort).</summary>
    /// <typeparam name="TKey">Key type.</typeparam>
    /// <param name="selector">The key: a member, or a value computed from the entity.</param>
    public QuerySortBuilder<T> OrderByDescending<TKey>(Expression<Func<T, TKey>> selector) =>
        Add(selector, SortDirection.Descending);

    /// <summary>Appends an ascending sort (reads as a secondary sort after previous calls).</summary>
    /// <typeparam name="TKey">Key type.</typeparam>
    /// <param name="selector">The key: a member, or a value computed from the entity.</param>
    public QuerySortBuilder<T> ThenBy<TKey>(Expression<Func<T, TKey>> selector) =>
        Add(selector, SortDirection.Ascending);

    /// <summary>Appends a descending sort (reads as a secondary sort after previous calls).</summary>
    /// <typeparam name="TKey">Key type.</typeparam>
    /// <param name="selector">The key: a member, or a value computed from the entity.</param>
    public QuerySortBuilder<T> ThenByDescending<TKey>(Expression<Func<T, TKey>> selector) =>
        Add(selector, SortDirection.Descending);

    /// <summary>Appends an ascending sort by path string, e.g. <c>"customer.name"</c> (the primary sort).</summary>
    /// <param name="path">Member path.</param>
    public QuerySortBuilder<T> OrderBy(string path) => Add(path, SortDirection.Ascending);

    /// <summary>Appends a descending sort by path string (the primary sort).</summary>
    /// <param name="path">Member path.</param>
    public QuerySortBuilder<T> OrderByDescending(string path) => Add(path, SortDirection.Descending);

    /// <summary>Appends an ascending sort by path string (reads as a secondary sort).</summary>
    /// <param name="path">Member path.</param>
    public QuerySortBuilder<T> ThenBy(string path) => Add(path, SortDirection.Ascending);

    /// <summary>Appends a descending sort by path string (reads as a secondary sort).</summary>
    /// <param name="path">Member path.</param>
    public QuerySortBuilder<T> ThenByDescending(string path) => Add(path, SortDirection.Descending);

    /// <summary>The built sorts, ready for <c>QueryOptions.OrderBy(params QuerySort&lt;T&gt;[])</c> and the like.</summary>
    public IReadOnlyList<QuerySort<T>> ToSorts() => _sorts;

    /// <summary>The <c>orderBy</c> query-string value (ascending direction is omitted, matching the parser default).</summary>
    /// <exception cref="InvalidOperationException">A key is computed, and the syntax cannot say it.</exception>
    public override string ToString()
    {
        var builder = new StringBuilder();
        for (var i = 0; i < _sorts.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(',');
            }

            if (_sorts[i].Path.Length == 0)
            {
                throw new InvalidOperationException(
                    $"The sort by '{_sorts[i].KeySelector.Body}' is computed, and the query-string syntax orders by member paths. " +
                    "Apply the sorts where they were built, or send them as a QueryModel.");
            }

            builder.Append(_sorts[i].Path);
            if (_sorts[i].Direction == SortDirection.Descending)
            {
                builder.Append(":desc");
            }
        }

        return builder.ToString();
    }

    private QuerySortBuilder<T> Add<TKey>(Expression<Func<T, TKey>> selector, SortDirection direction)
    {
        if (selector is null)
        {
            throw new ArgumentNullException(nameof(selector));
        }

        _sorts.Add(new QuerySort<T>(QueryLiteral.SortPath(selector), direction, selector));
        return this;
    }

    private QuerySortBuilder<T> Add(string path, SortDirection direction)
    {
        var raw = QueryLiteral.RawPath(path);
        _sorts.Add(new QuerySort<T>(raw, direction, MemberPathExtensions.ToSelector<T>(raw)));
        return this;
    }
}
