internal static class TestLog
{
    internal static string FileName { get; set; } = "barotrauma3d-test.log";

    internal static void Write(string message)
    {
        string line = $"{DateTimeOffset.Now:O} [Barotrauma3D] {message}";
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
