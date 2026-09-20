# ツール仕様

MCP エンドポイント: `http://127.0.0.1:47800/mcp`（ポートは設定で変更可）

すべて読み取り専用。値が取れない状況（未ログイン、エリア移動中、パーティ未編成）は
エラーにせず `available` / `unavailableReason` / `inParty` などのフィールドで理由を返す。
「取れなかった」こと自体がデバッグの材料になるため。

## 状態取得

| ツール | 引数 | 返す内容 |
|--------|------|---------|
| `ping_game` | なし | フレームスレッドへの往復確認。`loggedIn` / `territoryType` / `characterName` / `frameThreadRoundTripMs`。他のツールがタイムアウトするときは最初にこれ |
| `get_client_state` | なし | `loggedIn` / `characterName` / `currentWorld` / `homeWorld` / `territoryId` / `territoryName` / `territoryContentName` / `mapId` / `instanceNumber` / `isPvP` / `isGPosing` / `clientLanguage` / `duty{started,contentName,contentFinderConditionId}` / `flags{betweenAreas,inCombat,mounted,casting,occupied,boundByDuty,watchingCutscene}` |
| `get_player` | なし | 名前・`entityId`・`job{id,abbreviation,name}`・`level`・HP/MP/GP/CP・`isDead`・`isCasting`・`castActionId`・`onlineStatus`・`mountId`・`position`・`rotation`・`targetEntityId`・`flags`・`activeConditions[]`（立っている ConditionFlag 名の一覧） |
| `get_party` | なし | `inParty` / `memberCount` / `isAlliance` / `leaderIndex` / `leaderName` / `localPlayerIsLeader` / `members[]{index,name,isLeader,isLocalPlayer,world,job,level,hp,maxHp,mp,maxMp,territoryId,inSameTerritory,position,hasGameObject}` |
| `get_target` | なし | `target` / `targetOfTarget` / `focusTarget` / `softTarget` / `previousTarget` / `mouseOverTarget`。各要素は名前・`kind`・`entityId`・`baseId`・`objectIndex`・`isDead`・`isTargetable`・`distanceYalms`・`position`・`rotation`・`hitboxRadius`、キャラなら `level` / HP / `job`、戦闘キャラなら詠唱情報。未設定は `null` |
| `get_nearby_objects` | `radius`(yalm) / `kinds[]`(ObjectKind 名) / `nameContains` / `onlyTargetable` / `limit`(既定 20, 最大 200) / `includeSelf` | 近い順のオブジェクト一覧。`scannedSlots` / `matched` / `returned` / `playerPosition` / `objects[]`（`get_target` と同じ要約 + `distance`）。待っている宝箱やエーテライトが実在するか、距離がどれだけかを確認する用 |
| `get_environment` | なし | `weatherId` / `weatherName` / `dayTimeSeconds` / `eorzeaTime`(HH:mm) / `eorzeaTimeRaw`。天候や時間帯を待つ処理のデバッグ用（FFXIVClientStructs 経由） |
| `get_map_flag` | なし | `flagMarkerCount` / `flag{territoryId,mapId,worldX,worldZ,iconId}` / `currentTerritoryId` / `currentMapId` / `mapSizeFactor` / `mapTitle`。**`worldX`/`worldZ` はワールド空間の X / Z でマップ座標ではない**（高さは不明）。フラグへ移動する処理が動かないときはまずここ（`flagMarkerCount: 0` ならフラグ自体が立っていない） |
| `get_ui_state` | `onlyVisible`(既定 true) / `nameContains` / `limit`(既定 100, 最大 500) | 読み込まれているアドオンの一覧。`addons[]{name,visible,depthLayer,id,parentId,x,y,scale}`。ダイアログ待ちで止まっているのか、そもそも画面が出ていないのかを切り分ける（FFXIVClientStructs 経由） |
| `get_inventory` | `includeItems` | `totalSlots` / `usedSlots` / `freeSlots` / `bags[]{container,size,used,free}`。**`gil` と `items[]` は設定で `ExposeInventory` を有効にしたときだけ**（無効時は `gil: null` と `itemsOmittedReason`）。空き枠は常に返す |

## ログ取得

ファイルとメモリを読むだけなのでゲームスレッドに触らない。
**ゲームが固まっていても応答する**（止まった原因を調べるのに都合がよい）。

| ツール | 引数 | 返す内容 |
|--------|------|---------|
| `get_log` | `lines`(既定 100, 最大 2000) / `source` / `minLevel`(VRB DBG INF WRN ERR FTL) / `contains` / `pattern`(正規表現) / `sinceMinutes` / `scanBytes`(既定 1 MiB, 最大 32 MiB) | `dalamud.log` の末尾。全プラグインのログが対象。`entries[]{time,level,source,message}` と `matchedLines` / `scanTruncated` |
| `get_log_sources` | `scanBytes` | tail に出ているソース名の一覧と行数・最終出力時刻。`get_log` に渡す正確な名前を調べるのに使う |
| `get_events` | `count` / `source` / `afterSequence` | IPC で push された構造化イベント。`events[]{time,sequence,source,level,payload}` |

`get_log` の注意:

- 読むのは**ファイル末尾の `scanBytes` 分だけ**。`dalamud.log` は 15 MB を超えるので全文は読まない。
  もっと遡るなら `scanBytes` を上げる。
- ゲームが書き込み中のファイルを `FileShare.ReadWrite` で開いている。
- 行の形式は `2026-09-20 20:36:21.647 +09:00 [INF] [PluginName] message`。
  この形に合わない行（例外のスタックトレースなど）は直前の行の `message` に連結される。
- ローテーション（`dalamud.old.log`）は読まない。現在のセッションのログだけが対象。

## アドオン（UI）の内部

`AtkNode` を触る実装を書く前に、**実物の構造を確かめる**ためのもの。
ノードインデックスを推測で決め打ちせずに済む。

| ツール | 引数 | 返す内容 |
|--------|------|---------|
| `get_addon` | `name`(必須) / `index`(既定 1) / `maxDepth`(既定 6, 最大 20) / `maxNodes`(既定 200, 最大 2000) / `includeInvisible`(既定 false) | ノードツリー。`nodes[]{depth,nodeId,type,visible,x,y,width,height,childCount}`、テキストノードは `text` と `textId` 付き。コンポーネントノードは内側のノードリストへ降りる。上限に当たると `truncated: true` |
| `get_addon_values` | `name`(必須) / `index` | アドオンが今保持している `AtkValue` の配列。`values[]{index,type,value}`。**`Callback.Fire` の引数を組み立てる手がかり**。※「最後に受け取った callback の引数」ではない |
| `find_addon_text` | `text`(必須) / `onlyVisible`(既定 true) / `limit`(既定 50, 最大 200) | 読み込み済みアドオンのテキストノードを横断検索。`hits[]{addon,addonVisible,nodeId,depth,nodeVisible,text}`。画面で見えている文字列から該当アドオンを特定する |

走査はコンポーネントの内側まで降りる（平坦な `UldManager.NodeList` だけでは取りこぼす）。
検索は 1 アドオンあたり 600 ノード・深さ 12 で打ち切る。

## 書き込み系ツール（既定で無効）

| ツール | 引数 | 動作 |
|--------|------|------|
| `unsafe_fire_callback` | `name`(必須) / `index` / `values[]`(必須) / `updateState`(既定 true) | **ゲームを操作する。** アドオンへ callback を撃つ（そのUIをクリックしたときと同じ呼び出し）。アドオンが非表示なら拒否。実行のたびに警告ログを残す |

- 設定の **`AllowMutatingTools` が有効なときだけ** `tools/list` に出る。無効時は呼んでも
  `Unknown tool` になる（既定は無効）
- 引数の意味はアドオンごとに違う。**`get_addon_values` と `get_addon` で実物を見てから撃つこと。**
  間違った値は UI を変な状態にしうる
- 整数は int、小数は float、真偽は bool、文字列は string として送る
- 撃ったことしか分からない。結果は `get_addon` / `get_ui_state` で確かめる

## リソース

引数なしで意味が通るビューは `resources/list` / `resources/read` からも読める。
中身はツールと同じ（`mimeType: application/json`、`contents[0].text` に JSON 文字列）。

| URI | 対応するツール |
|-----|---------------|
| `ffxiv://state/client` | `get_client_state` |
| `ffxiv://state/player` | `get_player` |
| `ffxiv://state/party` | `get_party` |
| `ffxiv://state/target` | `get_target` |

`notifications/resources/updated` は送らない（`subscriptions/listen` 未実装）。

## 構造化イベントの送信（デバッグ対象プラグイン側）

`dalamud.log` の tail は文字列なので「どの Phase まで進んだか」を機械可読には取れない。
それが欲しい場合は、デバッグ対象のプラグインから IPC で投げる。

| IPC | シグネチャ | 用途 |
|-----|-----------|------|
| `DalamudMcp.Log.Push` | `Action<string, string, string>` | source, level, payload(JSON か任意の文字列) |
| `DalamudMcp.Log.IsAvailable` | `Func<bool>` | DalamudMcp が入っているか |

送信側は DalamudMcp が無くても動くように、取得失敗を握りつぶすラッパを置く
（AutoTreasure の `Integration/VnavmeshIPC.cs` と同じ形）。

```csharp
using Dalamud.Plugin.Ipc;
using ECommons.DalamudServices;

/// <summary>DalamudMcp へのデバッグイベント送信。未インストール時は no-op。</summary>
internal static class DebugEvents
{
    private static ICallGateSubscriber<string, string, string, object>? push;
    private static bool tried;

    private static ICallGateSubscriber<string, string, string, object>? Push()
    {
        if (!tried)
        {
            tried = true;

            try
            {
                push = Svc.PluginInterface
                    .GetIpcSubscriber<string, string, string, object>("DalamudMcp.Log.Push");
            }
            catch (Exception)
            {
                push = null; // DalamudMcp が入っていない
            }
        }

        return push;
    }

    /// <param name="level">info / warning / error など。自由文字列。</param>
    /// <param name="payload">JSON 文字列を渡すと構造化されたまま保存される。</param>
    public static void Send(string level, string payload)
    {
        try
        {
            Push()?.InvokeAction("AutoTreasure", level, payload);
        }
        catch (Exception)
        {
            // デバッグ経路で本体を落とさない
        }
    }
}
```

呼び出し例（Phase の進行を機械可読で残す）:

```csharp
DebugEvents.Send("info", JsonSerializer.Serialize(new
{
    phase = "NavigateToTreasure",
    territory = Svc.ClientState.TerritoryType,
    flagSet = AgentMap.Instance()->FlagMarkerCount > 0,
    vnavReady = VnavmeshIPC.IsReady(),
}));
```

これを仕込むと `get_events` で

```json
{"time":"...","sequence":12,"source":"AutoTreasure","level":"info",
 "payload":{"phase":"NavigateToTreasure","territory":980,"flagSet":true,"vnavReady":false}}
```

のように取れる。`afterSequence` を渡せば前回以降の差分だけをポーリングできる。

## クライアント設定

Claude Code:

```bash
claude mcp add --transport http ffxiv http://127.0.0.1:47800/mcp
```

トークンを設定している場合:

```bash
claude mcp add --transport http ffxiv http://127.0.0.1:47800/mcp --header "Authorization: Bearer <token>"
```

このリポジトリには `.mcp.json`（プロジェクトスコープ）も置いてある。
AutoTreasure 側で使うならそのファイルをコピーする。
