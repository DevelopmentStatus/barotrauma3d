using System.Reflection;
using System.Runtime.Loader;

// The .NET host calls this entry point before the game's Main method.
internal static class StartupHook
{
    public static void Initialize()
    {
        string[] args = Environment.GetCommandLineArgs();
        if (!args.Contains("--barotrauma3d-test", StringComparer.Ordinal) ||
            !string.Equals(Path.GetFileNameWithoutExtension(args[0]), "Barotrauma", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            AssemblyLoadContext.Default.Resolving += ResolveHarmonyDependency;
            Assembly game = AssemblyLoadContext.Default.LoadFromAssemblyPath(
                Path.Combine(AppContext.BaseDirectory, "Barotrauma.dll"));
            string submarine = Option(args, "sub") ?? (args.Contains("--barotrauma3d-corridor", StringComparer.Ordinal) ? "TestCorridor"
                : args.Contains("--barotrauma3d-mule", StringComparer.Ordinal) ? "Mule"
                : args.Contains("--barotrauma3d-r29", StringComparer.Ordinal) ? "R-29" : "Humpback");
            float? difficulty = float.TryParse(Option(args, "difficulty"), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out float parsed) ? parsed : null;
            SandboxStartup.Install(game, args.Contains("--barotrauma3d-campaign", StringComparer.Ordinal), submarine,
                args.Contains("--barotrauma3d-beacon", StringComparer.Ordinal),
                Option(args, "biome"), Option(args, "seed"), difficulty);
        }
        catch (Exception error)
        {
            TestLog.Write($"Hook unavailable. Continuing normal startup. {error}");
        }
    }

    private static string? Option(string[] args, string name)
    {
        string prefix = $"--barotrauma3d-{name}=";
        string? value = args.LastOrDefault(arg => arg.StartsWith(prefix, StringComparison.Ordinal))?[prefix.Length..];
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static Assembly? ResolveHarmonyDependency(AssemblyLoadContext context, AssemblyName assemblyName)
    {
        string? name = assemblyName.Name;
        if (name is null || (name != "0Harmony" && !name.StartsWith("MonoMod.", StringComparison.Ordinal) &&
            name != "Mono.Cecil" && !name.StartsWith("Mono.Cecil.", StringComparison.Ordinal)))
        {
            return null;
        }

        string path = Path.Combine(AppContext.BaseDirectory, name + ".dll");
        return File.Exists(path) ? context.LoadFromAssemblyPath(path) : null;
    }
}

