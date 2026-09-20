using System.Text.Json.Nodes;
using DalamudMcp.Logging;

namespace DalamudMcp.Mcp.Tools;

/// <summary>
/// ログ取得の経路。
///   get_log         … dalamud.log の tail。対象プラグインを改造せず全プラグインのログが取れる
///   get_log_sources … tail に出ているソース名の一覧
///   get_events      … IPC で push された構造化イベント
///
/// どれもファイル / メモリを読むだけなのでゲームスレッドには触らない。
/// ゲームが固まっていても応答できる（止まった原因を調べるのに都合がよい）。
/// </summary>
public static class LogTools
{
    public static void RegisterAll(ToolRegistry registry)
    {
        registry.Register(new McpTool(
            Name: "get_log",
            Title: "Dalamud log tail",
            Description:
                "Read the tail of dalamud.log, which carries the log output of every loaded plugin. "
              + "Filter by source (plugin name), minimum level, substring, regex, and age. "
              + "This does not touch the game thread, so it still answers while the game is frozen. "
              + "Only the last scanBytes of the file are scanned, so very old lines are not visible.",
            InputSchema: new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["properties"] = new JsonObject
                {
                    ["lines"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 1,
                        ["maximum"] = DalamudLogTail.MaxLines,
                        ["description"] = $"Maximum lines to return (default {DalamudLogTail.DefaultLines}).",
                    },
                    ["source"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Only lines whose source contains this, case-insensitive (e.g. AutoTreasure).",
                    },
                    ["minLevel"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["enum"] = new JsonArray("VRB", "DBG", "INF", "WRN", "ERR", "FTL"),
                        ["description"] = "Only lines at this level or above.",
                    },
                    ["contains"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Only lines whose message contains this, case-insensitive.",
                    },
                    ["pattern"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Only lines whose message matches this regular expression.",
                    },
                    ["sinceMinutes"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = 0,
                        ["description"] = "Only lines from the last N minutes.",
                    },
                    ["scanBytes"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 4096,
                        ["maximum"] = DalamudLogTail.MaxScanBytes,
                        ["description"] =
                            $"How many bytes to read from the end of the file (default {DalamudLogTail.DefaultScanBytes}). "
                          + "Raise this to look further back.",
                    },
                },
            },
            Kind: ToolKind.ReadOnly,
            Handler: GetLogAsync));

        registry.Register(new McpTool(
            Name: "get_log_sources",
            Title: "Log sources",
            Description:
                "List the source names present in the scanned tail of dalamud.log, with line counts and the last "
              + "time each one logged. Use it to find the exact source name to pass to get_log.",
            InputSchema: new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["properties"] = new JsonObject
                {
                    ["scanBytes"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 4096,
                        ["maximum"] = DalamudLogTail.MaxScanBytes,
                        ["description"] = "How many bytes to read from the end of the file.",
                    },
                },
            },
            Kind: ToolKind.ReadOnly,
            Handler: GetLogSourcesAsync));

        registry.Register(new McpTool(
            Name: "get_events",
            Title: "Pushed events",
            Description:
                "Structured events that plugins pushed through the DalamudMcp.Log.Push IPC, newest last. "
              + "Unlike get_log these are machine-readable: a plugin can report which phase it reached and why it "
              + "stopped. Filter by source and sequence number.",
            InputSchema: new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["properties"] = new JsonObject
                {
                    ["count"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 1,
                        ["maximum"] = 2000,
                        ["description"] = "Maximum events to return (default 100, newest kept).",
                    },
                    ["source"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Only events whose source contains this, case-insensitive.",
                    },
                    ["afterSequence"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 0,
                        ["description"] = "Only events with a sequence number greater than this, for polling.",
                    },
                },
            },
            Kind: ToolKind.ReadOnly,
            Handler: GetEventsAsync));
    }

    private static Task<JsonNode?> GetLogAsync(JsonObject arguments)
    {
        var options = new DalamudLogTail.Options(
            Lines: Int(arguments, "lines") is { } lines ? (int)lines : DalamudLogTail.DefaultLines,
            Source: Text(arguments, "source"),
            MinLevel: Text(arguments, "minLevel"),
            Contains: Text(arguments, "contains"),
            Pattern: Text(arguments, "pattern"),
            SinceMinutes: Number(arguments, "sinceMinutes"),
            ScanBytes: Int(arguments, "scanBytes") ?? DalamudLogTail.DefaultScanBytes);

        return Task.FromResult<JsonNode?>(DalamudLogTail.Read(options));
    }

    private static Task<JsonNode?> GetLogSourcesAsync(JsonObject arguments)
        => Task.FromResult<JsonNode?>(
            DalamudLogTail.Sources(Int(arguments, "scanBytes") ?? DalamudLogTail.DefaultScanBytes));

    private static Task<JsonNode?> GetEventsAsync(JsonObject arguments)
    {
        var count = Int(arguments, "count") is { } value ? Math.Clamp((int)value, 1, 2000) : 100;
        var source = Text(arguments, "source");
        var afterSequence = Int(arguments, "afterSequence") ?? -1;

        var selected = EventBuffer.Snapshot()
            .Where(e => source is null || e.Source.Contains(source, StringComparison.OrdinalIgnoreCase))
            .Where(e => e.Sequence > afterSequence)
            .ToList();

        var returned = selected.Count > count ? selected[^count..] : selected;
        var events = new JsonArray();

        foreach (var entry in returned)
        {
            events.Add(entry.ToJson());
        }

        return Task.FromResult<JsonNode?>(new JsonObject
        {
            ["available"] = true,
            ["ipcName"] = LogIpc.PushName,
            ["totalReceived"] = EventBuffer.TotalReceived,
            ["buffered"] = EventBuffer.Count,
            ["matched"] = selected.Count,
            ["returned"] = events.Count,
            ["events"] = events,
            ["note"] = EventBuffer.TotalReceived == 0
                ? "No plugin has pushed an event yet. See docs/TOOLS.md for the sender snippet."
                : null,
        });
    }

    // ── 引数の取り出し ──────────────────────────────────────────

    private static string? Text(JsonObject arguments, string key)
    {
        var value = arguments[key]?.GetValue<string>();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static long? Int(JsonObject arguments, string key)
        => arguments[key] is { } node && node.GetValueKind() == System.Text.Json.JsonValueKind.Number
            ? node.GetValue<long>()
            : null;

    private static double? Number(JsonObject arguments, string key)
        => arguments[key] is { } node && node.GetValueKind() == System.Text.Json.JsonValueKind.Number
            ? node.GetValue<double>()
            : null;
}
