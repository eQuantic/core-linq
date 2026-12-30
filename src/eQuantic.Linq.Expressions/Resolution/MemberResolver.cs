using System.Reflection;
using System.Text;
using eQuantic.Linq.Expressions.Metadata;
using eQuantic.Linq.Expressions.Runtime;

namespace eQuantic.Linq.Expressions.Resolution;

/// <summary>Resolves serialized member references back to reflection members using closed-type matching.</summary>
internal static class MemberResolver
{
    internal const BindingFlags AllMembers =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    /// <param name="reference">The method, with its declaring type and its parameters.</param>
    /// <param name="resolver">Resolves the types the reference names.</param>
    /// <param name="reaches">What the payload may name; a method outside it answers as one that does not exist.</param>
    /// <param name="converted">
    /// The type a conversion ends in, when the method is the operator that makes it. Operators may differ by what they return
    /// alone: <see cref="decimal"/> declares one <c>op_Explicit(decimal)</c> per number.
    /// </param>
    public static MethodInfo ResolveMethod(
        MethodRef reference, ITypeResolver resolver, Func<MethodInfo, bool>? reaches = null, Type? converted = null)
    {
        if (reference.DeclaringType is null || reference.ParameterTypes is null)
        {
            throw new TypeResolutionException(
                $"Method reference '{reference}' is incomplete; inferred method references can only be resolved with call-site context.");
        }

        var declaringType = resolver.ResolveType(reference.DeclaringType);
        var genericArguments = reference.GenericArguments?.Select(resolver.ResolveType).ToArray() ?? Type.EmptyTypes;
        var parameterTypes = reference.ParameterTypes.Select(resolver.ResolveType).ToArray();

        var key = BuildSignatureKey(declaringType, reference.Name, genericArguments, parameterTypes, returned: null);
        var method = converted is null ? null : Find(converted);
        method ??= Find(null);

        return method is not null && (reaches is null || reaches(method))
            ? method
            : throw new TypeResolutionException($"Method not found for signature '{key}'.");

        MethodInfo? Find(Type? result)
        {
            // A lifted conversion (decimal? to int?) names the operator of the values themselves.
            var returned = result is null ? null : Nullable.GetUnderlyingType(result) ?? result;
            return ReflectionCache.GetOrResolveMethod(
                returned is null ? key : BuildSignatureKey(declaringType, reference.Name, genericArguments, parameterTypes, returned),
                reference.Name,
                () => FindMethod(declaringType, reference.Name, genericArguments, parameterTypes, returned));
        }
    }

    private static string BuildSignatureKey(
        Type declaringType, string name, Type[] genericArguments, Type[] parameterTypes, Type? returned)
    {
        var builder = new StringBuilder(declaringType.AssemblyQualifiedName ?? declaringType.ToString())
            .Append("::")
            .Append(name);

        foreach (var argument in genericArguments)
        {
            builder.Append("|g:").Append(argument.AssemblyQualifiedName ?? argument.ToString());
        }

        foreach (var parameter in parameterTypes)
        {
            builder.Append("|p:").Append(parameter.AssemblyQualifiedName ?? parameter.ToString());
        }

        if (returned is not null)
        {
            builder.Append("|r:").Append(returned.AssemblyQualifiedName ?? returned.ToString());
        }

        return builder.ToString();
    }

    private static MethodInfo? FindMethod(
        Type declaringType, string name, Type[] genericArguments, Type[] parameterTypes, Type? returned)
    {
        foreach (var candidate in ReflectionCache.MethodsNamed(declaringType, name))
        {
            MethodInfo method;
            if (genericArguments.Length > 0)
            {
                if (!candidate.IsGenericMethodDefinition
                    || candidate.GetGenericArguments().Length != genericArguments.Length)
                {
                    continue;
                }

                try
                {
                    method = candidate.MakeGenericMethod(genericArguments);
                }
                catch (ArgumentException)
                {
                    // Generic constraints not satisfied by these arguments; try the next overload.
                    continue;
                }
            }
            else
            {
                if (candidate.IsGenericMethodDefinition)
                {
                    continue;
                }

                method = candidate;
            }

            if (ParametersMatch(method.GetParameters(), parameterTypes)
                && (returned is null || (Nullable.GetUnderlyingType(method.ReturnType) ?? method.ReturnType) == returned))
            {
                return method;
            }
        }

        return null;
    }

    public static ConstructorInfo ResolveConstructor(
        ConstructorRef reference, Type fallbackDeclaringType, ITypeResolver resolver, bool publicOnly = false)
    {
        var declaringType = reference.DeclaringType is null
            ? fallbackDeclaringType
            : resolver.ResolveType(reference.DeclaringType);

        if (reference.ParameterTypes is null)
        {
            throw new TypeResolutionException(
                $"Constructor reference '{reference}' is incomplete; inferred constructor references can only be resolved with call-site context.");
        }

        var parameterTypes = reference.ParameterTypes.Select(resolver.ResolveType).ToArray();

        foreach (var candidate in declaringType.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            if ((!publicOnly || candidate.IsPublic) && ParametersMatch(candidate.GetParameters(), parameterTypes))
            {
                return candidate;
            }
        }

        throw new TypeResolutionException($"Constructor not found: {reference}.");
    }

    public static MemberInfo ResolveMember(
        MemberRef reference, ITypeResolver resolver, Type? contextType = null, MemberUse use = MemberUse.Name, bool publicOnly = false)
    {
        var declaringType = reference.DeclaringType is null
            ? contextType ?? throw new TypeResolutionException(
                $"Member reference '{reference.Name}' has no declaring type and no context to infer it from.")
            : resolver.ResolveType(reference.DeclaringType);

        var indexParameterTypes = reference.ParameterTypes?.Select(resolver.ResolveType).ToArray();

        return MemberTable.Of(declaringType).Find(reference.Name, reference.Kind, indexParameterTypes, use, publicOnly)
               ?? throw new TypeResolutionException($"Member not found: '{reference.Name}' on '{declaringType}'.");
    }

    /// <summary>
    /// The property or field a lean reference to <paramref name="name"/> stands for: a public member before a private
    /// one, a property before a field, the exact name before another casing, then the <c>[Column("…")]</c> name.
    /// </summary>
    public static MemberInfo? FindOnType(Type type, string name) =>
        MemberTable.Of(type).Find(name, kind: null, indexTypes: null, MemberUse.Name, publicOnly: false);

    /// <summary>
    /// Reads the <c>[Column("…")]</c> name of a member, when present. Detection is attribute-name based
    /// (System.ComponentModel.DataAnnotations.Schema.ColumnAttribute) so no package reference is required.
    /// </summary>
    public static string? GetColumnName(MemberInfo member)
    {
        foreach (var attribute in member.GetCustomAttributes(inherit: true))
        {
            var type = attribute.GetType();
            if (type.FullName == "System.ComponentModel.DataAnnotations.Schema.ColumnAttribute")
            {
                return type.GetProperty("Name")?.GetValue(attribute) as string;
            }
        }

        return null;
    }

    /// <summary>Reflection members are equal when they share module, token and declaring type — regardless of reflected type.</summary>
    public static bool SameMember(MemberInfo left, MemberInfo right) =>
        left.Equals(right)
        || (left.Module == right.Module
            && left.MetadataToken == right.MetadataToken
            && left.DeclaringType == right.DeclaringType);

    internal static bool ParametersMatch(ParameterInfo[] parameters, Type[] expected)
    {
        if (parameters.Length != expected.Length)
        {
            return false;
        }

        for (var i = 0; i < parameters.Length; i++)
        {
            if (parameters[i].ParameterType != expected[i])
            {
                return false;
            }
        }

        return true;
    }
}
