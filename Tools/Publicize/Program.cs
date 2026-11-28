using Mono.Cecil;

// Usage: Publicize <output directory> <assembly>...
// The copies are compile-time references only; the game always loads its own assemblies.
if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: Publicize <output directory> <assembly>...");
    return 1;
}

string output = Path.GetFullPath(args[0]);
Directory.CreateDirectory(output);
var resolver = new DefaultAssemblyResolver();
foreach (string input in args.Skip(1)) { resolver.AddSearchDirectory(Path.GetDirectoryName(Path.GetFullPath(input))!); }

foreach (string input in args.Skip(1))
{
    using var assembly = AssemblyDefinition.ReadAssembly(input, new ReaderParameters { AssemblyResolver = resolver });
    foreach (TypeDefinition type in assembly.MainModule.GetTypes())
    {
        if (type.IsNested) { type.IsNestedPublic = true; } else { type.IsPublic = true; }

        // An event and its backing field share a name; keeping the field private avoids ambiguous references.
        var eventNames = type.Events.Select(e => e.Name).ToHashSet();
        foreach (FieldDefinition field in type.Fields)
        {
            if (!eventNames.Contains(field.Name)) { field.IsPublic = true; }
        }
        foreach (MethodDefinition method in type.Methods)
        {
            // Overrides keep their access: making them public while the base stays protected breaks derived types.
            if (method.IsVirtual && !method.IsNewSlot) { continue; }
            method.IsPublic = true;
        }
    }
    string destination = Path.Combine(output, Path.GetFileName(input));
    assembly.Write(destination);
    Console.WriteLine($"Publicized {Path.GetFileName(input)} -> {destination}");
}
return 0;
