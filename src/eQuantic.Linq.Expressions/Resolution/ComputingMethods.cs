using System.Reflection;

namespace eQuantic.Linq.Expressions.Resolution;

/// <summary>The framework's methods that only compute, and whose result is no larger than what they are given.</summary>
internal static class ComputingMethods
{
    private static readonly HashSet<string> OfSequences = new(StringComparer.Ordinal)
    {
        nameof(Enumerable.Any), nameof(Enumerable.All), nameof(Enumerable.Contains),
        nameof(Enumerable.Count), nameof(Enumerable.LongCount), nameof(Enumerable.Sum),
        nameof(Enumerable.Min), nameof(Enumerable.Max), nameof(Enumerable.Average),
        nameof(Enumerable.First), nameof(Enumerable.FirstOrDefault),
        nameof(Enumerable.Last), nameof(Enumerable.LastOrDefault),
        nameof(Enumerable.Single), nameof(Enumerable.SingleOrDefault),
        nameof(Enumerable.ElementAt), nameof(Enumerable.ElementAtOrDefault),
        nameof(Enumerable.Distinct), nameof(Enumerable.Skip), nameof(Enumerable.Take),
    };

    private static readonly HashSet<string> OfText = new(StringComparer.Ordinal)
    {
        nameof(string.ToLower), nameof(string.ToLowerInvariant), nameof(string.ToUpper), nameof(string.ToUpperInvariant),
        nameof(string.Trim), nameof(string.TrimStart), nameof(string.TrimEnd),
        nameof(string.Substring), nameof(string.Remove), nameof(string.Split),
        nameof(string.IndexOf), nameof(string.IndexOfAny), nameof(string.LastIndexOf), nameof(string.LastIndexOfAny),
        nameof(string.Contains), nameof(string.StartsWith), nameof(string.EndsWith),
        nameof(string.Equals), nameof(string.CompareTo), nameof(string.Compare), nameof(string.ToString),
        nameof(string.IsNullOrEmpty), nameof(string.IsNullOrWhiteSpace), "get_Chars",
    };

    private static readonly HashSet<string> OfCollections = new(StringComparer.Ordinal)
    {
        "Contains", "ContainsKey", "ContainsValue", "IndexOf", "LastIndexOf", "get_Item",
    };

    // What a payload may also call on a collection it does not mean to change: lookups that take a predicate, set
    // comparisons and copies.
    private static readonly HashSet<string> ReadingACollection = new(OfCollections, StringComparer.Ordinal)
    {
        "Exists", "TrueForAll", "Find", "FindAll", "FindIndex", "FindLast", "FindLastIndex", "BinarySearch",
        "ConvertAll", "GetRange", "Slice", "ToArray", "AsReadOnly", "GetEnumerator", "GetValueOrDefault", "Peek",
        "SetEquals", "Overlaps", "IsSubsetOf", "IsSupersetOf", "IsProperSubsetOf", "IsProperSupersetOf",
        "Equals", "GetHashCode", "ToString", "get_Count", "get_Keys", "get_Values", "get_Key", "get_Value",
        "get_Comparer", "get_Capacity", "get_IsReadOnly", "get_Min", "get_Max", "Compare",
    };

    private static readonly HashSet<Type> Dates =
    [
        typeof(DateTime), typeof(DateTimeOffset), typeof(TimeSpan),
#if NET8_0_OR_GREATER
        typeof(DateOnly), typeof(TimeOnly),
#endif
    ];

    /// <summary>Whether a method is one of them.</summary>
    public static bool Contains(MethodInfo method)
    {
        var type = method.DeclaringType;
        if (type is null || !method.IsPublic)
        {
            return false;
        }

        if (type == typeof(Enumerable) || type == typeof(Queryable))
        {
            return OfSequences.Contains(method.Name);
        }

        if (type == typeof(string))
        {
            return OfText.Contains(method.Name);
        }

        if (IsCollection(type))
        {
            return !method.IsStatic && OfCollections.Contains(method.Name);
        }

        if (method.IsStatic)
        {
            return false;
        }

        // A number's format string decides how many digits are written, so only its plain form is here. A date's
        // writes what it spells.
        return IsNumber(type)
            ? method.Name != nameof(ToString) || method.GetParameters().Length == 0
            : IsScalar(type);
    }

    /// <summary>Whether a method changes the framework collection it is called on.</summary>
    public static bool ChangesACollection(MethodInfo method) =>
        !method.IsStatic && method.DeclaringType is { } type && IsCollection(type) && !ReadingACollection.Contains(method.Name);

    /// <summary>Text, numbers, dates, identifiers and enums, with what they inherit for being one.</summary>
    public static bool IsScalar(Type type) =>
        type == typeof(string) || IsNumber(type) || type == typeof(bool) || type == typeof(char) || Dates.Contains(type)
        || type == typeof(Guid) || type == typeof(Enum) || type.IsEnum
        || (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Nullable<>));

    private static bool IsNumber(Type type) =>
        type == typeof(decimal) || (type.IsPrimitive && type != typeof(bool) && type != typeof(char))
#if NET8_0_OR_GREATER
        || type == typeof(Half) || type == typeof(Int128) || type == typeof(UInt128)
#endif
        ;

    private static bool IsCollection(Type type) =>
        type.Namespace is { } name
        && (name == "System.Collections" || name.StartsWith("System.Collections.", StringComparison.Ordinal));
}
