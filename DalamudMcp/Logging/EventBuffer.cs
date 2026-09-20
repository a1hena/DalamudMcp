using System.Text.Json;
using System.Text.Json.Nodes;

namespace DalamudMcp.Logging;

/// <param name="Time">受け取った時刻。</param>
/// <param name="Sequence">通し番号。取りこぼしの検出に使う。</param>
/// <param name="Source">送ってきたプラグイン名。自己申告。</param>
/// <param name="Level">重要度の文字列。送信側の自由。</param>
/// <param name="Payload">本体。JSON として解釈できたらそのまま、無理ならテキストとして格納。</param>
public sealed record PushedEvent(DateTime Time, long Sequence, string Source, string Level, JsonNode? Payload)
{
    public JsonObject ToJson() => new()
    {
        ["time"] = Time.ToString("O"),
        ["sequence"] = Sequence,
        ["source"] = Source,
        ["level"] = Level,
        ["payload"] = Payload?.DeepClone(),
    };
}

/// <summary>
/// IPC で push された構造化イベントのリングバッファ。
///
/// dalamud.log の tail は文字列なので「どこまで進んだか」を機械可読には取れない。
/// デバッグ対象のプラグインから直接投げてもらう経路をこちらで受ける。
/// </summary>
public static class EventBuffer
{
    private static readonly LinkedList<PushedEvent> Entries = new();
    private static readonly Lock Sync = new();

    private static long sequence;

    /// <summary>受け取った累計。バッファから溢れた分も含む。</summary>
    public static long TotalReceived => Interlocked.Read(ref sequence);

    public static int Count
    {
        get
        {
            lock (Sync)
            {
                return Entries.Count;
            }
        }
    }

    /// <summary>
    /// イベントを 1 件受け取る。
    /// 外部プラグインから IPC 経由で呼ばれるため、**例外を投げてはいけない**
    /// （呼び出し側のプラグインを巻き込む）。
    /// </summary>
    public static void Push(string? source, string? level, string? payload)
    {
        try
        {
            var next = Interlocked.Increment(ref sequence);

            var entry = new PushedEvent(
                DateTime.Now,
                next,
                string.IsNullOrWhiteSpace(source) ? "unknown" : source,
                string.IsNullOrWhiteSpace(level) ? "info" : level,
                ParsePayload(payload));

            lock (Sync)
            {
                Entries.AddLast(entry);

                var limit = Math.Max(100, DalamudMcp.C.EventBufferSize);

                while (Entries.Count > limit)
                {
                    Entries.RemoveFirst();
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error($"Failed to record a pushed event: {ex.Message}");
        }
    }

    /// <summary>JSON として読めればそのまま、読めなければテキストとして包む。</summary>
    private static JsonNode? ParsePayload(string? payload)
    {
        if (string.IsNullOrEmpty(payload))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(payload);
        }
        catch (JsonException)
        {
            return JsonValue.Create(payload);
        }
    }

    /// <summary>新しい順ではなく時系列（古い→新しい）で返す。</summary>
    public static PushedEvent[] Snapshot()
    {
        lock (Sync)
        {
            return [.. Entries];
        }
    }

    public static void Clear()
    {
        lock (Sync)
        {
            Entries.Clear();
        }
    }
}
