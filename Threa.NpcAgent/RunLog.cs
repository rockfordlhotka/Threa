namespace Threa.NpcAgent;

/// <summary>Writes what happens to the console and to a file of its own for each run.</summary>
public sealed class RunLog : IDisposable
{
    private readonly Lock _lock = new();
    private StreamWriter? _file;

    /// <param name="folder">Where the files go; empty for the user's local application data.</param>
    public RunLog(string folder)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(folder))
            {
                folder = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
                    "threa-npc-agent");
            }
            Directory.CreateDirectory(folder);
            Path = System.IO.Path.GetFullPath(System.IO.Path.Combine(folder, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Environment.ProcessId}.log"));
            _file = new StreamWriter(Path) { AutoFlush = true };
            Write($"Logging to {Path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Write($"There is no log file for this run: {ex.Message}");
        }
    }

    public string? Path { get; }

    public void Write(string line)
    {
        line = $"{DateTime.Now:HH:mm:ss} {line}";
        lock (_lock)
        {
            Console.WriteLine(line);
            WriteToFile(line);
        }
    }

    /// <summary>For what the GM typed: it is on the console already.</summary>
    public void WriteTyped(string line)
    {
        lock (_lock)
            WriteToFile($"{DateTime.Now:HH:mm:ss} > {line}");
    }

    private void WriteToFile(string line)
    {
        try
        {
            _file?.WriteLine(line);
        }
        catch (IOException ex)
        {
            _file = null; // the game goes on without it
            Console.WriteLine($"The log file can't be written any more: {ex.Message}");
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _file?.Dispose();
            _file = null;
        }
    }
}
