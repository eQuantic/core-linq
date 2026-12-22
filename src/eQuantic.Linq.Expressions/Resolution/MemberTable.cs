using System.Collections.Concurrent;
using System.Reflection;
using eQuantic.Linq.Expressions.Metadata;

namespace eQuantic.Linq.Expressions.Resolution;

/// <summary>What a member is looked up for, which decides the accessor that has to be public.</summary>
internal enum MemberUse
{
    /// <summary>To name it: writing a payload, matching the members of a projection, casting.</summary>
    Name,

    /// <summary>To read it off an instance: never a static member, never an indexer.</summary>
    ReadInstance,

    /// <summary>To read a static member.</summary>
    ReadStatic,

    /// <summary>To read through an indexer.</summary>
    Index,

    /// <summary>To set it while an object is being built.</summary>
    Bind,

    /// <summary>To fill what it already holds while an object is being built, which only reads it.</summary>
    BindInside,
}

/// <summary>
/// The properties and fields of one type, in the order a name resolves to them. Built once per type, so a name
/// that is not there costs a lookup and is not remembered: the names come from payloads and query strings.
/// </summary>
internal sealed class MemberTable
{
    private const BindingFlags Declared =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static readonly ConcurrentDictionary<Type, MemberTable> Tables = new();

    private readonly Dictionary<string, List<Entry>> _byName;
    private readonly Lazy<Dictionary<string, List<Entry>>> _byColumn;

    private MemberTable(Type type)
    {
        var entries = Read(type);
        _byName = Group(entries, entry => entry.Member.Name);
        _byColumn = new Lazy<Dictionary<string, List<Entry>>>(
            () => Group(entries.Where(entry => !entry.OfContract).OrderBy(entry => entry.Level), entry => MemberResolver.GetColumnName(entry.Member)));
    }

    public static MemberTable Of(Type type) => Tables.GetOrAdd(type, static t => new MemberTable(t));

    /// <summary>
    /// The member a name stands for. With no kind the reference is a lean one, often written by hand in camelCase:
    /// a public member comes first, so <c>name</c> is the property <c>Name</c> and not the private field behind it.
    /// With a kind the writer named the member itself, and the exact name comes first.
    /// </summary>
    public MemberInfo? Find(string name, MemberKind? kind, Type[]? indexTypes, MemberUse use, bool publicOnly)
    {
        _byName.TryGetValue(name, out var named);

        if (kind is not null)
        {
            return First(named, name, visible: null)
                   ?? First(named, exact: null, visible: null)
                   ?? First(Column(), exact: null, visible: null);
        }

        return Lean(visible: true) ?? (publicOnly ? null : Lean(visible: false));

        MemberInfo? Lean(bool visible) =>
            First(named, name, visible) ?? First(named, exact: null, visible) ?? First(Column(), exact: null, visible);

        List<Entry>? Column() => _byColumn.Value.TryGetValue(name, out var found) ? found : null;

        MemberInfo? First(List<Entry>? entries, string? exact, bool? visible)
        {
            if (entries is null)
            {
                return null;
            }

            foreach (var entry in entries)
            {
                if ((exact is null || string.Equals(entry.Member.Name, exact, StringComparison.Ordinal))
                    && (visible is null || entry.Visible == visible)
                    && (kind is null || (kind == MemberKind.Property) == entry.Member is PropertyInfo)
                    && (indexTypes is null || entry.Member is not PropertyInfo property
                        || MemberResolver.ParametersMatch(property.GetIndexParameters(), indexTypes))
                    && entry.Serves(use, publicOnly))
                {
                    return entry.Member;
                }
            }

            return null;
        }
    }

    // Properties before fields, and what a type declares before what it inherits.
    private static List<Entry> Read(Type type)
    {
        var properties = new List<Entry>();
        var contracts = new List<Entry>();
        var fields = new List<Entry>();
        var level = 0;

        for (var current = type; current is not null; current = current.BaseType, level++)
        {
            foreach (var property in current.GetProperties(Declared))
            {
                properties.Add(new Entry(property, level, ofContract: false, accessible: true));
            }

            foreach (var field in current.GetFields(Declared))
            {
                fields.Add(new Entry(field, level, ofContract: false, accessible: true));
            }
        }

        foreach (var contract in type.GetInterfaces())
        {
            // What a class implements explicitly is reached through the contract, unless the contract itself is hidden.
            var accessible = type.IsInterface || contract.IsVisible;
            foreach (var property in contract.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                contracts.Add(new Entry(property, level, ofContract: true, accessible));
            }
        }

        properties.AddRange(contracts);
        properties.AddRange(fields);
        return properties;
    }

    private static Dictionary<string, List<Entry>> Group(IEnumerable<Entry> entries, Func<Entry, string?> key)
    {
        var groups = new Dictionary<string, List<Entry>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (key(entry) is not { } name)
            {
                continue;
            }

            if (!groups.TryGetValue(name, out var group))
            {
                groups[name] = group = [];
            }

            group.Add(entry);
        }

        return groups;
    }

    private sealed class Entry
    {
        private readonly bool _readable;
        private readonly bool _writable;
        private readonly bool _static;
        private readonly bool _indexer;

        public Entry(MemberInfo member, int level, bool ofContract, bool accessible)
        {
            Member = member;
            Level = level;
            OfContract = ofContract;

            if (member is PropertyInfo property)
            {
                _readable = accessible && property.GetMethod is { IsPublic: true };
                _writable = accessible && property.SetMethod is { IsPublic: true };
                _static = (property.GetMethod ?? property.SetMethod) is { IsStatic: true };
                _indexer = property.GetIndexParameters().Length > 0;
            }
            else
            {
                var field = (FieldInfo)member;
                _readable = field.IsPublic;
                _writable = field.IsPublic && !field.IsInitOnly && !field.IsLiteral;
                _static = field.IsStatic;
            }
        }

        public MemberInfo Member { get; }

        public int Level { get; }

        public bool OfContract { get; }

        public bool Visible => _readable || _writable;

        public bool Serves(MemberUse use, bool publicOnly) => use switch
        {
            MemberUse.ReadInstance => !_static && !_indexer && (!publicOnly || _readable),
            MemberUse.ReadStatic => _static && !_indexer && (!publicOnly || _readable),
            MemberUse.Index => _indexer && (!publicOnly || _readable),
            MemberUse.Bind => !_static && !_indexer && (!publicOnly || _writable),
            MemberUse.BindInside => !_static && !_indexer && (!publicOnly || _readable),
            _ => !publicOnly || Visible,
        };
    }
}
