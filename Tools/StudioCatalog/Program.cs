using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Text.Json;

if (args.Length != 3) { Console.Error.WriteLine("StudioCatalog <Barotrauma source root> <game version> <output.json>"); return 1; }
var root = Path.GetFullPath(args[0]);
var shared = Path.Combine(root, "Barotrauma", "BarotraumaShared", "SharedSource");
var classes = new SortedDictionary<string, List<ClassDeclarationSyntax>>(StringComparer.Ordinal);
foreach (var file in Directory.EnumerateFiles(shared, "*.cs", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
{
    var tree = CSharpSyntaxTree.ParseText(File.ReadAllText(file), new CSharpParseOptions(preprocessorSymbols: ["CLIENT", "WINDOWS"]), file);
    foreach (var type in tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>())
    {
        string ns = string.Join(".", type.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse().Select(n => n.Name));
        if (!ns.StartsWith("Barotrauma", StringComparison.Ordinal) || type.Ancestors().OfType<TypeDeclarationSyntax>().Any()) { continue; }
        string name = type.Identifier.ValueText;
        if (!classes.TryGetValue(name, out var parts)) { classes[name] = parts = []; }
        parts.Add(type);
    }
}
string? Parent(string name) => classes[name].SelectMany(t => t.BaseList?.Types.Select(b => b.Type.ToString().Split('.').Last()) ?? [])
    .FirstOrDefault(classes.ContainsKey);
bool Component(string name)
{
    var seen = new HashSet<string>();
    while (seen.Add(name) && classes.ContainsKey(name))
    {
        if (name == "ItemComponent") { return true; }
        if (Parent(name) is not string parent) { break; }
        name = parent;
    }
    return false;
}
var types = new SortedDictionary<string, object>(StringComparer.Ordinal);
foreach (var (name, parts) in classes.Where(pair => Component(pair.Key)))
{
    var members = new SortedDictionary<string, object>(StringComparer.Ordinal);
    foreach (var p in parts.SelectMany(t => t.Members.OfType<PropertyDeclarationSyntax>()))
    {
        var attrs = p.AttributeLists.SelectMany(g => g.Attributes);
        var serialize = attrs.FirstOrDefault(a => a.Name.ToString() is "Serialize" or "SerializeAttribute");
        if (serialize == null && !p.Modifiers.Any(SyntaxKind.PublicKeyword)) { continue; }
        var loc = p.GetLocation().GetLineSpan();
        string type = p.Type.ToString();
        var arguments = serialize?.ArgumentList?.Arguments;
        var defaultArg = arguments?.FirstOrDefault(a => a.NameColon?.Name.Identifier.Text == "defaultValue") ??
                         arguments?.FirstOrDefault(a => a.NameColon == null && a.NameEquals == null);
        var description = arguments?.FirstOrDefault(a => a.NameColon?.Name.Identifier.Text == "description")?.Expression
            as LiteralExpressionSyntax;
        var summary = p.GetLeadingTrivia().Select(t => t.GetStructure()).OfType<DocumentationCommentTriviaSyntax>()
            .SelectMany(d => d.Content.OfType<XmlElementSyntax>()).FirstOrDefault(x => x.StartTag.Name.LocalName.Text == "summary");
        string? help = description?.Token.ValueText;
        if (help == null && summary != null)
        {
            string words = string.Join("", summary.Content.Select(x => x is XmlEmptyElementSyntax e
                ? e.Attributes.OfType<XmlCrefAttributeSyntax>().FirstOrDefault()?.Cref.ToString() : x.ToString()));
            help = System.Text.RegularExpressions.Regex.Replace(words.Replace("///",""), @"\s+", " ").Trim();
        }
        // Only explicitly integrated scalar getters are advertised as live inputs.
        bool runtime = name switch {
            "Vent" => p.Identifier.Text is "OxygenFlow" or "TotalOxygenFlow" or "SmoothedTotalOxygenFlow" or "OxygenFlowBlockedTime" or "ShouldOxygenFlowToHull" or "MaxOxygenFlowToOtherVents" or "FixedOxygenConsumptionFromOtherVents",
            "OxygenGenerator" => p.Identifier.Text is "CurrFlow" or "GeneratedAmount",
            "ItemComponent" => p.Identifier.Text == "IsActive",
            "Door" => p.Identifier.Text is "OpenState" or "IsOpen",
            "Powered" => p.Identifier.Text is "Voltage" or "PowerConsumption",
            _ => false };
        members[p.Identifier.ValueText] = new { type, xml = serialize != null, runtime, description = help,
            @default = (defaultArg?.Expression as LiteralExpressionSyntax)?.Token.ValueText,
            source = Path.GetRelativePath(shared, loc.Path).Replace('\\', '/'), line = loc.StartLinePosition.Line + 1 };
    }
    types[name] = new { parent = name == "ItemComponent" ? null : Parent(name), members };
}
if (!types.ContainsKey("Vent")) { throw new InvalidDataException("Vent missing from extracted components."); }
File.WriteAllText(args[2], JsonSerializer.Serialize(new { version = 1, gameVersion = args[1], components = types }));
Console.WriteLine($"{types.Count} component types for {args[1]}"); return 0;
