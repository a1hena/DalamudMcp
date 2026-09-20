using System.Text.Json.Nodes;

namespace DalamudMcp.Mcp;

/// <summary>
/// プロトコル定数。
///
/// 2026-07-28 以降は「modern」= initialize ハンドシェイクを持たず、
/// 各リクエストの <c>params._meta</c> にバージョンと capabilities を載せるステートレス方式。
/// 2025-11-25 以前は「legacy」= initialize でセッションを張る方式。
/// このサーバは仕様が許可している dual-era サーバとして両方に応答する。
///
/// 参照: https://modelcontextprotocol.io/specification/2026-07-28/basic/versioning
/// 同期時点: 2026-09-20
/// </summary>
public static class McpProtocol
{
    public const string ServerName = "DalamudMcp";
    public const string ServerVersion = "0.1.0";

    /// <summary>ステートレス方式の最新リビジョン。</summary>
    public const string ModernVersion = "2026-07-28";

    /// <summary>initialize ハンドシェイクを使う旧リビジョン。新しい順。</summary>
    public static readonly string[] LegacyVersions = ["2025-11-25", "2025-06-18", "2025-03-26"];

    /// <summary>UnsupportedProtocolVersionError で返す一覧。</summary>
    public static readonly string[] SupportedVersions = [ModernVersion, .. LegacyVersions];

    public const string Instructions =
        "FFXIV client state and plugin logs, for debugging Dalamud plugins. "
      + "All tools are read-only. Values can be unavailable while the player is "
      + "logged out or between areas; tools report that in their result instead of failing.";

    // ── _meta の予約キー ─────────────────────────────────────────

    public const string MetaProtocolVersion = "io.modelcontextprotocol/protocolVersion";
    public const string MetaClientInfo = "io.modelcontextprotocol/clientInfo";
    public const string MetaClientCapabilities = "io.modelcontextprotocol/clientCapabilities";
    public const string MetaServerInfo = "io.modelcontextprotocol/serverInfo";

    // ── HTTP ヘッダ ──────────────────────────────────────────────

    public const string HeaderProtocolVersion = "MCP-Protocol-Version";
    public const string HeaderMethod = "Mcp-Method";
    public const string HeaderName = "Mcp-Name";

    public static bool IsModernVersion(string version) => string.CompareOrdinal(version, ModernVersion) >= 0;

    public static bool IsSupportedVersion(string version) => SupportedVersions.Contains(version);

    /// <summary>サーバの capabilities。ツールのみ。listChanged は未実装なので申告しない。</summary>
    public static JsonObject Capabilities() => new()
    {
        ["tools"] = new JsonObject(),
        ["resources"] = new JsonObject(),
    };

    public static JsonObject ServerInfo() => new()
    {
        ["name"] = ServerName,
        ["version"] = ServerVersion,
    };
}
