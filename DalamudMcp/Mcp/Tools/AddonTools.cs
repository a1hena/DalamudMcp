using System.Text.Json;
using System.Text.Json.Nodes;
using DalamudMcp.Game;
using DalamudMcp.Game.Actions;
using DalamudMcp.Game.Providers;

namespace DalamudMcp.Mcp.Tools;

/// <summary>
/// アドオン（UI）の中身を読むツールと、唯一の書き込み系ツール。
///
/// 書き込み系は <c>Configuration.AllowMutatingTools</c> が true のときだけ
/// `tools/list` に出る（既定は false）。
/// </summary>
public static class AddonTools
{
    public static void RegisterAll(ToolRegistry registry)
    {
        registry.Register(new McpTool(
            Name: "get_addon",
            Title: "Addon node tree",
            Description:
                "The node tree of one addon: node ids, node types, visibility, position, size, and the text of every "
              + "text node. Use it before writing code that reads or clicks a node, so the node ids come from the real "
              + "UI instead of a guess. Node counts are large, so depth and count are capped.",
            InputSchema: new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("name"),
                ["properties"] = new JsonObject
                {
                    ["name"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Addon name as get_ui_state reports it (e.g. SelectYesno, Talk, Inventory).",
                    },
                    ["index"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 1,
                        ["description"] = "1-based index when several addons share a name (default 1).",
                    },
                    ["maxDepth"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 1,
                        ["maximum"] = 20,
                        ["description"] = $"How deep to walk (default {AddonSnapshots.DefaultMaxDepth}).",
                    },
                    ["maxNodes"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 1,
                        ["maximum"] = AddonSnapshots.MaxNodesLimit,
                        ["description"] = $"Maximum nodes to return (default {AddonSnapshots.DefaultMaxNodes}).",
                    },
                    ["includeInvisible"] = new JsonObject
                    {
                        ["type"] = "boolean",
                        ["description"] = "Include nodes that are not visible (default false).",
                    },
                },
            },
            Kind: ToolKind.ReadOnly,
            Handler: GetAddonAsync));

        registry.Register(new McpTool(
            Name: "get_addon_values",
            Title: "Addon AtkValues",
            Description:
                "The AtkValue array an addon currently holds, with index, type and value. This is the best starting "
              + "point for working out the arguments of a Callback.Fire call against that addon. These are the "
              + "addon's current values, not the arguments of the last callback it received.",
            InputSchema: new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("name"),
                ["properties"] = new JsonObject
                {
                    ["name"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Addon name as get_ui_state reports it.",
                    },
                    ["index"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 1,
                        ["description"] = "1-based index when several addons share a name (default 1).",
                    },
                },
            },
            Kind: ToolKind.ReadOnly,
            Handler: GetAddonValuesAsync));

        registry.Register(new McpTool(
            Name: "find_addon_text",
            Title: "Find text in the UI",
            Description:
                "Search the text nodes of loaded addons for a substring and report which addon and node id carry it. "
              + "Use it to find the addon behind a message you can see on screen, then inspect it with get_addon.",
            InputSchema: new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("text"),
                ["properties"] = new JsonObject
                {
                    ["text"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Substring to look for, case-insensitive.",
                    },
                    ["onlyVisible"] = new JsonObject
                    {
                        ["type"] = "boolean",
                        ["description"] = "Only search addons that are visible (default true).",
                    },
                    ["limit"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 1,
                        ["maximum"] = 200,
                        ["description"] = "Maximum hits to return (default 50).",
                    },
                },
            },
            Kind: ToolKind.ReadOnly,
            Handler: FindAddonTextAsync));

        // ── ここから書き込み系 ───────────────────────────────────

        registry.Register(new McpTool(
            Name: "unsafe_fire_callback",
            Title: "Fire an addon callback (writes to the game)",
            Description:
                "WRITES TO THE GAME. Sends a callback to an addon, the same call a click on that UI would make. "
              + "The meaning of the values is addon-specific: inspect it with get_addon_values and get_addon first, "
              + "and expect wrong values to put the UI into an odd state. Refuses if the addon is not visible. "
              + "Only available while AllowMutatingTools is enabled in the plugin settings.",
            InputSchema: new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["required"] = new JsonArray("name", "values"),
                ["properties"] = new JsonObject
                {
                    ["name"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Addon name as get_ui_state reports it.",
                    },
                    ["index"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 1,
                        ["description"] = "1-based index when several addons share a name (default 1).",
                    },
                    ["values"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["items"] = new JsonObject
                        {
                            ["type"] = new JsonArray("integer", "number", "string", "boolean"),
                        },
                        ["description"] =
                            "Callback arguments in order. Whole numbers are sent as int, others as float. "
                          + "Example: SelectYesno yes is usually [0].",
                    },
                    ["updateState"] = new JsonObject
                    {
                        ["type"] = "boolean",
                        ["description"] = "The updateState flag of FireCallback (default true).",
                    },
                },
            },
            Kind: ToolKind.Mutating,
            Handler: FireCallbackAsync));
    }

    // ── ハンドラ ────────────────────────────────────────────────

    private static async Task<JsonNode?> GetAddonAsync(JsonObject arguments)
    {
        var name = RequiredText(arguments, "name");
        var index = Int(arguments, "index") ?? 1;
        var maxDepth = Int(arguments, "maxDepth") ?? AddonSnapshots.DefaultMaxDepth;
        var maxNodes = Math.Clamp(Int(arguments, "maxNodes") ?? AddonSnapshots.DefaultMaxNodes,
            1, AddonSnapshots.MaxNodesLimit);
        var includeInvisible = Bool(arguments, "includeInvisible") ?? false;

        return await GameStateAccess
            .ReadAsync<JsonNode?>(() => AddonSnapshots.Addon(name, index, maxDepth, maxNodes, includeInvisible))
            .ConfigureAwait(false);
    }

    private static async Task<JsonNode?> GetAddonValuesAsync(JsonObject arguments)
    {
        var name = RequiredText(arguments, "name");
        var index = Int(arguments, "index") ?? 1;

        return await GameStateAccess
            .ReadAsync<JsonNode?>(() => AddonSnapshots.Values(name, index))
            .ConfigureAwait(false);
    }

    private static async Task<JsonNode?> FindAddonTextAsync(JsonObject arguments)
    {
        var text = RequiredText(arguments, "text");
        var onlyVisible = Bool(arguments, "onlyVisible") ?? true;
        var limit = Math.Clamp(Int(arguments, "limit") ?? 50, 1, 200);

        return await GameStateAccess
            .ReadAsync<JsonNode?>(() => AddonSnapshots.FindText(text, onlyVisible, limit))
            .ConfigureAwait(false);
    }

    private static async Task<JsonNode?> FireCallbackAsync(JsonObject arguments)
    {
        var name = RequiredText(arguments, "name");
        var index = Int(arguments, "index") ?? 1;
        var updateState = Bool(arguments, "updateState") ?? true;

        if (arguments["values"] is not JsonArray values)
        {
            throw new InvalidOperationException("'values' must be an array.");
        }

        // 書き込みもフレームスレッドで行う。
        return await GameStateAccess
            .ReadAsync<JsonNode?>(() => AddonActions.FireCallback(name, index, values, updateState))
            .ConfigureAwait(false);
    }

    // ── 引数の取り出し ──────────────────────────────────────────

    private static string RequiredText(JsonObject arguments, string key)
    {
        var value = arguments[key]?.GetValue<string>();

        return string.IsNullOrWhiteSpace(value)
            ? throw new InvalidOperationException($"'{key}' is required.")
            : value;
    }

    private static int? Int(JsonObject arguments, string key)
        => arguments[key] is { } node && node.GetValueKind() == JsonValueKind.Number
            ? node.GetValue<int>()
            : null;

    private static bool? Bool(JsonObject arguments, string key)
        => arguments[key] is { } node && node.GetValueKind() is JsonValueKind.True or JsonValueKind.False
            ? node.GetValue<bool>()
            : null;
}
