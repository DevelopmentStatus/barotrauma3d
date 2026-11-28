using System.Runtime.CompilerServices;

// The build references publicized copies of the game assemblies; the shipping game keeps internal types.
[assembly: IgnoresAccessChecksTo("Barotrauma")]

namespace System.Runtime.CompilerServices
{
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    internal sealed class IgnoresAccessChecksToAttribute(string assemblyName) : Attribute
    {
        public string AssemblyName { get; } = assemblyName;
    }
}

namespace BarotraumaAutoPlay
{
    internal static class Log
    {
        internal const string FileName = "barotrauma-autoplay.log";

        internal static void Write(string message)
        {
            string line = $"{DateTimeOffset.Now:O} [AutoPlay] {message}";
            try
            {
                File.AppendAllText(Path.Combine(AppContext.BaseDirectory, FileName), line + Environment.NewLine);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine(line);
            }
        }
    }
}
