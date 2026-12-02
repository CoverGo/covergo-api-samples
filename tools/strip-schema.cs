#:package HotChocolate.Language@16.7.8
#:property ManagePackageVersionsCentrally=false
#:property PublishAot=false

// Makes a schema downloaded from a CoverGo gateway usable for Strawberry Shake code generation, and
// safe to commit to a public repository.
//
//   dotnet run tools/strip-schema.cs -- <downloaded.graphql> <schema.graphql>
//
// Why each step exists:
// - The deployed V1 gateway also exposes a RequestManager surface (types prefixed "requestManager")
//   that no sample uses. It declares interfaces nothing implements, and Strawberry Shake refuses the
//   whole schema with SCHEMA_INTERFACE_NO_IMPL. It is removed, along with every field, argument or
//   union member left pointing at a removed type, repeated until nothing dangles.
// - Interfaces with no implementing type are removed for the same reason.
// - Descriptions and deprecation reasons are dropped. They are internal notes (ticket keys,
//   customer names), and code generation does not need them; the @deprecated marker itself stays.

using HotChocolate.Language;

const string RemovedPrefix = "requestManager";
string[] builtInScalars = ["String", "Int", "Float", "Boolean", "ID"];

if (args.Length != 2)
{
    Console.Error.WriteLine("usage: dotnet run tools/strip-schema.cs -- <downloaded.graphql> <schema.graphql>");
    return 1;
}

var definitions = Utf8GraphQLParser.Parse(File.ReadAllText(args[0])).Definitions.ToList();
var before = definitions.Count;
definitions.RemoveAll(d => d is ITypeDefinitionNode t && t.Name.Value.StartsWith(RemovedPrefix, StringComparison.Ordinal));
Console.WriteLine($"Removed {before - definitions.Count} {RemovedPrefix} type definitions.");

var changed = true;
while (changed)
{
    changed = false;

    var implemented = definitions.OfType<ObjectTypeDefinitionNode>()
        .SelectMany(o => o.Interfaces.Select(i => i.Name.Value))
        .ToHashSet();
    foreach (var orphan in definitions.OfType<InterfaceTypeDefinitionNode>().Where(i => !implemented.Contains(i.Name.Value)).ToList())
    {
        Console.WriteLine($"Removed interface with no implementing type: {orphan.Name.Value}");
        definitions.Remove(orphan);
        changed = true;
    }

    var defined = definitions.OfType<ITypeDefinitionNode>().Select(t => t.Name.Value).Concat(builtInScalars).ToHashSet();
    bool Resolves(ITypeNode type) => defined.Contains(NamedType(type));
    bool FieldResolves(FieldDefinitionNode f) => Resolves(f.Type) && f.Arguments.All(a => Resolves(a.Type));

    for (var i = 0; i < definitions.Count; i++)
    {
        var pruned = definitions[i] switch
        {
            ObjectTypeDefinitionNode o => o
                .WithFields(o.Fields.Where(FieldResolves).ToList())
                .WithInterfaces(o.Interfaces.Where(n => defined.Contains(n.Name.Value)).ToList()),
            InterfaceTypeDefinitionNode o => o
                .WithFields(o.Fields.Where(FieldResolves).ToList())
                .WithInterfaces(o.Interfaces.Where(n => defined.Contains(n.Name.Value)).ToList()),
            InputObjectTypeDefinitionNode o => o.WithFields(o.Fields.Where(f => Resolves(f.Type)).ToList()),
            UnionTypeDefinitionNode u => u.WithTypes(u.Types.Where(n => defined.Contains(n.Name.Value)).ToList()),
            var other => other,
        };

        if (!pruned.Equals(definitions[i], SyntaxComparison.Syntax))
        {
            definitions[i] = pruned;
            changed = true;
        }
    }

    // A type left with no fields or members is invalid GraphQL, so it goes too, and the loop runs again.
    changed |= definitions.RemoveAll(d => d switch
    {
        ObjectTypeDefinitionNode o => o.Fields.Count == 0,
        InterfaceTypeDefinitionNode o => o.Fields.Count == 0,
        InputObjectTypeDefinitionNode o => o.Fields.Count == 0,
        UnionTypeDefinitionNode u => u.Types.Count == 0,
        _ => false,
    }) > 0;
}

var stripped = new DocumentNode(definitions.Select(StripNotes).ToList());
File.WriteAllText(args[1], stripped.ToString(indented: true) + Environment.NewLine);
Console.WriteLine($"Wrote {args[1]}: {definitions.Count} definitions.");
return 0;

static string NamedType(ITypeNode type) => type switch
{
    NonNullTypeNode n => NamedType(n.Type),
    ListTypeNode l => NamedType(l.Type),
    NamedTypeNode n => n.Name.Value,
    _ => throw new InvalidOperationException($"Unexpected type node {type.Kind}"),
};

static IReadOnlyList<DirectiveNode> WithoutReasons(IReadOnlyList<DirectiveNode> directives) =>
    directives.Select(d => d.Name.Value == "deprecated" ? new DirectiveNode("deprecated") : d).ToList();

static InputValueDefinitionNode StripValue(InputValueDefinitionNode v) =>
    v.WithDescription(null).WithDirectives(WithoutReasons(v.Directives));

static FieldDefinitionNode StripField(FieldDefinitionNode f) =>
    f.WithDescription(null).WithDirectives(WithoutReasons(f.Directives)).WithArguments(f.Arguments.Select(StripValue).ToList());

static IDefinitionNode StripNotes(IDefinitionNode definition) => definition switch
{
    ObjectTypeDefinitionNode o => o.WithDescription(null).WithFields(o.Fields.Select(StripField).ToList()),
    InterfaceTypeDefinitionNode o => o.WithDescription(null).WithFields(o.Fields.Select(StripField).ToList()),
    InputObjectTypeDefinitionNode o => o.WithDescription(null).WithFields(o.Fields.Select(StripValue).ToList()),
    EnumTypeDefinitionNode e => e.WithDescription(null).WithValues(e.Values
        .Select(v => v.WithDescription(null).WithDirectives(WithoutReasons(v.Directives))).ToList()),
    UnionTypeDefinitionNode u => u.WithDescription(null),
    ScalarTypeDefinitionNode s => s.WithDescription(null),
    DirectiveDefinitionNode d => d.WithDescription(null).WithArguments(d.Arguments.Select(StripValue).ToList()),
    var other => other,
};
