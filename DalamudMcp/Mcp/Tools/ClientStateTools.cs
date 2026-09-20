using System.Diagnostics;
using System.Text.Json.Nodes;
using DalamudMcp.Game;

namespace DalamudMcp.Mcp.Tools;

/// <summary>
/// Phase 1 の疎通確認用ツール。
///
/// ゲームスレッドへのマーシャリングが往復できることを確かめるのが目的なので、
/// 返す情報は最小限。本格的な状態取得は Phase 2 で <c>Game/Providers</c> に作る。
/// </summary>
public static class ClientStateTools
{
    public static void RegisterAll(ToolRegistry registry)
    {
        registry.Register(new McpTool(
            Name: "ping_game",
            Title: "Ping the game",
            Description:
                "Check that the plugin can read the game from the frame thread. "
              + "Returns whether a character is logged in, the current territory id, the character name, "
              + "and how long the frame-thread round trip took. Use this first when other tools time out.",
            InputSchema: ToolRegistry.NoArguments(),
            Kind: ToolKind.ReadOnly,
            Handler: PingGameAsync));
    }

    private static async Task<JsonNode?> PingGameAsync(JsonObject arguments)
    {
        var stopwatch = Stopwatch.StartNew();

        var snapshot = await GameStateAccess.ReadAsync(() => new
        {
            LoggedIn = Svc.ClientState.IsLoggedIn,
            TerritoryType = Svc.ClientState.TerritoryType,
            CharacterName = Svc.Objects.LocalPlayer?.Name.ToString(),
        }).ConfigureAwait(false);

        stopwatch.Stop();

        return new JsonObject
        {
            ["loggedIn"] = snapshot.LoggedIn,
            ["territoryType"] = snapshot.TerritoryType,
            ["characterName"] = snapshot.CharacterName,
            ["frameThreadRoundTripMs"] = stopwatch.ElapsedMilliseconds,
            ["serverVersion"] = McpProtocol.ServerVersion,
        };
    }
}
