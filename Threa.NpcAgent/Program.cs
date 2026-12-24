using System.Globalization;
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
          spent          what this run has cost
          limit <usd>    the most this run may cost ("limit none" for no limit)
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
            using var log = new RunLog(settings.LogFolder);
            var models = ChatModels.CreateLine(settings, settings.DefaultModel, log.Write);
            // No timeout: a proposal may wait an hour for the GM
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            await using var table = new McpTable(new Uri(settings.Table.Url), settings.Table.Key, http);
            var runner = new AgentRunner(table, models, ReadPrompt(), log.Write, spend: new SpendMeter(settings.SpendLimitUsd));
            Console.WriteLine(Help);
            _ = Task.Run(() => ReadConsole(runner, settings, log, stop), CancellationToken.None);
            try
            {
                await runner.RunAsync(stop.Token);
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or TableKeyException))
            {
                log.Write($"Stopped by an unexpected error: {ex}");
                throw;
            }
            catch (TableKeyException ex)
            {
                log.Write(ex.Message);
                return 1;
            }
            finally
            {
                log.Write(Spending(runner));
            }
            return 0;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return 0;
        }
        catch (SettingsException ex)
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
        if (settings.SpendLimitUsd < 0)
            throw new SettingsException("SpendLimitUsd can't be negative.");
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

    private static void ReadConsole(AgentRunner runner, AgentSettings settings, RunLog log, CancellationTokenSource stop)
    {
        while (Console.ReadLine() is { } line)
        {
            line = line.Trim();
            log.WriteTyped(line);
            var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            switch (words)
            {
                case []:
                    break;
                case ["quit"]:
                    stop.Cancel();
                    return;
                case ["models"]:
                    log.Write(string.Join(", ", settings.Models.Select(m =>
                                  $"{m.Key} ({m.Value.ModelId}, {(m.Value.UsdPerMillionTokens is null ? "no prices, so counted as free" : "counts toward the limit")})"))
                              + $"; now using {Names(runner)}");
                    break;
                case ["model", var name]:
                    try
                    {
                        runner.Models = ChatModels.CreateLine(settings, name, log.Write);
                        log.Write($"Playing with {Names(runner)} from the next decision.");
                    }
                    catch (SettingsException ex)
                    {
                        log.Write(ex.Message);
                    }
                    break;
                case ["spent"]:
                    log.Write(Spending(runner));
                    break;
                case ["limit", "none"]:
                    runner.SpendLimit = null;
                    log.Write(Spending(runner));
                    break;
                case ["limit", var amount] when decimal.TryParse(amount.TrimStart('$'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var limit):
                    runner.SpendLimit = limit;
                    log.Write(Spending(runner));
                    break;
                case ["limit"]:
                case ["limit", var typo] when typo[0] is '-' or '$' or '.' or ',' || char.IsAsciiDigit(typo[0]):
                    log.Write($"Type the most this run may cost in dollars, like \"limit 7.50\", or \"limit none\". {Spending(runner)}");
                    break;
                default:
                    runner.Instruct(line);
                    break;
            }
        }
    }

    private static string Names(AgentRunner runner) => string.Join(", then ", runner.Models.Select(m => m.Name));

    private static string Spending(AgentRunner runner) => string.Create(CultureInfo.InvariantCulture,
        $"This run has cost about ${runner.Spent:0.00}; {(runner.SpendLimit is { } limit ? $"the limit is ${limit:0.00}" : "there is no limit")}.");
}
