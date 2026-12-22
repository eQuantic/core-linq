# Security

## The threat model, honestly

Deserializing an expression **does not execute anything**. `FromJson` only resolves types/members
and assembles an inert tree; code runs when *you* call `Compile()` or hand the tree to a provider.
So the real risks on untrusted input are:

1. **Resolution reach.** A payload names types and methods by string. Unconstrained, an attacker
   can make the rebuilt tree call *any* resolvable static/instance method — harmless at
   deserialization, dangerous the moment you execute the tree.
2. **Resource abuse.** Absurdly deep/wide payloads (parser bombs), or unbounded anonymous-type
   emission filling the process with generated types.
3. **Data reach.** Even a "safe" tree is a query your provider will happily run — expressive
   filters over the wrong `IQueryable` are a data-exposure problem, not a serializer problem.

The library addresses 1 and 2 with an opt-in hardened mode; 3 is yours (expose pre-scoped queries:
tenant-filtered, column-limited).

## The one-liner

```csharp
var serializer = ExpressionSerializer.CreateSecure(typeof(Order), typeof(Customer), typeof(OrderItem));
```

This flips every lever at once:

| Lever | Default serializer | `CreateSecure` |
|-------|-------------------|----------------|
| Type resolution | any loadable type | **Strict**: aliases + safe BCL primitives + your contract types only |
| Members | any, private ones included | **public** properties, fields and constructors, set only through a public setter (`PublicOnly`) |
| Method binding | any resolvable method | **allow-list** of public methods: `Queryable`/`Enumerable`/`string`/`Math`/date-time/`Guid`/enums/collections/your contracts, never `GetType` |
| Statements | loops, jumps, assignments | **refused**, with calls that change a collection (`AllowStatements = false`). A payload still assigns the variables it declares and fills the collections it creates |
| `MaxDepth` / `MaxNodes` | 1024 / 100 000 | 256 / 10 000 |
| Anonymous types | up to 2048 emitted shapes | capped at 256 |

A payload referencing `System.IO.File`, `Process`, `Activator` — or any type you didn't register —
fails resolution with a clear exception before a tree ever exists. A method outside the allow-list
fails binding even if its declaring type is resolvable.

Both policies compose instead of being all-or-nothing:

```csharp
var serializer = ExpressionSerializer.CreateSecure(
    [typeof(Order)],
    resolution => resolution.AllowedNamespaces.Add("MyApp.Contracts"),   // widen resolution
    options => options.MethodFilter = m =>                               // tighten binding further
        m.DeclaringType == typeof(Queryable) || m.DeclaringType == typeof(string));
```

`MethodFilter` is the final gate — return `false` and the call node is rejected regardless of
anything else.

The public methods of your contracts stay callable, so register types whose methods only compute, or narrow
`MethodFilter`. What none of this limits is how much work a payload asks for once you run it
(`Enumerable.Range(0, int.MaxValue)` is a valid expression): hand the tree to a database with a timeout, rather than
running it over a collection in memory.

## Hardening the query-string layer

Out of the box, a query string names **public members** and calls **methods that only compute**
([the list](query-string-syntax.md#aggregates--method-segments)), whichever serializer the options carry. Anything else
answers exactly as a name that does not exist. The rule travels with the parsed model (`ExpressionModel.Reach`), so it
holds for a filter, a sort, a projection, a `QueryFilterCollection`, a `QuerySortCollection` and a `QueryStringSpecification` alike.

- `options.AllowMethods(typeof(Order), nameof(Order.IsLate))` adds methods of your own.
- A bound `QueryFilterCollection` or `QuerySortCollection` was read with no options at hand: pass yours to
  `ToPredicate(options)` and `ToSorts(options)`.
- `options.Reach` replaces the rule, for instance with `ExpressionReach.Computing.Allow(…)` shared by several options.

The rule stays in the process. A model you write to JSON and read elsewhere is a payload like any other there: read it
with `CreateSecure`.

A strict serializer narrows what is left, the types and the sizes:

```csharp
var options = new QueryStringOptions().UseStrictSerializer(typeof(Order), typeof(Customer));
var query = EntityQuery.Parse<Order>(queryString, options);
```

The grammar itself is narrow too (member paths, a fixed set of operators and simple method segments), with a nesting cap
of 64 on groups and on paths inside paths.

## Practical checklist

- [ ] Untrusted JSON payloads → `CreateSecure` with exactly your contract types.
- [ ] Untrusted query strings → filter over a DTO that holds only what the caller may see: every public member of the type
      can be filtered and sorted by, which tells its values apart even when the response leaves them out.
- [ ] `QueryStringOptions.UseStrictSerializer(...)` on top, for the types and the sizes.
- [ ] Execute rebuilt trees only against **pre-scoped** `IQueryable`s (tenant filter applied first).
- [ ] Catch `QueryStringParseException` / serializer exceptions at the boundary and return 400 —
      they carry precise, safe-to-log messages.
- [ ] Cap paging yourself (`take` is client-controlled; clamp it server-side).
- [ ] Leave `EnablePartialEvaluation` alone on the *decode* side — it only affects encoding; nothing
      evaluates during decode by design.

Trusted internal service-to-service transport? `ExpressionSerializer.Default` is fine — strict mode
costs you flexibility you may legitimately need there.

Next: [ASP.NET Core & Specifications →](aspnetcore-and-specifications.md)
