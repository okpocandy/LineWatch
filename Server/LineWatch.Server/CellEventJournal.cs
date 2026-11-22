using System.Text;
using System.Text.Json;

namespace LineWatch.Server;

public sealed record CellEvent(string Type, DateTimeOffset RecordedAtUtc, CellCommand Command);

// One JSON object per line. This is an audit trail, not command recovery storage.
public sealed class CellEventJournal(string path)
{
    private readonly object gate = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void Append(string type, CellCommand command)
    {
        var line = JsonSerializer.Serialize(new CellEvent(type, DateTimeOffset.UtcNow, command), Json) + "\n";
        lock (gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.AppendAllText(path, line, new UTF8Encoding(false));
        }
    }

    public CellEvent[] Recent(string cellId, int limit)
    {
        lock (gate)
        {
            var recent = new Queue<CellEvent>();
            try
            {
                foreach (var line in File.ReadLines(path))
                {
                    var item = JsonSerializer.Deserialize<CellEvent>(line, Json)
                        ?? throw new JsonException("Empty event record.");
                    if (item.Command.CellId != cellId) continue;
                    recent.Enqueue(item);
                    if (recent.Count > limit) recent.Dequeue();
                }
            }
            catch (FileNotFoundException) { return []; }
            catch (DirectoryNotFoundException) { return []; }
            return recent.Reverse().ToArray();
        }
    }
}
