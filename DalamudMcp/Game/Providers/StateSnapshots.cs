using System.Text.Json.Nodes;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using Lumina.Excel.Sheets;

namespace DalamudMcp.Game.Providers;

/// <summary>
/// クライアント状態の読み取り。
///
/// **このクラスのメソッドはすべてフレームスレッドから呼ぶこと。**
/// 呼び出しは <see cref="GameStateAccess.ReadAsync{T}"/> 経由に限る。
///
/// 値が取れない状況（未ログイン、エリア移動中、パーティ未編成）は例外にせず、
/// <c>available</c> と <c>unavailableReason</c> で理由を返す。
/// デバッグ用途では「取れなかった」こと自体が情報なので、失敗させない。
/// </summary>
public static class StateSnapshots
{
    // ── client state ────────────────────────────────────────────

    public static JsonObject ClientState()
    {
        var player = Svc.Objects.LocalPlayer;
        var territoryId = Svc.ClientState.TerritoryType;
        var territory = Svc.Data.GetExcelSheet<TerritoryType>().GetRowOrDefault(territoryId);

        return new JsonObject
        {
            ["loggedIn"] = Svc.ClientState.IsLoggedIn,
            ["characterName"] = player?.Name.ToString(),
            ["currentWorld"] = player?.CurrentWorld.ValueNullable?.Name.ExtractText(),
            ["homeWorld"] = player?.HomeWorld.ValueNullable?.Name.ExtractText(),
            ["territoryId"] = territoryId,
            ["territoryName"] = territory?.PlaceName.ValueNullable?.Name.ExtractText(),
            ["territoryContentName"] = territory?.ContentFinderCondition.ValueNullable?.Name.ExtractText(),
            ["mapId"] = Svc.ClientState.MapId,
            ["instanceNumber"] = Svc.ClientState.Instance,
            ["isPvP"] = Svc.ClientState.IsPvP,
            ["isGPosing"] = Svc.ClientState.IsGPosing,
            ["clientLanguage"] = Svc.ClientState.ClientLanguage.ToString(),
            ["duty"] = Duty(),
            ["flags"] = StateFlags(),
        };
    }

    private static JsonObject Duty() => new()
    {
        ["started"] = Svc.DutyState.IsDutyStarted,
        ["contentName"] = Svc.DutyState.ContentFinderCondition.ValueNullable?.Name.ExtractText(),
        ["contentFinderConditionId"] = Svc.DutyState.ContentFinderCondition.RowId,
    };

    /// <summary>自動化が止まる典型的な原因になる状態。</summary>
    private static JsonObject StateFlags() => new()
    {
        ["betweenAreas"] = Svc.Condition[ConditionFlag.BetweenAreas] || Svc.Condition[ConditionFlag.BetweenAreas51],
        ["inCombat"] = Svc.Condition[ConditionFlag.InCombat],
        ["mounted"] = Svc.Condition[ConditionFlag.Mounted],
        ["casting"] = Svc.Condition[ConditionFlag.Casting],
        ["occupied"] = Svc.Condition.Any(
            ConditionFlag.Occupied,
            ConditionFlag.Occupied30,
            ConditionFlag.Occupied33,
            ConditionFlag.Occupied38,
            ConditionFlag.Occupied39,
            ConditionFlag.OccupiedInCutSceneEvent,
            ConditionFlag.OccupiedInEvent,
            ConditionFlag.OccupiedInQuestEvent,
            ConditionFlag.OccupiedSummoningBell),
        ["boundByDuty"] = Svc.Condition.Any(
            ConditionFlag.BoundByDuty,
            ConditionFlag.BoundByDuty56,
            ConditionFlag.BoundByDuty95),
        ["watchingCutscene"] = Svc.Condition.Any(
            ConditionFlag.WatchingCutscene,
            ConditionFlag.WatchingCutscene78,
            ConditionFlag.OccupiedInCutSceneEvent),
    };

    /// <summary>立っている ConditionFlag の名前一覧。想定外の状態を見つけるのに使う。</summary>
    private static JsonArray ActiveConditions()
    {
        var active = new JsonArray();

        foreach (var flag in Enum.GetValues<ConditionFlag>())
        {
            if (flag != ConditionFlag.None && Svc.Condition[flag])
            {
                active.Add((JsonNode)flag.ToString());
            }
        }

        return active;
    }

    // ── player ──────────────────────────────────────────────────

    public static JsonObject Player()
    {
        var player = Svc.Objects.LocalPlayer;

        if (player is null)
        {
            return Unavailable(Svc.ClientState.IsLoggedIn
                ? "The local player object is not present yet (loading or between areas)."
                : "Not logged in.");
        }

        return new JsonObject
        {
            ["available"] = true,
            ["name"] = player.Name.ToString(),
            ["entityId"] = player.EntityId,
            ["job"] = new JsonObject
            {
                ["id"] = player.ClassJob.RowId,
                ["abbreviation"] = player.ClassJob.ValueNullable?.Abbreviation.ExtractText(),
                ["name"] = player.ClassJob.ValueNullable?.Name.ExtractText(),
            },
            ["level"] = player.Level,
            ["hp"] = player.CurrentHp,
            ["maxHp"] = player.MaxHp,
            ["mp"] = player.CurrentMp,
            ["maxMp"] = player.MaxMp,
            ["gp"] = player.CurrentGp,
            ["maxGp"] = player.MaxGp,
            ["cp"] = player.CurrentCp,
            ["maxCp"] = player.MaxCp,
            ["isDead"] = player.IsDead,
            ["isCasting"] = player.IsCasting,
            ["castActionId"] = player.CastActionId,
            ["onlineStatus"] = player.OnlineStatus.ValueNullable?.Name.ExtractText(),
            ["mountId"] = player.CurrentMount?.RowId,
            ["position"] = Position(player.Position),
            ["rotation"] = player.Rotation,
            ["targetEntityId"] = player.TargetObjectId,
            ["flags"] = StateFlags(),
            ["activeConditions"] = ActiveConditions(),
        };
    }

    // ── party ───────────────────────────────────────────────────

    public static JsonObject Party()
    {
        var length = Svc.Party.Length;

        if (length == 0)
        {
            return new JsonObject
            {
                ["available"] = true,
                ["inParty"] = false,
                ["memberCount"] = 0,
                ["members"] = new JsonArray(),
            };
        }

        var leaderIndex = (int)Svc.Party.PartyLeaderIndex;
        var localName = Svc.Objects.LocalPlayer?.Name.ToString();
        var members = new JsonArray();

        for (var i = 0; i < length; i++)
        {
            var member = Svc.Party[i];
            if (member is null)
            {
                continue;
            }

            var name = member.Name.ToString();

            members.Add(new JsonObject
            {
                ["index"] = i,
                ["name"] = name,
                ["isLeader"] = i == leaderIndex,
                ["isLocalPlayer"] = localName is not null && name == localName,
                ["world"] = member.World.ValueNullable?.Name.ExtractText(),
                ["job"] = member.ClassJob.ValueNullable?.Abbreviation.ExtractText(),
                ["level"] = member.Level,
                ["hp"] = member.CurrentHP,
                ["maxHp"] = member.MaxHP,
                ["mp"] = member.CurrentMP,
                ["maxMp"] = member.MaxMP,
                ["territoryId"] = member.Territory.RowId,
                ["inSameTerritory"] = member.Territory.RowId == Svc.ClientState.TerritoryType,
                ["position"] = Position(member.Position),
                ["hasGameObject"] = member.GameObject is not null,
            });
        }

        return new JsonObject
        {
            ["available"] = true,
            ["inParty"] = true,
            ["memberCount"] = length,
            ["isAlliance"] = Svc.Party.IsAlliance,
            ["leaderIndex"] = leaderIndex,
            ["leaderName"] = Svc.Party[leaderIndex]?.Name.ToString(),
            ["localPlayerIsLeader"] = localName is not null && Svc.Party[leaderIndex]?.Name.ToString() == localName,
            ["members"] = members,
        };
    }

    // ── targets ─────────────────────────────────────────────────

    public static JsonObject Targets()
    {
        var target = Svc.Targets.Target;

        return new JsonObject
        {
            ["available"] = true,
            ["target"] = Describe(target),
            ["targetOfTarget"] = Describe(target?.TargetObject),
            ["focusTarget"] = Describe(Svc.Targets.FocusTarget),
            ["softTarget"] = Describe(Svc.Targets.SoftTarget),
            ["previousTarget"] = Describe(Svc.Targets.PreviousTarget),
            ["mouseOverTarget"] = Describe(Svc.Targets.MouseOverTarget),
        };
    }

    /// <summary>オブジェクト 1 個の要約。null なら JSON の null。</summary>
    public static JsonNode? Describe(IGameObject? obj)
    {
        if (obj is null)
        {
            return null;
        }

        var summary = new JsonObject
        {
            ["name"] = obj.Name.ToString(),
            ["kind"] = obj.ObjectKind.ToString(),
            ["entityId"] = obj.EntityId,
            ["baseId"] = obj.BaseId,
            ["objectIndex"] = obj.ObjectIndex,
            ["isDead"] = obj.IsDead,
            ["isTargetable"] = obj.IsTargetable,
            ["distanceYalms"] = obj.CurrentDistance,
            ["position"] = Position(obj.Position),
            ["rotation"] = obj.Rotation,
            ["hitboxRadius"] = obj.HitboxRadius,
        };

        if (obj is ICharacter character)
        {
            summary["level"] = character.Level;
            summary["hp"] = character.CurrentHp;
            summary["maxHp"] = character.MaxHp;
            summary["job"] = character.ClassJob.ValueNullable?.Abbreviation.ExtractText();
        }

        if (obj is IBattleChara battleChara)
        {
            summary["isCasting"] = battleChara.IsCasting;
            summary["castActionId"] = battleChara.CastActionId;
            summary["castTime"] = battleChara.CurrentCastTime;
            summary["totalCastTime"] = battleChara.TotalCastTime;
        }

        return summary;
    }

    // ── 共通 ────────────────────────────────────────────────────

    public static JsonObject Position(System.Numerics.Vector3 position) => new()
    {
        ["x"] = position.X,
        ["y"] = position.Y,
        ["z"] = position.Z,
    };

    private static JsonObject Unavailable(string reason) => new()
    {
        ["available"] = false,
        ["unavailableReason"] = reason,
        ["loggedIn"] = Svc.ClientState.IsLoggedIn,
    };
}
