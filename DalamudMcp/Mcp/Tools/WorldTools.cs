using System.Text.Json;
using System.Text.Json.Nodes;
using DalamudMcp.Game;
using DalamudMcp.Game.Providers;

namespace DalamudMcp.Mcp.Tools;

/// <summary>周辺オブジェクトと所持品。引数を取るツールなのでスキーマが厚い。</summary>
public static class WorldTools
{
    public static void RegisterAll(ToolRegistry registry)
    {
        registry.Register(new McpTool(
            Name: "get_nearby_objects",
            Title: "Nearby objects",
            Description:
                "Objects around the player, nearest first. Filter by radius in yalms, object kind, name substring "
              + "and targetability. Use it to check whether the thing a plugin is waiting for actually exists "
              + "(a treasure coffer, an aetheryte, an enemy) and how far away it is.",
            InputSchema: new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["properties"] = new JsonObject
                {
                    ["radius"] = new JsonObject
                    {
                        ["type"] = "number",
                        ["minimum"] = 0,
                        ["description"] = "Only objects within this many yalms of the player.",
                    },
                    ["kinds"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "string",
                            ["enum"] = new JsonArray([.. ObjectSnapshots.KindNames().Select(n => (JsonNode)n)]),
                        },
                        ["description"] = "Only these ObjectKind values (e.g. BattleNpc, EventObj, Player, Treasure).",
                    },
                    ["nameContains"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Only objects whose name contains this, case-insensitive.",
                    },
                    ["onlyTargetable"] = new JsonObject
                    {
                        ["type"] = "boolean",
                        ["description"] = "Only objects the player could target.",
                    },
                    ["includeSelf"] = new JsonObject
                    {
                        ["type"] = "boolean",
                        ["description"] = "Include the local player in the result (default false).",
                    },
                    ["limit"] = new JsonObject
                    {
                        ["type"] = "integer",
                        ["minimum"] = 1,
                        ["maximum"] = ObjectSnapshots.MaxLimit,
                        ["description"] = $"Maximum objects to return (default {ObjectSnapshots.DefaultLimit}).",
                    },
                },
            },
            Kind: ToolKind.ReadOnly,
            Handler: GetNearbyObjectsAsync));

        registry.Register(new McpTool(
            Name: "get_inventory",
            Title: "Inventory",
            Description:
                "Gil and the four player bags: size, used and free slots per bag. A full inventory is a common reason "
              + "for automation to stop. Item contents are only included when the plugin's ExposeInventory setting is "
              + "on; the result says so when they are withheld.",
            InputSchema: new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["properties"] = new JsonObject
                {
                    ["includeItems"] = new JsonObject
                    {
                        ["type"] = "boolean",
                        ["description"] = "Ask for the item list as well (requires ExposeInventory in the settings).",
                    },
                },
            },
            Kind: ToolKind.ReadOnly,
            Handler: GetInventoryAsync));
    }

    private static async Task<JsonNode?> GetNearbyObjectsAsync(JsonObject arguments)
    {
        var options = new ObjectSnapshots.Options(
            Radius: Number(arguments, "radius"),
            Kinds: Strings(arguments, "kinds"),
            NameContains: Text(arguments, "nameContains"),
            Limit: Int(arguments, "limit") is { } limit ? (int)limit : ObjectSnapshots.DefaultLimit,
            OnlyTargetable: Bool(arguments, "onlyTargetable") ?? false,
            IncludeSelf: Bool(arguments, "includeSelf") ?? false);

        return await GameStateAccess.ReadAsync<JsonNode?>(() => ObjectSnapshots.Nearby(options)).ConfigureAwait(false);
    }

    private static async Task<JsonNode?> GetInventoryAsync(JsonObject arguments)
    {
        var includeItems = Bool(arguments, "includeItems") ?? false;

        return await GameStateAccess.ReadAsync<JsonNode?>(() => InventorySnapshots.Inventory(includeItems))
            .ConfigureAwait(false);
    }

    // ── 引数の取り出し ──────────────────────────────────────────

    private static string? Text(JsonObject arguments, string key)
    {
        var value = arguments[key]?.GetValue<string>();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static string[]? Strings(JsonObject arguments, string key)
        => arguments[key] is JsonArray array
            ? [.. array.Where(n => n is not null).Select(n => n!.GetValue<string>())]
            : null;

    private static long? Int(JsonObject arguments, string key)
        => arguments[key] is { } node && node.GetValueKind() == JsonValueKind.Number
            ? node.GetValue<long>()
            : null;

    private static double? Number(JsonObject arguments, string key)
        => arguments[key] is { } node && node.GetValueKind() == JsonValueKind.Number
            ? node.GetValue<double>()
            : null;

    private static bool? Bool(JsonObject arguments, string key)
        => arguments[key] is { } node && node.GetValueKind() is JsonValueKind.True or JsonValueKind.False
            ? node.GetValue<bool>()
            : null;
}
