using System.Linq.Expressions;
using System.Reflection;

namespace eQuantic.Linq.Expressions.Conversion;

/// <summary>
/// An ordered comparison (<c>&lt;</c>, <c>&lt;=</c>, <c>&gt;</c>, <c>&gt;=</c>) over a type that has no operator for it:
/// an enum compares its number, as C# writes it, and anything else that implements <see cref="IComparable"/>, text
/// first of all, goes through <c>CompareTo</c>, which the LINQ providers translate.
/// </summary>
internal static class OrderedComparison
{
    /// <summary>The comparison, or <see langword="null"/> when the type has no order, or has operators of its own.</summary>
    public static Expression? Build(ExpressionType operation, Expression left, Expression right)
    {
        if (operation is not (ExpressionType.LessThan or ExpressionType.LessThanOrEqual
                or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual)
            || left.Type != right.Type)
        {
            return null;
        }

        var type = Nullable.GetUnderlyingType(left.Type) ?? left.Type;
        if (type.IsEnum)
        {
            return Expression.MakeBinary(operation, Number(left, type), Number(right, type));
        }

        if (HasOperator(operation, type) || CompareTo(type) is not { } compare)
        {
            return null;
        }

        // Nothing comes before or after a value that is not there, as with the operators of a nullable number.
        if (right is ConstantExpression { Value: null })
        {
            return Expression.Constant(false);
        }

        return type == left.Type
            ? Compared(left, right)
            : Expression.AndAlso(HasValue(left), right is ConstantExpression constant
                ? Compared(ValueOf(left), Expression.Constant(constant.Value, type))
                : Expression.AndAlso(HasValue(right), Compared(ValueOf(left), ValueOf(right))));

        Expression Compared(Expression first, Expression second)
        {
            var parameter = compare.GetParameters()[0].ParameterType;
            return Expression.MakeBinary(
                operation,
                Expression.Call(
                    compare.DeclaringType!.IsInterface ? Expression.Convert(first, compare.DeclaringType) : first,
                    compare,
                    parameter == second.Type ? second : Expression.Convert(second, parameter)),
                Expression.Constant(0));
        }
    }

    private static Expression HasValue(Expression value) => Expression.Property(value, nameof(Nullable<int>.HasValue));

    private static Expression ValueOf(Expression value) => Expression.Property(value, nameof(Nullable<int>.Value));

    private static Expression Number(Expression value, Type type)
    {
        // The number C# compares: int for the narrower ones, the enum's own for the others.
        var number = Enum.GetUnderlyingType(type);
        if (Type.GetTypeCode(number) is TypeCode.SByte or TypeCode.Byte or TypeCode.Int16 or TypeCode.UInt16)
        {
            number = typeof(int);
        }

        var target = value.Type == type ? number : typeof(Nullable<>).MakeGenericType(number);
        return value is ConstantExpression constant
            ? Expression.Constant(
                constant.Value is null ? null : Convert.ChangeType(constant.Value, number, System.Globalization.CultureInfo.InvariantCulture), target)
            : Expression.Convert(value, target);
    }

    private static bool HasOperator(ExpressionType operation, Type type)
    {
        if (type == typeof(string) || type == typeof(bool))
        {
            return false;
        }

        if (type.IsPrimitive)
        {
            return true;
        }

        var name = operation switch
        {
            ExpressionType.LessThan => "op_LessThan",
            ExpressionType.LessThanOrEqual => "op_LessThanOrEqual",
            ExpressionType.GreaterThan => "op_GreaterThan",
            _ => "op_GreaterThanOrEqual",
        };

        return type.GetMethod(
            name, BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy, binder: null, [type, type], modifiers: null) is not null;
    }

    private static MethodInfo? CompareTo(Type type)
    {
        if (type.GetMethod(nameof(IComparable.CompareTo), BindingFlags.Public | BindingFlags.Instance, binder: null, [type], modifiers: null)
            is { } own && own.ReturnType == typeof(int))
        {
            return own;
        }

        var typed = typeof(IComparable<>).MakeGenericType(type);
        var contract = typed.IsAssignableFrom(type) ? typed : typeof(IComparable).IsAssignableFrom(type) ? typeof(IComparable) : null;
        return contract?.GetMethod(nameof(IComparable.CompareTo));
    }
}
