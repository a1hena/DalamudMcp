using System.Text.Json.Nodes;
using FFXIVClientStructs.FFXIV.Client.Game;
using LuminaItem = Lumina.Excel.Sheets.Item;

namespace DalamudMcp.Game.Providers;

/// <summary>
/// 所持品の読み取り。
///
/// **フレームスレッドから呼ぶこと。**
///
/// 内容は個人情報に近いので既定では公開しない（<c>Configuration.ExposeInventory</c>）。
/// 無効時も「無効だから返せない」ことは伝える（空き枠だけは自動化のデバッグに必要なので返す）。
///
/// ポインタを触る文だけを unsafe で囲む。型全体を unsafe にしない。
/// </summary>
public static class InventorySnapshots
{
    /// <summary>ギルのアイテム ID。</summary>
    private const uint GilItemId = 1;

    private static readonly InventoryType[] PlayerBags =
    [
        InventoryType.Inventory1,
        InventoryType.Inventory2,
        InventoryType.Inventory3,
        InventoryType.Inventory4,
    ];

    public static JsonObject Inventory(bool includeItems)
    {
        if (Svc.Objects.LocalPlayer is null)
        {
            return new JsonObject
            {
                ["available"] = false,
                ["unavailableReason"] = Svc.ClientState.IsLoggedIn
                    ? "The local player object is not present yet (loading or between areas)."
                    : "Not logged in.",
            };
        }

        var exposeItems = includeItems && DalamudMcp.C.ExposeInventory;

        var bags = new JsonArray();
        var items = new JsonArray();

        var totalSlots = 0;
        var usedSlots = 0;
        long gil = 0;
        var managerAvailable = false;

        unsafe
        {
            var manager = InventoryManager.Instance();

            if (manager is not null)
            {
                managerAvailable = true;
                gil = manager->GetInventoryItemCount(GilItemId);

                foreach (var type in PlayerBags)
                {
                    var container = manager->GetInventoryContainer(type);

                    if (container is null || !container->IsLoaded)
                    {
                        continue;
                    }

                    var bagUsed = 0;

                    for (var slot = 0; slot < container->Size; slot++)
                    {
                        var item = container->GetInventorySlot(slot);

                        if (item is null || item->ItemId == 0)
                        {
                            continue;
                        }

                        bagUsed++;

                        if (exposeItems)
                        {
                            items.Add(DescribeItem(type, slot, item));
                        }
                    }

                    totalSlots += container->Size;
                    usedSlots += bagUsed;

                    bags.Add(new JsonObject
                    {
                        ["container"] = type.ToString(),
                        ["size"] = container->Size,
                        ["used"] = bagUsed,
                        ["free"] = container->Size - bagUsed,
                    });
                }
            }
        }

        if (!managerAvailable)
        {
            return new JsonObject
            {
                ["available"] = false,
                ["unavailableReason"] = "The game inventory manager is not available yet.",
            };
        }

        var result = new JsonObject
        {
            ["available"] = true,
            // ギルも内容側の情報として扱う。空き枠だけは常に返す（自動化が止まる典型的な原因なので）。
            ["gil"] = exposeItems ? gil : null,
            ["totalSlots"] = totalSlots,
            ["usedSlots"] = usedSlots,
            ["freeSlots"] = totalSlots - usedSlots,
            ["bags"] = bags,
            ["itemsIncluded"] = exposeItems,
        };

        if (exposeItems)
        {
            result["items"] = items;
        }
        else if (includeItems)
        {
            result["itemsOmittedReason"] =
                "Item contents are not exposed. Enable 'ExposeInventory' in the plugin settings.";
        }

        return result;
    }

    private static unsafe JsonObject DescribeItem(InventoryType type, int slot, InventoryItem* item)
    {
        var row = Svc.Data.GetExcelSheet<LuminaItem>().GetRowOrDefault(item->ItemId);

        return new JsonObject
        {
            ["container"] = type.ToString(),
            ["slot"] = slot,
            ["itemId"] = item->ItemId,
            ["name"] = row?.Name.ExtractText(),
            ["quantity"] = item->Quantity,
            ["highQuality"] = item->Flags.HasFlag(InventoryItem.ItemFlags.HighQuality),
            ["condition"] = item->Condition,
            ["spiritbondOrCollectability"] = item->SpiritbondOrCollectability,
            ["itemLevel"] = row?.LevelItem.RowId,
        };
    }
}
