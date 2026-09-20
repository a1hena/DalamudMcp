using Dalamud.Configuration;

namespace DalamudMcp;

/// <summary>
/// プラグイン設定。保存先は Dalamud 管理下の <c>DalamudMcp.json</c>。
/// </summary>
public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 1;

    // ── MCP サーバ ───────────────────────────────────────────────

    /// <summary>待ち受けポート。127.0.0.1 のみに bind する。</summary>
    public int Port { get; set; } = 47800;

    /// <summary>プラグイン読み込み時にサーバを自動起動するか。</summary>
    public bool AutoStart { get; set; } = true;

    /// <summary>
    /// 空でなければ <c>Authorization: Bearer &lt;token&gt;</c> を要求する。
    /// ローカルの任意プロセスからキャラ情報が読めてしまうため、設定を推奨。
    /// </summary>
    public string AuthToken { get; set; } = "";

    /// <summary>
    /// 2026-07-28 の modern リクエストで、必須ヘッダ
    /// (<c>MCP-Protocol-Version</c> / <c>Mcp-Method</c> / <c>Mcp-Name</c>) の
    /// 欠落も拒否するか。
    ///
    /// 仕様上は欠落も拒否が MUST だが、デバッグ用途で少し緩い実装のクライアントも
    /// 繋げられるよう既定は false にしてある。ヘッダと本文の**食い違い**は
    /// この設定に関わらず常に拒否する（食い違いはセキュリティ上の問題になる）。
    /// </summary>
    public bool StrictHeaderValidation { get; set; } = false;

    /// <summary>
    /// ゲームを操作する（書き込み系）ツールを公開するか。
    /// 既定は false で、現時点では該当ツールを実装していない。
    /// </summary>
    public bool AllowMutatingTools { get; set; } = false;

    // ── ログ経路 ─────────────────────────────────────────────────

    /// <summary><c>dalamud.log</c> の tail を公開するか。</summary>
    public bool EnableLogTail { get; set; } = true;

    /// <summary>空なら <c>%APPDATA%\XIVLauncher\dalamud.log</c> を使う。</summary>
    public string LogFilePathOverride { get; set; } = "";

    /// <summary>IPC で push された構造化イベントの保持件数。</summary>
    public int EventBufferSize { get; set; } = 2000;

    // ── 情報公開の範囲 ───────────────────────────────────────────

    /// <summary>インベントリ内容の公開。既定は false（所持品は明示オプトイン）。</summary>
    public bool ExposeInventory { get; set; } = false;

    /// <summary>
    /// 個別に無効化したツールの名前。ここに入っているものは <c>tools/list</c> に出さず、
    /// <c>tools/call</c> でも見つからない扱いになる。
    /// </summary>
    public List<string> DisabledTools { get; set; } = [];

    public void Save() => Svc.PluginInterface.SavePluginConfig(this);
}
