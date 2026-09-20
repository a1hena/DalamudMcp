using System.Text.Json.Nodes;
using Dalamud.Game.ClientState.Objects.Enums;

namespace DalamudMcp.Game.Providers;

/// <summary>
/// 周辺オブジェクトの読み取り。
///
/// **フレームスレッドから呼ぶこと。**
///
/// オブジェクトテーブルは 600 件程度なので、1 リクエスト = 1 回の走査で足りている。
/// フレーム毎のスナップショットは持っていない（リクエスト頻度が上がって
/// フレーム負荷が問題になったら <c>SnapshotService</c> を挟む）。
/// </summary>
public static class ObjectSnapshots
{
    public const int DefaultLimit = 20;
    public const int MaxLimit = 200;

    /// <param name="Radius">この距離(yalm)以内。null なら制限なし。</param>
    /// <param name="Kinds">ObjectKind 名での絞り込み。空なら全部。</param>
    /// <param name="NameContains">名前の部分一致。</param>
    /// <param name="Limit">返す最大件数。</param>
    /// <param name="OnlyTargetable">ターゲット可能なものだけ。</param>
    /// <param name="IncludeSelf">自分自身を含めるか。</param>
    public sealed record Options(
        double? Radius = null,
        string[]? Kinds = null,
        string? NameContains = null,
        int Limit = DefaultLimit,
        bool OnlyTargetable = false,
        bool IncludeSelf = false);

    public static JsonObject Nearby(Options options)
    {
        var player = Svc.Objects.LocalPlayer;

        if (player is null)
        {
            return new JsonObject
            {
                ["available"] = false,
                ["unavailableReason"] = Svc.ClientState.IsLoggedIn
                    ? "The local player object is not present yet (loading or between areas)."
                    : "Not logged in.",
            };
        }

        var limit = Math.Clamp(options.Limit, 1, MaxLimit);
        var kinds = options.Kinds is { Length: > 0 } ? options.Kinds : null;
        var matches = new List<(float Distance, JsonNode Summary)>();
        var scanned = 0;

        foreach (var obj in Svc.Objects)
        {
            scanned++;

            if (!obj.IsValid())
            {
                continue;
            }

            if (!options.IncludeSelf && obj.EntityId == player.EntityId)
            {
                continue;
            }

            if (options.OnlyTargetable && !obj.IsTargetable)
            {
                continue;
            }

            if (kinds is not null && !kinds.Any(k => Matches(obj.ObjectKind, k)))
            {
                continue;
            }

            if (options.NameContains is { Length: > 0 } needle
                && !obj.Name.ToString().Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var distance = System.Numerics.Vector3.Distance(player.Position, obj.Position);

            if (options.Radius is { } radius && distance > radius)
            {
                continue;
            }

            if (StateSnapshots.Describe(obj) is { } summary)
            {
                summary["distance"] = distance;
                matches.Add((distance, summary));
            }
        }

        var objects = new JsonArray();

        foreach (var match in matches.OrderBy(m => m.Distance).Take(limit))
        {
            objects.Add(match.Summary);
        }

        return new JsonObject
        {
            ["available"] = true,
            ["scannedSlots"] = scanned,
            ["matched"] = matches.Count,
            ["returned"] = objects.Count,
            ["playerPosition"] = StateSnapshots.Position(player.Position),
            ["objects"] = objects,
        };
    }

    private static bool Matches(ObjectKind kind, string name)
        => kind.ToString().Equals(name, StringComparison.OrdinalIgnoreCase);

    /// <summary>指定できる ObjectKind の名前一覧。ツールのスキーマに出す。</summary>
    public static string[] KindNames() => [.. Enum.GetNames<ObjectKind>()];
}
