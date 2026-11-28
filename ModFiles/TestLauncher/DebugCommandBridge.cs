using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;
using Barotrauma3D.Rendering;

internal sealed class DebugCommandBridge
{
    private readonly string inbox;
    private readonly Assembly game;
    private readonly object? sandboxSession;
    private readonly SmokeRenderer? renderer;
    private readonly MethodInfo executeCommand;
    private readonly FieldInfo activeQuestion;
    private long nextPoll;

    [ThreadStatic]
    private static List<string>? commandOutput;

    private DebugCommandBridge(Assembly game, object? sandboxSession, SmokeRenderer? renderer)
    {
        Type console = game.GetType("Barotrauma.DebugConsole", throwOnError: true)!;
        executeCommand = AccessTools.DeclaredMethod(console, "ExecuteCommand", [typeof(string)])
            ?? throw new MissingMethodException(console.FullName, "ExecuteCommand");
        activeQuestion = AccessTools.DeclaredField(console, "activeQuestionCallback")
            ?? throw new MissingFieldException(console.FullName, "activeQuestionCallback");

        object handler = AccessTools.DeclaredField(console, "MessageHandler").GetValue(null)!;
        MethodInfo register = AccessTools.DeclaredMethod(handler.GetType(), "Register");
        ParameterInfo[] registration = register.GetParameters();
        Type outputType = handler.GetType().GetGenericArguments()[0];
        ParameterExpression message = Expression.Parameter(outputType, "message");
        MethodCallExpression record = Expression.Call(
            AccessTools.DeclaredMethod(typeof(DebugCommandBridge), nameof(RecordMessage)),
            Expression.Field(message, "Text"), Expression.Field(message, "IsCommand"));
        Delegate listener = Expression.Lambda(registration[1].ParameterType, record, message).Compile();
        object listenerId = Activator.CreateInstance(registration[0].ParameterType, "barotrauma3d.test-launch.console")!;
        register.Invoke(handler, [listenerId, listener]);

        this.game = game;
        this.sandboxSession = sandboxSession;
        this.renderer = renderer;
        string root = Path.Combine(AppContext.BaseDirectory, "debug-console");
        string id = Guid.NewGuid().ToString("N");
        inbox = Directory.CreateDirectory(Path.Combine(root, id)).FullName;
        WriteAtomic(Path.Combine(root, "ready.txt"), id);
        TestLog.Write($"Debug console bridge ready ({id}).");
    }

    internal static void TryOpen(Assembly game, object? sandboxSession, SmokeRenderer? renderer, out DebugCommandBridge? bridge)
    {
        bridge = null;
        try
        {
            bridge = new DebugCommandBridge(game, sandboxSession, renderer);
        }
        catch (Exception error)
        {
            TestLog.Write($"Debug console bridge unavailable. {error}");
        }
    }

    internal void Poll(bool hasConnection, object? currentSession, bool gameScreenSelected)
    {
        long now = Environment.TickCount64;
        if (now < nextPoll) { return; }
        nextPoll = now + 200;

        try
        {
            string? request = Directory.EnumerateFiles(inbox, "*.command").FirstOrDefault();
            if (request is null) { return; }

            string resultPath = Path.ChangeExtension(request, ".result");
            string command = new FileInfo(request).Length <= 4096 ? File.ReadAllText(request) : "";
            File.Delete(request);
            string response;
            try
            {
                response = hasConnection || currentSession is null || !gameScreenSelected
                    ? "Rejected: no offline round is active."
                    : Execute(command, currentSession);
            }
            catch (Exception error)
            {
                // Reply with the failure, so the sender reports it instead of timing out.
                TestLog.Write($"Debug command '{command}' failed. {error}");
                response = $"Failed: {error.GetBaseException().GetType().Name}: {error.GetBaseException().Message} (details in the test log).";
            }
            WriteAtomic(resultPath, response);
        }
        catch (Exception error)
        {
            TestLog.Write($"Debug console bridge failed to process a request. {error}");
        }
    }

    private string Execute(string command, object session)
    {
        if (command == ":status") { return new SandboxPresentation(game, session).Status(); }
        if (command.StartsWith(":3d ", StringComparison.Ordinal))
        {
            return renderer?.Command(command[4..].Trim()) ?? "The 3D renderer hook is unavailable.";
        }

        if (!ReferenceEquals(session, sandboxSession))
        {
            return "Use the in-game console for Barotrauma commands in this round.";
        }

        if (string.IsNullOrWhiteSpace(command) || command.IndexOfAny(['\r', '\n', '\0']) >= 0)
        {
            return "Rejected: send one nonempty console command under 4096 bytes.";
        }

        if (activeQuestion.GetValue(null) is not null)
        {
            return "Rejected: answer or dismiss the pending question in the game console first.";
        }

        var lines = new List<string>();
        commandOutput = lines;
        try
        {
            executeCommand.Invoke(null, [command]);
            return lines.Count == 0 ? "Command dispatched. The console returned no immediate output." : string.Join(Environment.NewLine, lines);
        }
        catch (Exception error)
        {
            lines.Add($"Command failed: {error.GetBaseException().Message}");
            return string.Join(Environment.NewLine, lines);
        }
        finally
        {
            commandOutput = null;
        }
    }

    private static void RecordMessage(string message, bool isCommand)
    {
        if (!isCommand && !string.IsNullOrEmpty(message))
        {
            commandOutput?.Add(message);
        }
    }

    private static void WriteAtomic(string path, string content)
    {
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, content);
        File.Move(temporary, path, overwrite: true);
    }
}
