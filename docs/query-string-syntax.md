# Query-string syntax reference

Everything below parses into a typed expression tree through the engine's inference — the parser
itself knows no types, only names and raw values. Names match public members case-insensitively
(plus `[Column]` fallback), values coerce against the member's type.

```csharp
var query = EntityQuery.Parse<Order>(Request.QueryString.Value);
var page  = query.Apply(db.Orders);              // filter + orderBy + skip/take
var shaped = query.ApplyWithSelection(db.Orders); // + select projection
```

## Filters (`filter=`)

### Comparisons

| URL | Meaning |
|-----|---------|
| `total:gt(100)` | `o.Total > 100m` |
| `total:gte(100)` / `lt` / `lte` | `>=`, `<`, `<=` |
| `status:eq(Paid)` | `o.Status == OrderStatus.Paid` (enum by name) |
| `status:neq(Cancelled)` | `!=` |
| `id:3` | shorthand equality |
| `customer.isVip:true` | booleans coerce too |
| `createdAt:gte(2026-02-01)` | dates in ISO/invariant format, see [values](#values) |
| `customer.name:gt(M)` | text is ordered through `CompareTo` |
| `status:gte(Paid)` | an enum is ordered by its number |
| `reference:eq(aaaaaaaa-…)` | GUIDs |
| `discount:eq(null)` / `deliveredAt:neq(null)` | null tests over nullables |

### Strings

| URL | Meaning |
|-----|---------|
| `customer.name:ct(ali)` | `Contains` |
| `customer.name:nct(ali)` | `!Contains` |
| `customer.name:sw(A)` / `ew(a)` | `StartsWith` / `EndsWith` |
| `notes:ct('Leave at')` | quote values containing `, ( ) \|`; escape `'` as `''` |

### Logical composition

| URL | Meaning |
|-----|---------|
| `total:gt(100),status:eq(Paid)` | top-level comma = AND |
| `and(…)`, `or(…)`, `not(…)` | explicit groups, nest freely |
| `or(status:eq(Paid),and(total:gt(300),customer.isVip:true))` | mixed nesting |

Composition builds *balanced* trees, so very wide filters stay within depth limits.

### Membership

| URL | Meaning |
|-----|---------|
| `status:in(Paid\|Shipped)` | `values.Contains(o.Status)` — translates to SQL `IN` |
| `id:nin(1\|2\|3)` | negated membership |

### Collections

| URL | Meaning |
|-----|---------|
| `items:any(price:gt(50))` | `o.Items.Any(i => i.Price > 50m)` |
| `items:any(price:gt(50),category:eq(Tech))` | inner comma = AND over the element |
| `items:any(or(…))` | full composition inside |
| `items:all(quantity:gte(1))` | `All` |
| `items:any()` | non-empty |

### Aggregates & method segments

Paths may contain method segments; aggregates take a nested path or filters:

| URL | Meaning |
|-----|---------|
| `items.count():gt(1)` | `o.Items.Count() > 1` |
| `items.count(price:gt(100)):gte(1)` | predicate count |
| `items.sum(price):gt(200)` | `Sum(i => i.Price)` — also `min`, `max`, `average`/`avg` |
| `notes.toLower():ct(gift)` | instance methods by name |
| `customer.name.substring(0,3):eq(Ali)` | literal arguments |
| `customer.name.length:gte(5)` | properties of results |

The methods a query string may call are the ones that only compute:

- **sequences**: `any`, `all`, `count`, `longCount`, `sum`, `min`, `max`, `average`, `contains`, `first`, `last`,
  `single`, `elementAt` (each with its `OrDefault`), `distinct`, `skip`, `take`;
- **text**: casing, `trim`, `substring`, `remove`, `split`, `indexOf`, `contains`, `startsWith`, `endsWith`, `equals`,
  `compareTo`;
- **numbers, dates, `Guid`, enums**: their own instance methods (`at.value.addDays(1)`, `total.toString()`);
- **collections**: `contains`, `containsKey`, `containsValue`, `indexOf`.

Anything else answers like a name that does not exist. A host adds methods of its own:

```csharp
var options = new QueryStringOptions()
    .AllowMethods(typeof(Order), nameof(Order.IsLate));     // isLate():eq(true)
```

The extension methods of a class listed in `ExpressionSerializerOptions.ExtensionMethodTypes` need no other permission.

## Sorting (`orderBy=`)

```
orderBy=total:desc,customer.name          direction defaults to asc
orderBy=customer.name.toLower():desc      method segments allowed
```

## Values

A value means the same whatever the server's time zone and culture:

| Member | Text |
|--------|------|
| `DateTime` | `2026-01-02T03:04:05Z` and `…+02:00` are that instant, in UTC. With no zone it is taken as written (`Kind = Unspecified`) |
| `DateTimeOffset` | the instant, in UTC. With no zone it is read as UTC |
| `DateOnly`, `TimeOnly`, `TimeSpan` | `2026-01-02`, `08:30`, `1.02:03:04` |
| numbers | invariant (`300.5`) |
| enums | by name, in any casing |
| `Guid`, `Uri`, `Version`, … | their usual text |
| a type of your own | whatever its public static `Parse(string, IFormatProvider)` or `Parse(string)` takes |

In a URL, write an offset's `+` as `%2B`, since a bare one is a space. A value the type refuses, and an ordered
comparison over a type that has no order, throw `ExpressionSerializationException`: answer 400.

## Paging (`skip=` / `take=`)

Non-negative integers; applied after filtering and ordering.

## Projection (`select=`)

```
select=id,customer.name,items.count()     → { Id, CustomerName, ItemsCount }
select=name=customer.name                 → alias: { name = … }
```

Materializes through runtime-emitted anonymous types with structural equality — safe as `GroupBy`
keys and serializable in responses.

## Semantics worth knowing

- **Null safety is automatic where it matters.** With `NullGuardMode.Auto` (default), predicates
  applied to pure LINQ-to-objects (`.AsQueryable()` sources) get C# `?.`-style guards
  (`customer.address.city:eq(X)` won't throw on a null `Address`); relational providers receive the
  clean tree — SQL is null-safe natively.
- **A missing value is neither before nor after another**: `name:gt(A)` and `name:lt(Z)` both leave out a row whose name
  is null.
- **Values parse with the invariant culture** by default (`300.5`, not `300,5` — the comma reads as
  a thousands separator). Configure `ExpressionSerializerOptions.FormatProvider` to change that.
- Repeated `filter=` parameters AND together; parsed filters are cached per options instance.
- Every parsed filter is exposed as a serializable `ExpressionModel<T>`
  (`EntityQuery<T>.FilterModel`, `QueryFilter.ParseModel<T>`) for onward transport.

## Building query strings in code

The grammar above is authored from typed member selectors — no magic strings — and round-trips:
`ToString()` produces the query string, and `Parse` reads one back into an inspectable, mutable
builder.

```csharp
using eQuantic.Linq.Web;

// Filters fold left to right: Where/And/Or chain flat; And/Or with a lambda nest a group.
string filter = QueryFilterBuilder.For<Order>()
    .Where(o => o.Total, FilterOperator.GreaterThan, 100m)
    .And(o => o.Customer.Name, FilterOperator.Contains, "li")
    .And(g => g.Where(o => o.Status, FilterOperator.Equal, OrderStatus.Paid)
               .Or(o => o.Customer.IsVip, FilterOperator.Equal, true))
    .ToString();
// "total:gt(100),customer.name:ct(li),or(status:eq(Paid),customer.isVip:eq(true))"

// A pure AND chain flattens to a comma list; a pure OR chain to one or(...) group:
QueryFilterBuilder.For<Order>()
    .Where(o => o.Status, FilterOperator.Equal, OrderStatus.Paid)
    .Or(o => o.Status, FilterOperator.Equal, OrderStatus.Shipped)
    .ToString();                              // "or(status:eq(Paid),status:eq(Shipped))"

// String paths work everywhere a selector does (for dynamic property names):
QueryFilterBuilder.For<Order>().Where("total", FilterOperator.GreaterThan, 100m);

// Sorts: typed → query string
string orderBy = QuerySortBuilder.For<Order>()
    .OrderByDescending(o => o.Total)
    .ThenBy(o => o.Customer.Name)
    .ToString();                              // "total:desc,customer.name"

// A key may be computed, for a sort applied where it is built. The syntax has no word for it, so ToString() throws.
var sorts = QuerySortBuilder.For<Order>()
    .OrderByDescending(o => o.Total - (o.Discount ?? 0m))
    .ToSorts();

// Reverse: query string → typed, then inspect / extend / re-emit
var predicate = QueryFilterBuilder.Parse<Order>("total:gt(100)")
    .And(o => o.Status, FilterOperator.Equal, OrderStatus.Paid)
    .ToPredicate();                           // straight to the engine
```

Clauses fold **left to right** — `Where(a).And(b).Or(c)` is `(a AND b) OR c` — and consecutive
same-operator clauses flatten, so a pure AND chain emits a comma list. Use the `And`/`Or`/`Not`
overloads that take a lambda group for explicit nesting. The builder emits exactly what the parser
accepts (values formatted invariantly, quoted only when the grammar requires it), so it's the
natural way to build the `filterBy`/`orderBy` a client sends, or to express filters in code and hand
`ToPredicate()`/`ToSorts()` to a repository. The reverse covers comparisons, null tests, `in`/`nin`
and `and`/`or`/`not`; constructs that aren't typed-buildable (collection quantifiers, aggregates,
method segments) are still parsed for execution by `QueryFilter.Parse`.

Next: [DTO → entity casting →](dto-casting.md)
