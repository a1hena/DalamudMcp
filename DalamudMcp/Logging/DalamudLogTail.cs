using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DalamudMcp.Logging;

/// <param name="Time">行の時刻。パースできなければ null。</param>
/// <param name="Level">INF / WRN / ERR / DBG / VRB / FTL。</param>
/// <param name="Source">角括弧のソース名（多くはプラグイン名）。</param>
/// <param name="Message">本文。例外のスタックトレースなど後続行も連結される。</param>
public sealed record TailLine(DateTime? Time, string Level, string Source, string Message)
{
    public JsonObject ToJson() => new()
    {
        ["time"] = Time?.ToString("O"),
        ["level"] = Level,
        ["source"] = Source,
        ["message"] = Message,
    };
}

/// <summary>
/// <c>dalamud.log</c> の末尾読み。
///
/// ゲームが書き込み中のファイルなので <see cref="FileShare.ReadWrite"/> で開く。
/// 全文はロードせず、末尾から決まったバイト数だけ読む（既定 1 MiB、15 MB 超の
/// ファイルになることがある）。対象プラグインに手を入れずに全プラグインのログが取れるのが利点。
///
/// 行の形式:
///   2026-09-20 20:36:21.647 +09:00 [INF] [PluginName] message
/// パターンに合わない行は直前の行への継続として扱う（例外のスタックトレース）。
/// </summary>
public static partial class DalamudLogTail
{
    public const int DefaultLines = 100;
    public const int MaxLines = 2000;
    public const long DefaultScanBytes = 1024 * 1024;
    public const long MaxScanBytes = 32L * 1024 * 1024;

    [GeneratedRegex(
        @"^(?<time>\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}\.\d{3} [+-]\d{2}:\d{2}) \[(?<level>\w+)\](?: \[(?<source>[^\]]+)\])? ?(?<message>.*)$",
        RegexOptions.Compiled)]
    private static partial Regex LinePattern();

    /// <summary>重要度の順序。level フィルタは「これ以上」の意味で効かせる。</summary>
    private static readonly string[] LevelOrder = ["VRB", "DBG", "INF", "WRN", "ERR", "FTL"];

    /// <param name="Lines">返す最大行数。</param>
    /// <param name="Source">ソース名（部分一致、大文字小文字を無視）。</param>
    /// <param name="MinLevel">この重要度以上だけ返す。</param>
    /// <param name="Contains">本文の部分一致。</param>
    /// <param name="Pattern">本文の正規表現。</param>
    /// <param name="SinceMinutes">この分数以内の行だけ返す。</param>
    /// <param name="ScanBytes">ファイル末尾から読むバイト数。</param>
    public sealed record Options(
        int Lines = DefaultLines,
        string? Source = null,
        string? MinLevel = null,
        string? Contains = null,
        string? Pattern = null,
        double? SinceMinutes = null,
        long ScanBytes = DefaultScanBytes);

    public static JsonObject Read(Options options)
    {
        var path = DalamudMcp.LogFilePath();

        if (!DalamudMcp.C.EnableLogTail)
        {
            return Failure(path, "Log tail is disabled in the plugin settings.");
        }

        if (!File.Exists(path))
        {
            return Failure(path, "The log file does not exist.");
        }

        var lines = Math.Clamp(options.Lines, 1, MaxLines);
        var scanBytes = Math.Clamp(options.ScanBytes, 4096, MaxScanBytes);

        string text;
        long fileLength;
        bool truncated;

        try
        {
            // ゲームが書き込み中でも読めるように共有指定で開く。
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

            fileLength = stream.Length;
            var start = Math.Max(0, fileLength - scanBytes);
            truncated = start > 0;

            stream.Seek(start, SeekOrigin.Begin);

            using var reader = new StreamReader(stream, Encoding.UTF8);
            text = reader.ReadToEnd();
        }
        catch (IOException ex)
        {
            return Failure(path, $"Could not read the log file: {ex.Message}");
        }

        var rawLines = text.Split('\n');
        var skipFirst = truncated ? 1 : 0; // 途中から読んだ最初の行は切れているので捨てる

        var parsed = Parse(rawLines, skipFirst);
        var filtered = Filter(parsed, options, lines, out var matched);

        var entries = new JsonArray();

        foreach (var line in filtered)
        {
            entries.Add(line.ToJson());
        }

        return new JsonObject
        {
            ["available"] = true,
            ["file"] = path,
            ["fileSizeBytes"] = fileLength,
            ["scannedBytes"] = Math.Min(fileLength, scanBytes),
            ["scanTruncated"] = truncated,
            ["matchedLines"] = matched,
            ["returnedLines"] = entries.Count,
            ["entries"] = entries,
        };
    }

    /// <summary>ログに出ているソース名の集計。どのプラグインが喋っているかの一覧。</summary>
    public static JsonObject Sources(long scanBytes = DefaultScanBytes)
    {
        var result = Read(new Options(Lines: MaxLines, ScanBytes: scanBytes));

        if (result["available"]?.GetValue<bool>() != true)
        {
            return result;
        }

        var counts = new Dictionary<string, (int Count, string? Last)>(StringComparer.Ordinal);

        foreach (var entry in result["entries"]!.AsArray())
        {
            var source = entry!["source"]!.GetValue<string>();
            var time = entry["time"]?.GetValue<string>();

            counts[source] = counts.TryGetValue(source, out var previous)
                ? (previous.Count + 1, time ?? previous.Last)
                : (1, time);
        }

        var sources = new JsonArray();

        foreach (var pair in counts.OrderByDescending(p => p.Value.Count))
        {
            sources.Add(new JsonObject
            {
                ["source"] = pair.Key,
                ["lines"] = pair.Value.Count,
                ["lastSeen"] = pair.Value.Last,
            });
        }

        return new JsonObject
        {
            ["available"] = true,
            ["file"] = result["file"]!.DeepClone(),
            ["scannedBytes"] = result["scannedBytes"]!.DeepClone(),
            ["note"] = "Counts are over the scanned tail of the file only, not the whole log.",
            ["sources"] = sources,
        };
    }

    private static List<TailLine> Parse(string[] rawLines, int skipFirst)
    {
        var parsed = new List<TailLine>(rawLines.Length);

        for (var i = skipFirst; i < rawLines.Length; i++)
        {
            var raw = rawLines[i].TrimEnd('\r');

            if (raw.Length == 0)
            {
                continue;
            }

            var match = LinePattern().Match(raw);

            if (!match.Success)
            {
                // 例外のスタックトレースなどの継続行。直前の行にくっつける。
                if (parsed.Count > 0)
                {
                    var previous = parsed[^1];
                    parsed[^1] = previous with { Message = $"{previous.Message}\n{raw}" };
                }

                continue;
            }

            var time = DateTime.TryParse(match.Groups["time"].Value, out var parsedTime) ? parsedTime : (DateTime?)null;

            parsed.Add(new TailLine(
                time,
                match.Groups["level"].Value,
                match.Groups["source"].Success ? match.Groups["source"].Value : "",
                match.Groups["message"].Value));
        }

        return parsed;
    }

    private static List<TailLine> Filter(List<TailLine> parsed, Options options, int lines, out int matched)
    {
        var minLevelIndex = options.MinLevel is null
            ? -1
            : Array.FindIndex(LevelOrder, l => l.Equals(options.MinLevel, StringComparison.OrdinalIgnoreCase));

        Regex? pattern = null;
        if (!string.IsNullOrEmpty(options.Pattern))
        {
            pattern = new Regex(options.Pattern, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        }

        var since = options.SinceMinutes is { } minutes ? DateTime.Now.AddMinutes(-minutes) : (DateTime?)null;

        var result = new List<TailLine>();
        matched = 0;

        foreach (var line in parsed)
        {
            if (options.Source is { Length: > 0 } source
                && !line.Source.Contains(source, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (minLevelIndex >= 0)
            {
                var index = Array.FindIndex(LevelOrder, l => l.Equals(line.Level, StringComparison.OrdinalIgnoreCase));
                if (index >= 0 && index < minLevelIndex)
                {
                    continue;
                }
            }

            if (options.Contains is { Length: > 0 } contains
                && !line.Message.Contains(contains, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (pattern is not null && !pattern.IsMatch(line.Message))
            {
                continue;
            }

            if (since is not null && line.Time is not null && line.Time < since)
            {
                continue;
            }

            matched++;
            result.Add(line);
        }

        // 末尾（新しい方）から必要数だけ返す。
        return result.Count > lines ? result[^lines..] : result;
    }

    private static JsonObject Failure(string path, string reason) => new()
    {
        ["available"] = false,
        ["file"] = path,
        ["unavailableReason"] = reason,
    };
}
