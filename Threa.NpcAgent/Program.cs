using System.Reflection;
using Microsoft.Extensions.Configuration;

namespace Threa.NpcAgent;

/// <summary>The command line: reads the settings, plays the table, and takes what the GM types.</summary>
/// <remarks>A named class, not top-level statements: the web app's <c>Program</c> is what the tests start.</remarks>
public static class AgentProgram
{
    private const string Help = """
        Type what you want the NPCs to do ("make five bandits and a leader", "the captain retreats"), or:
          model <name>   use another model from now on
          models         list the models
          quit           stop
        """;

    public static async Task<int> Main(string[] args)
    {
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        try
        {
            var settings = ReadSettings(args);
            var model = ChatModels.Create(settings, settings.DefaultModel);
            // No timeout: a proposal may wait an hour for the GM
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            await using var table = new McpTable(new Uri(settings.Table.Url), settings.Table.Key, http);
            var runner = new AgentRunner(table, model, ReadPrompt(), Log);
            Console.WriteLine(Help);
            _ = Task.Run(() => ReadConsole(runner, settings, stop), CancellationToken.None);
            await runner.RunAsync(stop.Token);
            return 0;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return 0;
        }
        catch (Exception ex) when (ex is SettingsException or TableKeyException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    /// <summary>npcagent.json, then user secrets, then THREA_AGENT_ environment variables, then the command line.</summary>
    public static AgentSettings ReadSettings(string[] args)
    {
        AgentSettings settings;
        try
        {
            settings = new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("npcagent.json", optional: true)
                .AddUserSecrets(typeof(AgentProgram).Assembly, optional: true)
                .AddEnvironmentVariables("THREA_AGENT_")
                .AddCommandLine(args, new Dictionary<string, string> { ["--model"] = "DefaultModel", ["--url"] = "Table:Url" })
                .Build()
                .Get<AgentSettings>() ?? new AgentSettings();
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or InvalidOperationException)
        {
            throw new SettingsException($"The settings can't be read: {ex.Message}");
        }
        if (string.IsNullOrWhiteSpace(settings.Table.Key))
            throw new SettingsException("Table:Key is not set: create the agent key on the GM table page, and set it as README.md says.");
        if (!Uri.TryCreate(settings.Table.Url, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
            throw new SettingsException("Table:Url is not a web address: give the one the GM table page shows (--url https://.../mcp).");
        return settings;
    }

    /// <summary>The agent's own prompt, then the server's guide.</summary>
    public static string ReadPrompt() => Resource("Prompt.md") + Resource("SKILL.md");

    private static string Resource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"{name} isn't in the program.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    private static void ReadConsole(AgentRunner runner, AgentSettings settings, CancellationTokenSource stop)
    {
        while (Console.ReadLine() is { } line)
        {
            line = line.Trim();
            var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            switch (words)
            {
                case []:
                    break;
                case ["quit"]:
                    stop.Cancel();
                    return;
                case ["models"]:
                    Log(string.Join(", ", settings.Models.Select(m => $"{m.Key} ({m.Value.ModelId})")) + $"; now using {runner.Model.Name}");
                    break;
                case ["model", var name]:
                    try
                    {
                        runner.Model = ChatModels.Create(settings, name);
                        Log($"Playing with {runner.Model.Name} from the next decision.");
                    }
                    catch (SettingsException ex)
                    {
                        Log(ex.Message);
                    }
                    break;
                default:
                    runner.Instruct(line);
                    break;
            }
        }
    }

    private static void Log(string line) => Console.WriteLine($"{DateTime.Now:HH:mm:ss} {line}");
}
