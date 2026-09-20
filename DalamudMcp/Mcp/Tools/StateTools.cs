using System.Text.Json.Nodes;
using DalamudMcp.Game;
using DalamudMcp.Game.Providers;

namespace DalamudMcp.Mcp.Tools;

/// <summary>
/// クライアント状態を読むツール。
///
/// どれも引数なしで、フレームスレッドへ 1 往復して JSON を返す。
/// 「プラグインが止まった」ときに何が原因かを切り分けられるよう、
/// 状態が取れない理由も結果に含める。
/// </summary>
public static class StateTools
{
    public static void RegisterAll(ToolRegistry registry)
    {
        registry.Register(new McpTool(
            Name: "get_client_state",
            Title: "Client state",
            Description:
                "Overall client state: whether a character is logged in, character name, current and home world, "
              + "territory id and name, instanced content name, map id, zone instance number, PvP and gpose flags, "
              + "duty progress, and the condition flags that commonly block automation "
              + "(between areas, in combat, mounted, occupied, bound by duty, watching a cutscene). "
              + "Start here when a plugin appears stuck.",
            InputSchema: ToolRegistry.NoArguments(),
            Kind: ToolKind.ReadOnly,
            Handler: _ => Read(StateSnapshots.ClientState)));

        registry.Register(new McpTool(
            Name: "get_player",
            Title: "Local player",
            Description:
                "The local player: name, job, level, HP/MP/GP/CP, position and rotation, casting state, "
              + "mount, current target id, and the full list of active ConditionFlag names. "
              + "Returns available=false with a reason while logged out or between areas.",
            InputSchema: ToolRegistry.NoArguments(),
            Kind: ToolKind.ReadOnly,
            Handler: _ => Read(StateSnapshots.Player)));

        registry.Register(new McpTool(
            Name: "get_party",
            Title: "Party",
            Description:
                "Party members with name, world, job, level, HP/MP, territory and position, plus who the leader is "
              + "and whether the local player is the leader. Reports inParty=false when solo.",
            InputSchema: ToolRegistry.NoArguments(),
            Kind: ToolKind.ReadOnly,
            Handler: _ => Read(StateSnapshots.Party)));

        registry.Register(new McpTool(
            Name: "get_target",
            Title: "Targets",
            Description:
                "Current target, target of target, focus target, soft target, previous target and mouseover target. "
              + "Each one reports name, object kind, entity and data id, hp, distance, position and casting state, "
              + "or null when nothing is set.",
            InputSchema: ToolRegistry.NoArguments(),
            Kind: ToolKind.ReadOnly,
            Handler: _ => Read(StateSnapshots.Targets)));
    }

    private static async Task<JsonNode?> Read(Func<JsonObject> snapshot)
        => await GameStateAccess.ReadAsync<JsonNode?>(snapshot).ConfigureAwait(false);
}
