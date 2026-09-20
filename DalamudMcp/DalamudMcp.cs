using DalamudMcp.Logging;
using DalamudMcp.Mcp;
using DalamudMcp.Windows;

namespace DalamudMcp;

/// <summary>
/// エントリポイント。
///
/// 目的は自作プラグインのデバッグ支援で、
///   1. クライアント状態の直接取得
///   2. プラグインログの取得（dalamud.log の tail / IPC push）
/// を MCP サーバとして外部へ公開する。詳細は <c>docs/PLAN.md</c>。
/// </summary>
public sealed class DalamudMcp : IDalamudPlugin
{
    public const string CommandName = "/dmcp";

    public static DalamudMcp P { get; private set; } = null!;
    public static Configuration C => P.Configuration;

    public Configuration Configuration { get; init; }
    public McpService Server { get; init; }
    private LogIpc LogIpc { get; init; }

    private WindowSystem WindowSystem { get; init; }
    private ConfigWindow ConfigWindow { get; init; }

    public DalamudMcp(IDalamudPluginInterface pi)
    {
        P = this;
        ECommonsMain.Init(pi, this);

        Configuration = pi.GetPluginConfig() as Configuration ?? new Configuration();

        Server = new McpService();
        LogIpc = new LogIpc();

        WindowSystem = new WindowSystem("DalamudMcp");
        ConfigWindow = new ConfigWindow();
        WindowSystem.AddWindow(ConfigWindow);

        Svc.PluginInterface.UiBuilder.Draw += WindowSystem.Draw;
        Svc.PluginInterface.UiBuilder.OpenConfigUi += ToggleConfigWindow;
        Svc.PluginInterface.UiBuilder.OpenMainUi += ToggleConfigWindow;

        Svc.Commands.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = "DalamudMcp: /dmcp (UI) | start | stop | status | help",
        });

        Log.Info("Plugin loaded.");

        if (C.AutoStart)
        {
            Server.Start();
        }
    }

    private void OnCommand(string command, string args)
    {
        var argList = args.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        switch (argList.Length > 0 ? argList[0].ToLowerInvariant() : "")
        {
            case "":
            case "config":
                ToggleConfigWindow();
                break;
            case "start":
                if (Server.Start())
                {
                    Log.Info($"Server is listening on {Server.Endpoint}");
                }
                break;
            case "stop":
                Server.Stop();
                break;
            case "restart":
                Server.Restart();
                break;
            case "status":
                ShowStatus();
                break;
            case "testevent":
                // IPC の受信経路の確認。自分の provider を subscriber 側から叩く。
                Log.Info(LogIpc.SelfTest()
                    ? "Pushed a test event. Check it with the get_events tool."
                    : "The IPC self test failed.");
                break;
            default:
                ShowHelp();
                break;
        }
    }

    public void ToggleConfigWindow() => ConfigWindow.IsOpen = !ConfigWindow.IsOpen;

    private void ShowStatus()
    {
        var status = $"""
        DalamudMcp status
          Server      : {(Server.IsRunning ? "listening" : "stopped")}
          Endpoint    : {Server.Endpoint}
          Requests    : {Server.RequestCount} (last: {Server.LastRequestSummary ?? "none"})
          Tools       : {Server.ToolCount}
          Last error  : {Server.LastError ?? "none"}
          Auth token  : {(string.IsNullOrEmpty(C.AuthToken) ? "not set" : "set")}
          Strict hdrs : {C.StrictHeaderValidation}
          Log tail    : {C.EnableLogTail}
          Log file    : {LogFilePath()}
          Mutating    : {C.AllowMutatingTools} (unsafe_fire_callback)
          Logged in   : {Svc.ClientState.IsLoggedIn}
          Territory   : {Svc.ClientState.TerritoryType}
        """;

        Log.Info(status);
    }

    /// <summary>tail 対象のログファイル。設定が空なら Dalamud の既定位置。</summary>
    public static string LogFilePath()
    {
        if (!string.IsNullOrWhiteSpace(C.LogFilePathOverride))
        {
            return C.LogFilePathOverride;
        }

        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return System.IO.Path.Combine(appData, "XIVLauncher", "dalamud.log");
    }

    private static void ShowHelp()
    {
        Log.Info("""
        DalamudMcp commands
          /dmcp           Toggle the window
          /dmcp start     Start the MCP server
          /dmcp stop      Stop the MCP server
          /dmcp restart   Restart it (after changing the port)
          /dmcp status    Show the current status
          /dmcp testevent Push a test event through the IPC (verifies get_events)
          /dmcp help      Show this help
        """);
    }

    public void Dispose()
    {
        Server.Dispose();
        LogIpc.Dispose();

        Svc.Commands.RemoveHandler(CommandName);

        Svc.PluginInterface.UiBuilder.Draw -= WindowSystem.Draw;
        Svc.PluginInterface.UiBuilder.OpenConfigUi -= ToggleConfigWindow;
        Svc.PluginInterface.UiBuilder.OpenMainUi -= ToggleConfigWindow;
        WindowSystem.RemoveAllWindows();
        ConfigWindow.Dispose();

        ECommonsMain.Dispose();
    }
}
