using Dalamud.Plugin.Ipc;

namespace DalamudMcp.Logging;

/// <summary>
/// 他プラグインから構造化イベントを投げてもらうための IPC。
///
/// 送信側は DalamudMcp が入っていなくても動くように、
/// <c>Subscriber</c> の取得失敗を無視する薄いラッパを置くのが前提
/// （AutoTreasure の <c>Integration/VnavmeshIPC.cs</c> と同じ形）。送信例は docs/TOOLS.md。
/// </summary>
public sealed class LogIpc : IDisposable
{
    public const string PushName = "DalamudMcp.Log.Push";
    public const string AvailableName = "DalamudMcp.Log.IsAvailable";

    private readonly ICallGateProvider<string, string, string, object> push;
    private readonly ICallGateProvider<bool> available;

    public LogIpc()
    {
        push = Svc.PluginInterface.GetIpcProvider<string, string, string, object>(PushName);
        push.RegisterAction(OnPush);

        available = Svc.PluginInterface.GetIpcProvider<bool>(AvailableName);
        available.RegisterFunc(() => true);

        Log.Info($"IPC registered: {PushName}");
    }

    /// <summary>source, level, payload(JSON か任意の文字列)。</summary>
    private static void OnPush(string source, string level, string payload)
        => EventBuffer.Push(source, level, payload);

    /// <summary>
    /// 自分の provider を subscriber 側から叩いて、IPC 経路が通っていることを確かめる。
    /// 送信側プラグインを用意せずに `/dmcp testevent` で検証するためのもの。
    /// </summary>
    public static bool SelfTest()
    {
        try
        {
            Svc.PluginInterface
                .GetIpcSubscriber<string, string, string, object>(PushName)
                .InvokeAction(
                    "DalamudMcp.selftest",
                    "info",
                    $$"""{"source":"selftest","sentAt":"{{DateTime.Now:O}}"}""");

            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"IPC self test failed: {ex.Message}");
            return false;
        }
    }

    public void Dispose()
    {
        push.UnregisterAction();
        available.UnregisterFunc();
    }
}
