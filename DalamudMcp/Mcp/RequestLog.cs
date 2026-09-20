namespace DalamudMcp.Mcp;

/// <param name="Time">受け付けた時刻。</param>
/// <param name="Method">JSON-RPC メソッド名。</param>
/// <param name="ToolName">tools/call のときのツール名。</param>
/// <param name="StatusCode">返した HTTP ステータス。</param>
/// <param name="DurationMs">処理にかかった時間。</param>
/// <param name="Error">エラーだった場合の内容。</param>
public sealed record RequestLogEntry(
    DateTime Time,
    string Method,
    string? ToolName,
    int StatusCode,
    long DurationMs,
    string? Error)
{
    public bool IsError => StatusCode is not (200 or 202) || Error is not null;

    public string Describe()
    {
        var label = ToolName is null ? Method : $"{Method} {ToolName}";
        var suffix = Error is null ? "" : $" — {Error}";

        return $"{Time:HH:mm:ss} [{StatusCode}] {label} ({DurationMs} ms){suffix}";
    }
}

/// <summary>
/// 直近のリクエストの記録。
///
/// 「クライアントから繋がっているのか」「どのツールが呼ばれて何秒かかったか」を
/// ゲーム内から見られるようにするためのもの。MCP 越しには公開しない。
/// </summary>
public static class RequestLog
{
    private const int MaxEntries = 200;

    private static readonly LinkedList<RequestLogEntry> Entries = new();
    private static readonly Lock Sync = new();

    public static int Total { get; private set; }

    public static void Add(RequestLogEntry entry)
    {
        lock (Sync)
        {
            Entries.AddLast(entry);
            Total++;

            while (Entries.Count > MaxEntries)
            {
                Entries.RemoveFirst();
            }
        }
    }

    /// <summary>古い順。</summary>
    public static RequestLogEntry[] Snapshot()
    {
        lock (Sync)
        {
            return [.. Entries];
        }
    }

    public static RequestLogEntry? Last()
    {
        lock (Sync)
        {
            return Entries.Last?.Value;
        }
    }

    public static void Clear()
    {
        lock (Sync)
        {
            Entries.Clear();
        }
    }
}
