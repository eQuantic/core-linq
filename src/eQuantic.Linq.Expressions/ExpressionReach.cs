using System.Reflection;
using eQuantic.Linq.Expressions.Resolution;

namespace eQuantic.Linq.Expressions;

/// <summary>
/// What a document someone else wrote may name when it is rebuilt: public members, and the methods listed here.
/// Anything outside it answers exactly as something that does not exist, so a caller learns nothing from asking.
/// Instances never change; <see cref="Allow"/> returns a new one.
/// </summary>
/// <remarks>
/// The query-string parser puts one on every model it produces (<see cref="ExpressionModel.Reach"/>), and it holds
/// whichever serializer rebuilds the model.
/// </remarks>
public sealed class ExpressionReach
{
    /// <summary>
    /// Public members, and methods that only compute: aggregates and tests over a sequence, the methods of text,
    /// numbers, dates, <see cref="Guid"/> and enums, and the lookups of a collection. Left out are the methods of the
    /// entities themselves, those that change what they are called on, <see cref="object.GetType"/>, and those that let
    /// a short text ask for a large result (<c>PadLeft</c>, <c>Replace</c>, a number's format string).
    /// </summary>
    public static ExpressionReach Computing { get; } = new([]);

    private readonly HashSet<(Module Module, int Token)> _allowed;

    private ExpressionReach(HashSet<(Module Module, int Token)> allowed) => _allowed = allowed;

    /// <summary>Returns a reach that also has methods of the host's own, for instance <c>Allow(typeof(Order), "IsLate")</c>.</summary>
    /// <param name="type">Type that declares the methods, or inherits them.</param>
    /// <param name="methods">Names of public methods, as they are declared; every overload is allowed.</param>
    /// <exception cref="ArgumentException"><paramref name="type"/> has no public method with one of the names.</exception>
    public ExpressionReach Allow(Type type, params string[] methods)
    {
        if (type is null)
        {
            throw new ArgumentNullException(nameof(type));
        }

        if (methods is null)
        {
            throw new ArgumentNullException(nameof(methods));
        }

        var allowed = new HashSet<(Module Module, int Token)>(_allowed);
        var declared = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy);
        foreach (var name in methods)
        {
            var found = declared.Where(method => string.Equals(method.Name, name, StringComparison.Ordinal)).ToList();
            if (found.Count == 0)
            {
                throw new ArgumentException($"'{type}' has no public method named '{name}'.", nameof(methods));
            }

            allowed.UnionWith(found.Select(Identity));
        }

        return new ExpressionReach(allowed);
    }

    internal bool Has(MethodInfo method) => ComputingMethods.Contains(method) || _allowed.Contains(Identity(method));

    // An override is the method it overrides, and a method of a closed generic type is the one its definition declares.
    private static (Module Module, int Token) Identity(MethodInfo method)
    {
        var definition = method.GetBaseDefinition();
        return (definition.Module, definition.MetadataToken);
    }
}
