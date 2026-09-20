using System.Text.Json;
using System.Text.Json.Nodes;
using DalamudMcp.Game;
using DalamudMcp.Game.Providers;

namespace DalamudMcp.Mcp.Tools;

/// <summary>
/// FFXIVClientStructs 経由でしか取れない情報のツール。
/// ゲームのパッチで壊れやすい部分なので、`docs/UPSTREAM.md` に確認方法を書いてある。
/// </summary>
public static class ClientStructTools
{
    public static void RegisterAll(ToolRegistry registry)
    {
        registry.Register(new McpTool(
            Name: "get_environment",
            Title: "Weather and Eorzea time",
            Description:
                "Current weather (id and name) and Eorzea time, read from the game's EnvManager and clock. "
              + "Useful when a plugin waits on weather or time windows.",
            InputSchema: ToolRegistry.NoArguments(),
            Kind: ToolKind.ReadOnly,
            Handler: _ => Read(ClientStructSnapshots.Environment)));

        registry.Register(new McpTool(
            Name: "get_map_flag",
            Title: "Map flag marker",
            Description:
                "The flag (destination marker) placed on the map, plus the current map id, territory, size factor and "
              + "title. worldX/worldZ are world-space X and Z, not map coordinates, and carry no height. "
              + "Check this first when a plugin that navigates to a flag does not move: flagMarkerCount is 0 when no "
              + "flag is set.",
            InputSchema: ToolRegistry.NoArguments(),
            Kind: ToolKind.ReadOnly,
            Handler: _ => Read(ClientStructSnapshots.MapFlag)));

        registry.Register(new McpTool(
            Name: "get_ui_state",
            Title: "Open addons",
            Description:
                "Loaded UI addons with their visibility, depth layer, position and scale. Tells you which window or "
              + "dialog is on screen, so you can see whether automation is stuck waiting on a prompt "
              + "(SelectYesno, Talk, ContentsFinderConfirm) or whether the window never opened at all.",
            InputSchema: new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["properties"] = new JsonObject
                {
                    ["onlyVisible"] = new JsonObject
                    {
                        ["type"] = "boolean",
                        ["description"] = "Only addons that are currently visible (default true).",
                    },
                    ["nameContains"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Only addons whose name contains this, case-insensitive.",
                    },
                    ["limit"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 1,
                        ["maximum"] = 500,
                        ["description"] = "Maximum addons to return (default 100).",
                    },
                },
            },
            Kind: ToolKind.ReadOnly,
            Handler: GetUiStateAsync));
    }

    private static async Task<JsonNode?> GetUiStateAsync(JsonObject arguments)
    {
        var onlyVisible = arguments["onlyVisible"] is { } visible
                       && visible.GetValueKind() is JsonValueKind.True or JsonValueKind.False
            ? visible.GetValue<bool>()
            : true;

        var nameContains = arguments["nameContains"]?.GetValue<string>();
        nameContains = string.IsNullOrWhiteSpace(nameContains) ? null : nameContains;

        var limit = arguments["limit"] is { } node && node.GetValueKind() == JsonValueKind.Number
            ? Math.Clamp(node.GetValue<int>(), 1, 500)
            : 100;

        return await GameStateAccess
            .ReadAsync<JsonNode?>(() => ClientStructSnapshots.OpenAddons(onlyVisible, nameContains, limit))
            .ConfigureAwait(false);
    }

    private static async Task<JsonNode?> Read(Func<JsonObject> snapshot)
        => await GameStateAccess.ReadAsync<JsonNode?>(snapshot).ConfigureAwait(false);
}
