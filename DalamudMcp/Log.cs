namespace DalamudMcp;

public enum LogLevel
{
    Debug,
    Info,
    Warning,
    Error,
}

/// <param name="Time">記録時刻。</param>
/// <param name="Level">重要度。</param>
/// <param name="Message">本文。プラグイン名の接頭辞は含まない。</param>
public sealed record LogEntry(DateTime Time, LogLevel Level, string Message);

/// <summary>
/// Dalamud のログに出しつつ、設定ウィンドウで表示するためのリングバッファにも溜める。
///
/// このプラグイン自身のログ。外部プラグインから push されるイベントは別物（Phase 2b）。
/// </summary>
public static class Log
{
    private const int MaxEntries = 500;

    private static readonly LinkedList<LogEntry> Entries = new();
    private static readonly Lock Sync = new();

    /// <summary>新しいログが追加されるたびに増える。UI 側の自動スクロール判定に使う。</summary>
    public static int Revision { get; private set; }

    public static void Debug(string message) => Write(LogLevel.Debug, message);
    public static void Info(string message) => Write(LogLevel.Info, message);
    public static void Warning(string message) => Write(LogLevel.Warning, message);
    public static void Error(string message) => Write(LogLevel.Error, message);

    private static void Write(LogLevel level, string message)
    {
        switch (level)
        {
            case LogLevel.Debug:
                Svc.Log.Debug($"[DalamudMcp] {message}");
                break;
            case LogLevel.Info:
                Svc.Log.Info($"[DalamudMcp] {message}");
                break;
            case LogLevel.Warning:
                Svc.Log.Warning($"[DalamudMcp] {message}");
                break;
            case LogLevel.Error:
                Svc.Log.Error($"[DalamudMcp] {message}");
                break;
        }

        lock (Sync)
        {
            Entries.AddLast(new LogEntry(DateTime.Now, level, message));

            while (Entries.Count > MaxEntries)
            {
                Entries.RemoveFirst();
            }

            Revision++;
        }
    }

    /// <summary>表示用にコピーを返す。</summary>
    public static LogEntry[] Snapshot()
    {
        lock (Sync)
        {
            return Entries.ToArray();
        }
    }

    public static void Clear()
    {
        lock (Sync)
        {
            Entries.Clear();
            Revision++;
        }
    }
}
