using System.Text.Json.Nodes;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace DalamudMcp.Game.Providers;

/// <summary>
/// アドオン（UI）の内部を読む。
///
/// **フレームスレッドから呼ぶこと。**
///
/// 目的は「ノードインデックスを決め打ちする実装を書く前に、実物の構造を確かめる」こと。
/// AutoTreasure の方針どおり、決め打ちで叩く実装より
/// `AddonMaster` / `Callback.Fire` が使えるかを調べるための材料を出す。
/// <see cref="Values"/> の AtkValues が `Callback.Fire` の引数を特定する手がかりになる。
///
/// ノード数は多い（1 アドオンで数百）ので、深さと件数の上限を必ず効かせる。
/// </summary>
public static class AddonSnapshots
{
    public const int DefaultMaxDepth = 6;
    public const int DefaultMaxNodes = 200;
    public const int MaxNodesLimit = 2000;

    // ── アドオンの取得 ───────────────────────────────────────────

    private static unsafe AtkUnitBase* Find(string name, int index)
        => (AtkUnitBase*)Svc.GameGui.GetAddonByName(name, index).Address;

    private static JsonObject NotFound(string name, int index) => new()
    {
        ["available"] = false,
        ["unavailableReason"] = $"Addon '{name}' (index {index}) is not loaded. "
                              + "Use get_ui_state to list the addons that are loaded right now.",
    };

    // ── ノードツリー ────────────────────────────────────────────

    /// <param name="name">アドオン名。`get_ui_state` で出るもの。</param>
    /// <param name="index">同名アドオンの 1 始まりの番号。</param>
    /// <param name="maxDepth">たどる深さ。</param>
    /// <param name="maxNodes">返すノード数の上限。</param>
    /// <param name="includeInvisible">非表示ノードも含めるか。</param>
    public static JsonObject Addon(string name, int index, int maxDepth, int maxNodes, bool includeInvisible)
    {
        var nodes = new JsonArray();
        var emitted = 0;
        var truncated = false;

        JsonObject result;

        unsafe
        {
            var addon = Find(name, index);

            if (addon is null)
            {
                return NotFound(name, index);
            }

            result = new JsonObject
            {
                ["available"] = true,
                ["name"] = addon->NameString,
                ["visible"] = addon->IsVisible,
                ["id"] = addon->Id,
                ["x"] = addon->X,
                ["y"] = addon->Y,
                ["scale"] = addon->Scale,
                ["nodeListCount"] = addon->UldManager.NodeListCount,
                ["atkValuesCount"] = addon->AtkValuesCount,
            };

            if (addon->RootNode is not null)
            {
                Walk(addon->RootNode, 0, nodes, ref emitted, ref truncated, maxDepth, maxNodes, includeInvisible);
            }
        }

        result["returnedNodes"] = nodes.Count;
        result["truncated"] = truncated;
        result["nodes"] = nodes;

        if (truncated)
        {
            result["truncatedNote"] =
                "Hit maxNodes or maxDepth. Raise them, or narrow the search with find_addon_text.";
        }

        return result;
    }

    /// <summary>兄弟をたどりつつ、子へ降りる。ツリー構造は depth で表す。</summary>
    private static unsafe void Walk(
        AtkResNode* node,
        int depth,
        JsonArray output,
        ref int emitted,
        ref bool truncated,
        int maxDepth,
        int maxNodes,
        bool includeInvisible)
    {
        while (node is not null)
        {
            if (emitted >= maxNodes)
            {
                truncated = true;
                return;
            }

            var visible = node->NodeFlags.HasFlag(NodeFlags.Visible);

            if (includeInvisible || visible)
            {
                output.Add(Describe(node, depth, visible));
                emitted++;
            }

            if (depth + 1 > maxDepth)
            {
                truncated = true;
            }
            else
            {
                // コンポーネントノードは自前のノードリストを持っているので、そちらへ降りる。
                if ((ushort)node->Type >= 1000)
                {
                    var component = ((AtkComponentNode*)node)->Component;

                    if (component is not null && component->UldManager.RootNode is not null)
                    {
                        Walk(component->UldManager.RootNode, depth + 1, output, ref emitted, ref truncated,
                            maxDepth, maxNodes, includeInvisible);
                    }
                }
                else if (node->ChildNode is not null)
                {
                    Walk(node->ChildNode, depth + 1, output, ref emitted, ref truncated,
                        maxDepth, maxNodes, includeInvisible);
                }
            }

            node = node->PrevSiblingNode;
        }
    }

    private static unsafe JsonObject Describe(AtkResNode* node, int depth, bool visible)
    {
        var described = new JsonObject
        {
            ["depth"] = depth,
            ["nodeId"] = node->NodeId,
            ["type"] = NodeTypeName(node->Type),
            ["visible"] = visible,
            ["x"] = node->X,
            ["y"] = node->Y,
            ["width"] = node->Width,
            ["height"] = node->Height,
            ["childCount"] = node->ChildCount,
        };

        if (node->Type == NodeType.Text)
        {
            var text = ((AtkTextNode*)node)->NodeText.GetText();
            described["text"] = text;
            described["textId"] = ((AtkTextNode*)node)->TextId;
        }

        if ((ushort)node->Type >= 1000)
        {
            described["componentType"] = ((ushort)node->Type - 1000).ToString();
        }

        return described;
    }

    private static string NodeTypeName(NodeType type)
        => (ushort)type >= 1000 ? $"Component({(ushort)type - 1000})" : type.ToString();

    // ── AtkValues ───────────────────────────────────────────────

    /// <summary>
    /// アドオンが保持している AtkValue の一覧。
    /// `Callback.Fire` に渡す引数を特定するときの手がかりになる
    /// （どのインデックスに何が入っているかが見える）。
    /// </summary>
    public static JsonObject Values(string name, int index)
    {
        var values = new JsonArray();
        JsonObject result;

        unsafe
        {
            var addon = Find(name, index);

            if (addon is null)
            {
                return NotFound(name, index);
            }

            result = new JsonObject
            {
                ["available"] = true,
                ["name"] = addon->NameString,
                ["visible"] = addon->IsVisible,
                ["count"] = addon->AtkValuesCount,
            };

            for (var i = 0; i < addon->AtkValuesCount; i++)
            {
                values.Add(DescribeValue(i, addon->AtkValues[i]));
            }
        }

        result["values"] = values;
        result["note"] = "These are the values the addon currently holds, not the arguments of the last callback. "
                       + "Use them to guess the shape of a Callback.Fire call.";

        return result;
    }

    private static unsafe JsonObject DescribeValue(int index, AtkValue value)
    {
        var described = new JsonObject
        {
            ["index"] = index,
            ["type"] = value.Type.ToString(),
        };

        switch (value.Type)
        {
            case AtkValueType.Int:
                described["value"] = value.Int;
                break;
            case AtkValueType.Bool:
                described["value"] = value.Byte != 0;
                break;
            case AtkValueType.UInt:
                described["value"] = value.UInt;
                break;
            case AtkValueType.Float:
                described["value"] = value.Float;
                break;
            case AtkValueType.String:
            case AtkValueType.ConstString:
            case AtkValueType.ManagedString:
                described["value"] = value.String.Value is null ? null : value.String.ToString();
                break;
            default:
                described["value"] = null;
                break;
        }

        return described;
    }

    // ── テキスト検索 ────────────────────────────────────────────

    /// <summary>1 アドオンあたりに見るノード数の上限。ツリーが深いアドオンで固まらせないため。</summary>
    private const int SearchNodeBudget = 600;

    private const int SearchMaxDepth = 12;

    /// <summary>テキストノードを探しながらツリーを降りる。</summary>
    private static unsafe void SearchNodes(
        AtkUnitBase* addon,
        AtkResNode* node,
        int depth,
        string needle,
        JsonArray hits,
        int limit,
        ref int budget)
    {
        while (node is not null && budget > 0 && hits.Count < limit)
        {
            budget--;

            if (node->Type == NodeType.Text)
            {
                var text = ((AtkTextNode*)node)->NodeText.GetText();

                if (!string.IsNullOrEmpty(text) && text.Contains(needle, StringComparison.OrdinalIgnoreCase))
                {
                    hits.Add(new JsonObject
                    {
                        ["addon"] = addon->NameString,
                        ["addonVisible"] = addon->IsVisible,
                        ["nodeId"] = node->NodeId,
                        ["depth"] = depth,
                        ["nodeVisible"] = node->NodeFlags.HasFlag(NodeFlags.Visible),
                        ["text"] = text,
                    });
                }
            }

            if (depth < SearchMaxDepth)
            {
                if ((ushort)node->Type >= 1000)
                {
                    var component = ((AtkComponentNode*)node)->Component;

                    if (component is not null && component->UldManager.RootNode is not null)
                    {
                        SearchNodes(addon, component->UldManager.RootNode, depth + 1, needle, hits, limit, ref budget);
                    }
                }
                else if (node->ChildNode is not null)
                {
                    SearchNodes(addon, node->ChildNode, depth + 1, needle, hits, limit, ref budget);
                }
            }

            node = node->PrevSiblingNode;
        }
    }

    /// <summary>
    /// 表示中のアドオンを横断してテキストノードを検索する。
    /// 「この文字列はどのアドオンのどのノードに出ているのか」を一発で特定するためのもの。
    /// </summary>
    public static JsonObject FindText(string needle, bool onlyVisible, int limit)
    {
        var hits = new JsonArray();
        var scannedAddons = 0;

        unsafe
        {
            var manager = RaptureAtkUnitManager.Instance();

            if (manager is null)
            {
                return new JsonObject
                {
                    ["available"] = false,
                    ["unavailableReason"] = "RaptureAtkUnitManager is not available yet.",
                };
            }

            var depthLayers = manager->DepthLayers;

            for (var depth = 0; depth < depthLayers.Length && hits.Count < limit; depth++)
            {
                var list = depthLayers[depth];

                for (var i = 0; i < list.Count && i < list.Entries.Length && hits.Count < limit; i++)
                {
                    var addon = list.Entries[i].Value;

                    if (addon is null || (onlyVisible && !addon->IsVisible))
                    {
                        continue;
                    }

                    scannedAddons++;

                    // テキストノードの多くはコンポーネントの内側にあるので、
                    // 平坦な NodeList ではなくツリーをたどる（平坦な一覧では取りこぼす）。
                    if (addon->RootNode is not null)
                    {
                        var budget = SearchNodeBudget;
                        SearchNodes(addon, addon->RootNode, 0, needle, hits, limit, ref budget);
                    }
                }
            }
        }

        return new JsonObject
        {
            ["available"] = true,
            ["query"] = needle,
            ["scannedAddons"] = scannedAddons,
            ["hits"] = hits,
            ["note"] = hits.Count >= limit ? "Result truncated by limit." : null,
        };
    }
}
