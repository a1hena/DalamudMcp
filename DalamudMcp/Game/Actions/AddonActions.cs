using System.Text.Json;
using System.Text.Json.Nodes;
using ECommons.Automation;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace DalamudMcp.Game.Actions;

/// <summary>
/// **ゲームを操作する処理。** 読み取りと厳格に分けてここへ集約する。
///
/// - 公開されるのは <c>Configuration.AllowMutatingTools</c> が true のときだけ
/// - ツール名は <c>unsafe_*</c>
/// - 実行のたびに警告ログを残す（後から「何を叩いたか」を追えるようにするため）
///
/// **フレームスレッドから呼ぶこと。**
/// </summary>
public static class AddonActions
{
    /// <summary>
    /// アドオンへ callback を撃つ。`AtkUnitBase.FireCallback` を ECommons 経由で呼ぶ。
    ///
    /// 引数の意味はアドオンごとに違う。`get_addon_values` と `get_addon` で
    /// 実物を見てから撃つこと。間違った値はゲームをおかしな状態にしうる。
    /// </summary>
    public static JsonObject FireCallback(string name, int index, JsonArray values, bool updateState)
    {
        object[] converted;

        try
        {
            converted = [.. values.Select(ConvertValue)];
        }
        catch (ArgumentException ex)
        {
            return new JsonObject
            {
                ["ok"] = false,
                ["error"] = ex.Message,
            };
        }

        unsafe
        {
            var addon = (AtkUnitBase*)Svc.GameGui.GetAddonByName(name, index).Address;

            if (addon is null)
            {
                return new JsonObject
                {
                    ["ok"] = false,
                    ["error"] = $"Addon '{name}' (index {index}) is not loaded.",
                };
            }

            if (!addon->IsVisible)
            {
                return new JsonObject
                {
                    ["ok"] = false,
                    ["error"] = $"Addon '{name}' is loaded but not visible. Refusing to fire a callback at it.",
                };
            }

            Log.Warning($"Firing a callback at {name}[{index}] with "
                      + $"[{string.Join(", ", converted)}] (updateState: {updateState})");

            try
            {
                Callback.Fire(addon, updateState, converted);
            }
            catch (Exception ex)
            {
                Log.Error($"FireCallback failed: {ex}");

                return new JsonObject
                {
                    ["ok"] = false,
                    ["error"] = ex.Message,
                };
            }
        }

        return new JsonObject
        {
            ["ok"] = true,
            ["addon"] = name,
            ["index"] = index,
            ["updateState"] = updateState,
            ["sentValues"] = values.DeepClone(),
            ["note"] = "The callback was sent. Check the result with get_addon / get_ui_state; "
                     + "firing does not tell you whether the addon accepted it.",
        };
    }

    /// <summary>
    /// JSON の値を <c>Callback.Fire</c> が受け付ける型へ寄せる。
    /// 整数は int、小数は float、真偽は bool、文字列は string。
    /// </summary>
    private static object ConvertValue(JsonNode? node)
    {
        if (node is null)
        {
            throw new ArgumentException("null is not a valid callback value.");
        }

        return node.GetValueKind() switch
        {
            JsonValueKind.Number => ToNumber(node),
            JsonValueKind.String => node.GetValue<string>(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new ArgumentException(
                $"Callback values must be a number, string or boolean. Got: {node.ToJsonString()}"),
        };
    }

    private static object ToNumber(JsonNode node)
    {
        var value = node.GetValue<double>();

        return value == Math.Floor(value) && value is >= int.MinValue and <= int.MaxValue
            ? (int)value
            : (float)value;
    }
}
