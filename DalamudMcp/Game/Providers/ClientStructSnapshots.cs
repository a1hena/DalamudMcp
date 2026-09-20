using System.Text.Json.Nodes;
using FFXIVClientStructs.FFXIV.Client.Graphics.Environment;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using LuminaWeather = Lumina.Excel.Sheets.Weather;

namespace DalamudMcp.Game.Providers;

/// <summary>
/// Dalamud の managed API に無い情報を FFXIVClientStructs から読む。
///
/// **フレームスレッドから呼ぶこと。**
///
/// ポインタを触る文だけ <c>unsafe</c> で囲む。型全体を unsafe にしない。
/// ここは**ゲームのパッチで壊れやすい**（構造体オフセットの変更）。
/// 壊れたときに他のツールを巻き込まないよう、各メソッドは null チェックしてから読み、
/// 取れなければ <c>available: false</c> を返す。
/// </summary>
public static class ClientStructSnapshots
{
    // ── 天候とエオルゼア時間 ─────────────────────────────────────

    /// <summary>天候と時刻。EnvManager と ClientTime から読む。</summary>
    public static JsonObject Environment()
    {
        byte weatherId = 0;
        float dayTimeSeconds = 0;
        long eorzeaTime = 0;
        var envAvailable = false;

        unsafe
        {
            var env = EnvManager.Instance();

            if (env is not null)
            {
                envAvailable = true;
                weatherId = env->ActiveWeather;
                dayTimeSeconds = env->DayTimeSeconds;
            }

            var framework = Framework.Instance();

            if (framework is not null)
            {
                eorzeaTime = framework->ClientTime.EorzeaTime;
            }
        }

        if (!envAvailable)
        {
            return new JsonObject
            {
                ["available"] = false,
                ["unavailableReason"] = "EnvManager is not available (not in a zone yet).",
            };
        }

        var weather = Svc.Data.GetExcelSheet<LuminaWeather>().GetRowOrDefault(weatherId);

        // エオルゼア時間は Unix 時間と同じ起点の秒数。1 日 = 2400 秒相当で進む。
        var eorzea = DateTimeOffset.FromUnixTimeSeconds(eorzeaTime).UtcDateTime;

        return new JsonObject
        {
            ["available"] = true,
            ["weatherId"] = weatherId,
            ["weatherName"] = weather?.Name.ExtractText(),
            ["dayTimeSeconds"] = dayTimeSeconds,
            ["eorzeaTime"] = $"{eorzea.Hour:D2}:{eorzea.Minute:D2}",
            ["eorzeaTimeRaw"] = eorzeaTime,
        };
    }

    // ── マップのフラグマーカー ───────────────────────────────────

    /// <summary>
    /// 地図に立っているフラグ（目的地マーカー）と現在のマップ情報。
    ///
    /// `XFloat` / `YFloat` は**ワールド空間の X / Z** でマップ座標ではない。高さ(Y)は含まれない。
    /// 自動化がここを読んで移動するため、フラグが実際に立っているかの確認はデバッグの要になる。
    /// </summary>
    public static JsonObject MapFlag()
    {
        JsonObject? flag = null;
        var markerCount = 0;
        uint currentTerritory = 0;
        uint currentMap = 0;
        var sizeFactor = 0f;
        string? mapTitle = null;
        var agentAvailable = false;

        unsafe
        {
            var agent = AgentMap.Instance();

            if (agent is not null)
            {
                agentAvailable = true;
                markerCount = agent->FlagMarkerCount;
                currentTerritory = agent->CurrentTerritoryId;
                currentMap = agent->CurrentMapId;
                sizeFactor = agent->CurrentMapSizeFactorFloat;
                mapTitle = agent->MapTitleString.ToString();

                if (markerCount > 0 && agent->FlagMapMarkers.Length > 0)
                {
                    var marker = agent->FlagMapMarkers[0];

                    flag = new JsonObject
                    {
                        ["territoryId"] = marker.TerritoryId,
                        ["mapId"] = marker.MapId,
                        ["worldX"] = marker.XFloat,
                        ["worldZ"] = marker.YFloat,
                        ["iconId"] = marker.MapMarker.IconId,
                        ["note"] = "worldX/worldZ are world-space X and Z, not map coordinates. Height is unknown.",
                    };
                }
            }
        }

        if (!agentAvailable)
        {
            return new JsonObject
            {
                ["available"] = false,
                ["unavailableReason"] = "AgentMap is not available yet.",
            };
        }

        return new JsonObject
        {
            ["available"] = true,
            ["flagMarkerCount"] = markerCount,
            ["flag"] = flag,
            ["currentTerritoryId"] = currentTerritory,
            ["currentMapId"] = currentMap,
            ["mapSizeFactor"] = sizeFactor,
            ["mapTitle"] = mapTitle,
        };
    }

    // ── 開いているアドオン ───────────────────────────────────────

    /// <summary>
    /// 開いている UI（アドオン）の一覧。
    ///
    /// 「今どの画面か」が分かると、自動化がダイアログ待ちで止まっているのか、
    /// そもそも画面が出ていないのかを切り分けられる。
    /// </summary>
    public static JsonObject OpenAddons(bool onlyVisible, string? nameContains, int limit)
    {
        var addons = new JsonArray();
        var total = 0;
        var managerAvailable = false;

        unsafe
        {
            var manager = RaptureAtkUnitManager.Instance();

            if (manager is not null)
            {
                managerAvailable = true;

                var depthLayers = manager->DepthLayers;

                for (var depth = 0; depth < depthLayers.Length; depth++)
                {
                    var list = depthLayers[depth];

                    for (var i = 0; i < list.Count && i < list.Entries.Length; i++)
                    {
                        var unit = list.Entries[i].Value;

                        if (unit is null)
                        {
                            continue;
                        }

                        var name = unit->NameString;

                        if (string.IsNullOrEmpty(name))
                        {
                            continue;
                        }

                        total++;

                        if (onlyVisible && !unit->IsVisible)
                        {
                            continue;
                        }

                        if (nameContains is { Length: > 0 } needle
                            && !name.Contains(needle, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (addons.Count >= limit)
                        {
                            continue;
                        }

                        addons.Add(new JsonObject
                        {
                            ["name"] = name,
                            ["visible"] = unit->IsVisible,
                            ["depthLayer"] = depth + 1,
                            ["id"] = unit->Id,
                            ["parentId"] = unit->ParentId,
                            ["x"] = unit->X,
                            ["y"] = unit->Y,
                            ["scale"] = unit->Scale,
                        });
                    }
                }
            }
        }

        if (!managerAvailable)
        {
            return new JsonObject
            {
                ["available"] = false,
                ["unavailableReason"] = "RaptureAtkUnitManager is not available yet.",
            };
        }

        return new JsonObject
        {
            ["available"] = true,
            ["loadedAddons"] = total,
            ["returned"] = addons.Count,
            ["addons"] = addons,
        };
    }
}
