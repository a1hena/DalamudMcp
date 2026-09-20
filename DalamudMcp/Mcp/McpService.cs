using DalamudMcp.Mcp.Tools;

namespace DalamudMcp.Mcp;

/// <summary>
/// MCP サーバのライフサイクル。ツール登録・エンドポイント・トランスポートを束ねる。
/// </summary>
public sealed class McpService : IDisposable
{
    private readonly ToolRegistry registry = new();
    private readonly ResourceRegistry resources = new();
    private readonly McpEndpoint endpoint;

    private HttpListenerTransport? transport;

    public McpService()
    {
        ClientStateTools.RegisterAll(registry);
        StateTools.RegisterAll(registry);
        WorldTools.RegisterAll(registry);
        ClientStructTools.RegisterAll(registry);
        AddonTools.RegisterAll(registry);
        LogTools.RegisterAll(registry);
        // 引数なしで意味が通るツールだけ、固定ビューとしてリソースにも出す。
        resources.RegisterFromTool(registry, "get_client_state", "ffxiv://state/client");
        resources.RegisterFromTool(registry, "get_player", "ffxiv://state/player");
        resources.RegisterFromTool(registry, "get_party", "ffxiv://state/party");
        resources.RegisterFromTool(registry, "get_target", "ffxiv://state/target");

        endpoint = new McpEndpoint(registry, resources);
    }

    public bool IsRunning => transport?.IsRunning == true;

    public string Endpoint => transport?.Endpoint ?? $"http://127.0.0.1:{DalamudMcp.C.Port}/mcp";

    public string? LastError => transport?.LastError;

    public int RequestCount => transport?.RequestCount ?? 0;

    public string? LastRequestSummary => endpoint.LastRequestSummary;

    public int ToolCount => registry.Visible().Count;

    /// <summary>UI 表示用。無効化したものも含む。</summary>
    public IReadOnlyList<McpTool> Tools => registry.All();

    /// <summary>UI 表示用のリソース一覧。</summary>
    public IReadOnlyList<McpResource> Resources => resources.All();

    public bool Start()
    {
        if (IsRunning)
        {
            return true;
        }

        transport?.Dispose();
        transport = new HttpListenerTransport(DalamudMcp.C.Port, endpoint.HandleAsync);

        return transport.Start();
    }

    public void Stop()
    {
        if (transport is null)
        {
            return;
        }

        transport.Dispose();
        transport = null;

        Log.Info("Server stopped.");
    }

    /// <summary>ポート変更などの後に貼り直す。</summary>
    public bool Restart()
    {
        Stop();
        return Start();
    }

    public void Dispose() => Stop();
}
