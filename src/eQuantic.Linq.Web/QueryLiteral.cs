using System.Globalization;
using System.Linq.Expressions;
using eQuantic.Linq.Expressions;

namespace eQuantic.Linq.Web;

/// <summary>
/// Formats values and member paths into query-string grammar tokens, and back. Shared by the
/// typed query builders so their <c>ToString()</c> output is exactly what the parser accepts.
/// </summary>
internal static class QueryLiteral
{
    // Characters that carry grammar meaning at the top level, forcing a value to be quoted.
    private static readonly char[] Reserved = [',', '(', ')', '|', '\''];

    /// <summary>The camelCase member path of a selector (e.g. <c>o => o.Customer.Name</c> → <c>customer.name</c>).</summary>
    public static string Path(LambdaExpression selector)
    {
        var path = selector.GetMemberPath();
        return string.Join(".", path.Split('.').Select(CamelCase));
    }

    /// <summary>
    /// The camelCase path of an ordering key, or an empty text for a key that is computed: arithmetic, a call, or a cast that
    /// changes the number (<c>(int)o.Total</c>), which the member's path alone would order differently.
    /// </summary>
    public static string SortPath(LambdaExpression selector)
    {
        var current = selector.Body;
        var isMember = false;
        while (true)
        {
            switch (current)
            {
                case UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } cast when !ChangesTheNumber(cast):
                    current = cast.Operand;
                    break;
                case MemberExpression { Expression: { } owner }:
                    current = owner;
                    isMember = true;
                    break;
                default:
                    return isMember && current is ParameterExpression ? Path(selector) : string.Empty;
            }
        }
    }

    /// <summary>Whether a cast takes a number to a type that may not hold it as it is, so that two numbers may become one.</summary>
    private static bool ChangesTheNumber(UnaryExpression cast)
    {
        var source = Nullable.GetUnderlyingType(cast.Operand.Type) ?? cast.Operand.Type;
        var target = Nullable.GetUnderlyingType(cast.Type) ?? cast.Type;
        if (source == target || Digits(source) is not { } from || Digits(target) is not { } to)
        {
            return false;
        }

        // Beside the whole numbers a wider type holds, only a float in a double keeps every digit.
        return from.Whole
            ? to.Bits < from.Bits || (from.Signed && !to.Signed)
            : source != typeof(float) || target != typeof(double);
    }

    /// <summary>How many bits of a whole number a type holds exactly, and whether it holds whole numbers alone. An enum is its number.</summary>
    private static (int Bits, bool Signed, bool Whole)? Digits(Type type) => Type.GetTypeCode(type) switch
    {
        TypeCode.SByte => (7, true, true),
        TypeCode.Byte => (8, false, true),
        TypeCode.Int16 => (15, true, true),
        TypeCode.UInt16 => (16, false, true),
        TypeCode.Int32 => (31, true, true),
        TypeCode.UInt32 => (32, false, true),
        TypeCode.Int64 => (63, true, true),
        TypeCode.UInt64 => (64, false, true),
        TypeCode.Single => (24, true, false),
        TypeCode.Double => (53, true, false),
        TypeCode.Decimal => (96, true, false),
        _ => null,
    };

    /// <summary>Validates and trims a caller-supplied path, used verbatim (may carry method/aggregate segments).</summary>
    public static string RawPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Path is empty.", nameof(path));
        }

        return path.Trim();
    }

    /// <summary>Formats a value as a grammar literal: <c>null</c> keyword, invariant text, quoted when needed.</summary>
    public static string Value(object? value) => value switch
    {
        null => "null",
        bool b => b ? "true" : "false",
        string s => Quote(s),
        Enum e => Quote(e.ToString()),
        // Every digit, and the instant in UTC: a "+02:00" would reach the server as a space unless it were escaped.
        DateTime { Kind: DateTimeKind.Local } local => Quote(local.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)),
        DateTime date => Quote(date.ToString("O", CultureInfo.InvariantCulture)),
        DateTimeOffset date => Quote(date.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)),
#if NET8_0_OR_GREATER
        DateOnly date => Quote(date.ToString("O", CultureInfo.InvariantCulture)),
        TimeOnly time => Quote(time.ToString("O", CultureInfo.InvariantCulture)),
#endif
        double number => Quote(number.ToString("R", CultureInfo.InvariantCulture)),
        float number => Quote(number.ToString("R", CultureInfo.InvariantCulture)),
        IFormattable f => Quote(f.ToString(null, CultureInfo.InvariantCulture)),
        _ => Quote(value.ToString() ?? string.Empty),
    };

    /// <summary>Wraps a value in single quotes (escaping <c>'</c> as <c>''</c>) only when the grammar requires it.</summary>
    public static string Quote(string value)
    {
        var needsQuoting = value.Length == 0
            || value != value.Trim()
            || value.Equals("null", StringComparison.OrdinalIgnoreCase)
            || value.IndexOfAny(Reserved) >= 0;

        if (!needsQuoting)
        {
            return value;
        }

        return "'" + value.Replace("'", "''") + "'";
    }

    private static string CamelCase(string name) =>
        name.Length > 0 && char.IsUpper(name[0])
            ? char.ToLowerInvariant(name[0]) + name.Substring(1)
            : name;
}
