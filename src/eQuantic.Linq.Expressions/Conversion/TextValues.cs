using System.Globalization;
using System.Reflection;

namespace eQuantic.Linq.Expressions.Conversion;

/// <summary>Reads text as a value of a type, with the given culture and never with the server's time zone.</summary>
internal static class TextValues
{
    /// <summary>
    /// The value, or <see langword="null"/> when the type has no way to read text. What the type itself refuses comes
    /// out as the exception it throws.
    /// </summary>
    public static object? Read(string text, Type type, IFormatProvider provider)
    {
        if (type.IsEnum)
        {
            return Enum.Parse(type, text, ignoreCase: true);
        }

        // A date that names a zone is that instant, in UTC. One that names none is what is written: a DateTime says so
        // itself, and a DateTimeOffset, which has to name one, is read as UTC.
        if (type == typeof(DateTime))
        {
            return DateTime.Parse(text, provider, DateTimeStyles.AdjustToUniversal);
        }

        if (type == typeof(DateTimeOffset))
        {
            return DateTimeOffset.Parse(text, provider, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        }

        if (type == typeof(Uri))
        {
            return new Uri(text, UriKind.RelativeOrAbsolute);
        }

        return Type.GetTypeCode(type) is TypeCode.Object or TypeCode.Empty or TypeCode.DBNull
            ? Parse(text, type, provider)
            : System.Convert.ChangeType(text, type, provider);
    }

    // DateOnly, TimeOnly, TimeSpan, Guid, Version, BigInteger and any type of the host's that follows the same pattern.
    private static object? Parse(string text, Type type, IFormatProvider provider)
    {
        if (Method(typeof(string), typeof(IFormatProvider)) is { } formatted)
        {
            return Invoke(formatted, text, provider);
        }

        return Method(typeof(string)) is { } plain ? Invoke(plain, text) : null;

        MethodInfo? Method(params Type[] parameters) =>
            type.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, binder: null, parameters, modifiers: null) is { } method
            && type.IsAssignableFrom(method.ReturnType)
                ? method
                : null;
    }

    private static object? Invoke(MethodInfo method, params object[] arguments)
    {
        try
        {
            return method.Invoke(null, arguments);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            throw exception.InnerException;
        }
    }
}
