using System.Collections.Concurrent;
using System.Reflection;

namespace eQuantic.Linq.Expressions.Runtime;

/// <summary>
/// Process-wide reflection caches. Reflection lookups (method tables, resolved signatures) are
/// performed once per shape and then served from memory, keeping serialization and reconstruction
/// hot paths allocation-light.
/// </summary>
internal static class ReflectionCache
{
    private const BindingFlags AllMembers =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    private static readonly ConcurrentDictionary<Type, Dictionary<string, MethodInfo[]>> MethodsByType = new();
    private static readonly ConcurrentDictionary<string, MethodInfo> ResolvedMethods = new(StringComparer.Ordinal);

    /// <summary>All methods named <paramref name="name"/> on <paramref name="type"/> (public and non-public, instance and static).</summary>
    public static MethodInfo[] MethodsNamed(Type type, string name)
    {
        var byName = MethodsByType.GetOrAdd(type, static t =>
        {
            var map = new Dictionary<string, MethodInfo[]>(StringComparer.Ordinal);
            foreach (var group in t.GetMethods(AllMembers).GroupBy(m => m.Name, StringComparer.Ordinal))
            {
                // Deterministic candidate order across runtimes: non-generic before generic,
                // then by stable signature text — ambiguous lean payloads always bind the same way.
                map[group.Key] = group
                    .OrderBy(m => m.IsGenericMethodDefinition ? 1 : 0)
                    .ThenBy(m => m.GetParameters().Length)
                    // char overloads (Contains(char), StartsWith(char)…) lose to their string
                    // twins: string coercion would happily produce a char, but relational
                    // providers often cannot translate the char forms.
                    .ThenBy(m => m.GetParameters().Count(p => p.ParameterType == typeof(char)))
                    .ThenBy(m => m.ToString(), StringComparer.Ordinal)
                    .ToArray();
            }

            return map;
        });

        if (byName.TryGetValue(name, out var methods))
        {
            return methods;
        }

        // Hand-written payloads (front-ends) often use camelCase method names.
        foreach (var pair in byName)
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                return pair.Value;
            }
        }

        return [];
    }

    /// <summary>
    /// Caches a fully resolved method under a structural signature key. One that is not found is not remembered, nor is one
    /// asked for in another casing: payloads write the names, and each casing would be an entry of its own.
    /// </summary>
    public static MethodInfo? GetOrResolveMethod(string signatureKey, string name, Func<MethodInfo?> resolve)
    {
        if (ResolvedMethods.TryGetValue(signatureKey, out var cached))
        {
            return cached;
        }

        var resolved = resolve();
        if (resolved is not null && string.Equals(resolved.Name, name, StringComparison.Ordinal))
        {
            ResolvedMethods[signatureKey] = resolved;
        }

        return resolved;
    }
}
