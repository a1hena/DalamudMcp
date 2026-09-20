using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Colors;
using DalamudMcp.Logging;
using DalamudMcp.Mcp;
using ECommons.ImGuiMethods;

namespace DalamudMcp.Windows;

/// <summary>
/// 設定と状態表示。
///
/// ImGui へは「ローカル変数に写して true のときだけ書き戻して Save()」の形で渡す
/// （Configuration のメンバはプロパティなので ref で直接渡せない）。
/// </summary>
public sealed class ConfigWindow : Window, IDisposable
{
    private bool autoScrollRequests = true;

    public ConfigWindow() : base("DalamudMcp")
    {
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(520, 380),
            MaximumSize = new Vector2(1200, 900),
        };
    }

    public override void Draw()
    {
        if (!ImGui.BeginTabBar("DalamudMcpTabs"))
        {
            return;
        }

        DrawServerTab();
        DrawToolsTab();
        DrawLogTab();
        DrawRequestsTab();
        DrawPluginLogTab();

        ImGui.EndTabBar();
    }

    // ── サーバ ──────────────────────────────────────────────────

    private static void DrawServerTab()
    {
        if (!ImGui.BeginTabItem("サーバ"))
        {
            return;
        }

        var server = DalamudMcp.P.Server;

        if (server.IsRunning)
        {
            ImGuiEx.Text(ImGuiColors.HealerGreen, "待ち受け中");
        }
        else
        {
            ImGuiEx.Text(ImGuiColors.DalamudRed, "停止中");
        }

        ImGui.SameLine();
        ImGuiEx.TextCopy(server.Endpoint);
        ImGuiEx.Tooltip("クリックでコピー");

        ImGui.TextUnformatted($"リクエスト {RequestLog.Total} 件 / 直近: {server.LastRequestSummary ?? "なし"}");
        ImGui.TextUnformatted($"公開ツール {server.ToolCount} / 全 {server.Tools.Count}、リソース {server.Resources.Count}");

        if (server.LastError is { } error)
        {
            ImGuiEx.Text(ImGuiColors.DalamudRed, error);
        }

        if (ImGui.Button(server.IsRunning ? "停止" : "起動"))
        {
            if (server.IsRunning)
            {
                server.Stop();
            }
            else
            {
                server.Start();
            }
        }

        ImGui.SameLine();

        if (ImGui.Button("再起動"))
        {
            server.Restart();
        }

        ImGui.SameLine();

        if (ImGui.Button("クライアント設定をコピー"))
        {
            ImGui.SetClipboardText(ClientConfigSnippet());
        }
        ImGuiEx.HelpMarker("MCP クライアント用の .mcp.json 断片をクリップボードへコピーします");

        ImGui.Separator();

        ImGui.SetNextItemWidth(120);
        var port = DalamudMcp.C.Port;
        if (ImGui.InputInt("ポート", ref port))
        {
            DalamudMcp.C.Port = Math.Clamp(port, 1024, 65535);
            DalamudMcp.C.Save();
        }
        ImGuiEx.HelpMarker("127.0.0.1 のみに bind します。変更後は「再起動」を押してください");

        if (server.IsRunning && !server.Endpoint.Contains($":{DalamudMcp.C.Port}/", StringComparison.Ordinal))
        {
            ImGuiEx.Text(ImGuiColors.DalamudOrange, "ポートの変更はまだ反映されていません（再起動が必要）");
        }

        var autoStart = DalamudMcp.C.AutoStart;
        if (ImGui.Checkbox("プラグイン読み込み時に自動起動", ref autoStart))
        {
            DalamudMcp.C.AutoStart = autoStart;
            DalamudMcp.C.Save();
        }

        ImGui.SetNextItemWidth(260);
        var token = DalamudMcp.C.AuthToken;
        if (ImGui.InputText("認証トークン", ref token, 200))
        {
            DalamudMcp.C.AuthToken = token;
            DalamudMcp.C.Save();
        }
        ImGuiEx.HelpMarker("空でなければ Authorization: Bearer <token> を要求します。\n"
                         + "ローカルの他プロセスからキャラ情報が読めるため設定を推奨");

        ImGui.SameLine();

        if (ImGui.Button("生成"))
        {
            DalamudMcp.C.AuthToken = Guid.NewGuid().ToString("N");
            DalamudMcp.C.Save();
        }

        var strict = DalamudMcp.C.StrictHeaderValidation;
        if (ImGui.Checkbox("必須ヘッダの欠落も拒否する", ref strict))
        {
            DalamudMcp.C.StrictHeaderValidation = strict;
            DalamudMcp.C.Save();
        }
        ImGuiEx.HelpMarker("MCP 2026-07-28 の MCP-Protocol-Version / Mcp-Method / Mcp-Name。\n"
                         + "仕様上は欠落も拒否が MUST ですが、既定では緩くしています。\n"
                         + "ヘッダと本文の食い違いはこの設定に関わらず常に拒否します");

        ImGui.EndTabItem();
    }

    private static string ClientConfigSnippet()
    {
        var auth = string.IsNullOrEmpty(DalamudMcp.C.AuthToken)
            ? ""
            : $$"""
                ,
                      "headers": { "Authorization": "Bearer {{DalamudMcp.C.AuthToken}}" }
                """;

        return $$"""
        {
          "mcpServers": {
            "ffxiv": {
              "type": "http",
              "url": "http://127.0.0.1:{{DalamudMcp.C.Port}}/mcp"{{auth}}
            }
          }
        }
        """;
    }

    // ── ツール ──────────────────────────────────────────────────

    private static void DrawToolsTab()
    {
        if (!ImGui.BeginTabItem("ツール"))
        {
            return;
        }

        ImGui.TextWrapped("チェックを外したツールは tools/list に出さず、呼び出しても見つからない扱いになります。");

        var exposeInventory = DalamudMcp.C.ExposeInventory;
        if (ImGui.Checkbox("インベントリの中身とギルも公開する", ref exposeInventory))
        {
            DalamudMcp.C.ExposeInventory = exposeInventory;
            DalamudMcp.C.Save();
        }
        ImGuiEx.HelpMarker("無効でも get_inventory の空き枠は返します（自動化が止まる典型的な原因なので）");

        var allowMutating = DalamudMcp.C.AllowMutatingTools;
        if (ImGui.Checkbox("ゲームを操作するツールを許可する", ref allowMutating))
        {
            DalamudMcp.C.AllowMutatingTools = allowMutating;
            DalamudMcp.C.Save();
        }
        ImGuiEx.HelpMarker("現在は unsafe_fire_callback のみ。アドオンへ callback を撃てるようになります");

        ImGui.Separator();

        if (!ImGui.BeginTable("DalamudMcpTools", 3,
                ImGuiTableFlags.Borders | ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollY))
        {
            ImGui.EndTabItem();
            return;
        }

        ImGui.TableSetupColumn("公開", ImGuiTableColumnFlags.WidthFixed, 40);
        ImGui.TableSetupColumn("名前", ImGuiTableColumnFlags.WidthFixed, 180);
        ImGui.TableSetupColumn("説明", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableHeadersRow();

        foreach (var tool in DalamudMcp.P.Server.Tools)
        {
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            var enabled = !DalamudMcp.C.DisabledTools.Contains(tool.Name);
            if (ImGui.Checkbox($"##tool_{tool.Name}", ref enabled))
            {
                ToolRegistry.SetEnabled(tool, enabled);
            }

            ImGui.TableNextColumn();

            if (tool.Kind == ToolKind.Mutating && !DalamudMcp.C.AllowMutatingTools)
            {
                ImGuiEx.Text(ImGuiColors.DalamudGrey, $"{tool.Name} (封印中)");
            }
            else
            {
                ImGui.TextUnformatted(tool.Name);
            }

            ImGui.TableNextColumn();
            ImGui.TextWrapped(tool.Description);
        }

        ImGui.EndTable();
        ImGui.EndTabItem();
    }

    // ── ログ経路 ────────────────────────────────────────────────

    private static void DrawLogTab()
    {
        if (!ImGui.BeginTabItem("ログ経路"))
        {
            return;
        }

        var enableTail = DalamudMcp.C.EnableLogTail;
        if (ImGui.Checkbox("dalamud.log の tail を公開する", ref enableTail))
        {
            DalamudMcp.C.EnableLogTail = enableTail;
            DalamudMcp.C.Save();
        }

        ImGui.TextUnformatted("対象ファイル:");
        ImGui.SameLine();
        ImGuiEx.TextCopy(DalamudMcp.LogFilePath());

        ImGui.SetNextItemWidth(320);
        var overridePath = DalamudMcp.C.LogFilePathOverride;
        if (ImGui.InputText("パスを上書き", ref overridePath, 400))
        {
            DalamudMcp.C.LogFilePathOverride = overridePath;
            DalamudMcp.C.Save();
        }
        ImGuiEx.HelpMarker(@"空なら %APPDATA%\XIVLauncher\dalamud.log");

        ImGui.SetNextItemWidth(120);
        var bufferSize = DalamudMcp.C.EventBufferSize;
        if (ImGui.InputInt("イベント保持件数", ref bufferSize))
        {
            DalamudMcp.C.EventBufferSize = Math.Clamp(bufferSize, 100, 100000);
            DalamudMcp.C.Save();
        }
        ImGuiEx.HelpMarker("IPC (DalamudMcp.Log.Push) で受け取った構造化イベントの保持件数");

        ImGui.Separator();

        ImGui.TextUnformatted($"IPC: {LogIpc.PushName}");
        ImGui.TextUnformatted($"受信イベント: 累計 {EventBuffer.TotalReceived} / 保持 {EventBuffer.Count}");

        if (ImGui.Button("テストイベントを送る"))
        {
            LogIpc.SelfTest();
        }
        ImGuiEx.HelpMarker("自分の provider を subscriber 側から叩いて IPC 経路を確認します（/dmcp testevent と同じ）");

        ImGui.SameLine();

        if (ImGui.Button("受信イベントを破棄"))
        {
            EventBuffer.Clear();
        }

        ImGui.EndTabItem();
    }

    // ── リクエスト ──────────────────────────────────────────────

    private void DrawRequestsTab()
    {
        if (!ImGui.BeginTabItem("リクエスト"))
        {
            return;
        }

        ImGui.TextUnformatted($"累計 {RequestLog.Total} 件（直近 {RequestLog.Snapshot().Length} 件を表示）");

        if (ImGui.Button("クリア"))
        {
            RequestLog.Clear();
        }

        ImGui.SameLine();
        ImGui.Checkbox("自動スクロール", ref autoScrollRequests);

        ImGui.Separator();

        if (ImGui.BeginChild("DalamudMcpRequests"))
        {
            foreach (var entry in RequestLog.Snapshot())
            {
                ImGuiEx.Text(entry.IsError ? ImGuiColors.DalamudRed : ImGuiColors.DalamudWhite, entry.Describe());
            }

            if (autoScrollRequests && ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - 1)
            {
                ImGui.SetScrollHereY(1);
            }
        }

        ImGui.EndChild();
        ImGui.EndTabItem();
    }

    // ── 自身のログ ──────────────────────────────────────────────

    private static void DrawPluginLogTab()
    {
        if (!ImGui.BeginTabItem("自身のログ"))
        {
            return;
        }

        if (ImGui.Button("クリア"))
        {
            Log.Clear();
        }

        ImGui.Separator();

        if (ImGui.BeginChild("DalamudMcpOwnLog"))
        {
            foreach (var entry in Log.Snapshot())
            {
                var color = entry.Level switch
                {
                    LogLevel.Error => ImGuiColors.DalamudRed,
                    LogLevel.Warning => ImGuiColors.DalamudOrange,
                    LogLevel.Debug => ImGuiColors.DalamudGrey,
                    _ => ImGuiColors.DalamudWhite,
                };

                ImGuiEx.Text(color, $"{entry.Time:HH:mm:ss} {entry.Message}");
            }
        }

        ImGui.EndChild();

        ImGui.EndTabItem();
    }

    public void Dispose()
    {
    }
}
