# 上流への追従

ゲームのパッチや上流仕様の更新で壊れる箇所の一覧。
**借用元の値を変更したら、必ずここの「同期時点」も更新すること。**

## 1. MCP 仕様

| 項目 | 手元の値 | 場所 |
|------|---------|------|
| modern リビジョン | `2026-07-28` | `Mcp/McpProtocol.cs` の `ModernVersion` |
| legacy リビジョン | `2025-11-25` / `2025-06-18` / `2025-03-26` | 同 `LegacyVersions` |
| `_meta` 予約キー | `io.modelcontextprotocol/protocolVersion` 他 | 同 `Meta*` 定数 |
| HTTP ヘッダ | `MCP-Protocol-Version` / `Mcp-Method` / `Mcp-Name` | 同 `Header*` 定数 |
| エラーコード | `-32020` HeaderMismatch / `-32021` MissingRequiredClientCapability / `-32022` UnsupportedProtocolVersion | `Mcp/JsonRpc.cs` |

**同期時点: 2026-09-20 / リビジョン 2026-07-28**

確認先:

- https://modelcontextprotocol.io/specification/latest （最新リビジョン番号）
- `/specification/2026-07-28/basic/versioning` （era 判定とバージョン交渉）
- `/specification/2026-07-28/basic/transports/streamable-http` （ヘッダ検証、GET/DELETE の扱い）
- `/specification/2026-07-28/basic` （`_meta` の必須フィールド、エラーコードの割り当て範囲）
- `/specification/2026-07-28/server/discover` （DiscoverResult の形）
- `/specification/2026-07-28/server/tools` （tools/list・tools/call の形、`resultType`）

`-32020`〜`-32099` は MCP 仕様が専有する範囲。**仕様が定義していないコードをこの範囲で出してはいけない。**
独自エラーが必要なら `-32768`〜`-32000` の外を使う。

### 意図的な仕様との差分

| 項目 | 仕様 | この実装 |
|------|------|---------|
| 必須ヘッダの欠落 | 拒否が MUST | 既定では通す（`StrictHeaderValidation` で MUST の挙動に切り替え）。**食い違いは常に拒否** |
| `io.modelcontextprotocol/clientCapabilities` の欠落 | `-32602` が MUST | 同上。strict のときだけ拒否 |
| SSE レスポンス | クライアントは両方対応が MUST、サーバは選択可 | 常に `application/json`。SSE は出さない |
| `subscriptions/listen` | 変更通知の経路 | 未実装（`listChanged` を申告していないので整合） |
| MRTR / elicitation / sampling | 任意 | 未実装 |
| ページネーション（`cursor`） | 任意 | 未実装（ツール数が少ないので 1 ページで返す） |
| キャッシュヒント（`ttlMs` / `cacheScope`） | `server/discover`・`tools/list`・`resources/list`・`resources/read` の `resultType: "complete"` に **MUST** | 実装済み。`cacheScope` は常に `private`（ローカル 1 ユーザー専用で、内容も設定とキャラ状態で変わるため）。`ttlMs` は discover 60s / 一覧 30s / `resources/read` 0 |

緩めている 2 点はデバッグ用途で実装の粗いクライアントも繋げるため。
食い違いを常に拒否するのは、ヘッダと本文で別の値を信じる経路を作らないため（仕様の意図もそこ）。

## 2. Dalamud SDK / API

| 項目 | 手元の値 | 場所 |
|------|---------|------|
| SDK | `Dalamud.NET.Sdk/15.0.0` | `DalamudMcp/DalamudMcp.csproj` |
| ECommons | `3.2.1.18` | 同 |
| 参照している Dalamud | API 15（確認したのは 15.0.3.5） | `%APPDATA%\XIVLauncher\addon\Hooks\dev\` |

**同期時点: 2026-09-20 / Dalamud 15.0.3.5**

API 名は推測で書かず、手元の配布物から引く。

```bash
D="$APPDATA/XIVLauncher/addon/Hooks/dev"
grep -o 'name="[PMF]:Dalamud.Plugin.Services.IObjectTable[^"]*"' "$D/Dalamud.xml" | sort -u
```

XML ドキュメントに出ない型やプロパティの**型**はメタデータを読む。

```powershell
$p="$env:APPDATA\XIVLauncher\addon\Hooks\dev"
$asm=[System.Reflection.Assembly]::LoadFrom("$p\Dalamud.dll")
$asm.GetType("Dalamud.Plugin.Services.IClientState").GetProperties() |
  ForEach-Object { "$($_.PropertyType.Name) $($_.Name)" }
```

Dalamud 15 で変わっていて間違えやすい箇所:

| 用途 | 現在の API | 使ってはいけない旧 API |
|------|-----------|---------------------|
| ローカルプレイヤー | `Svc.Objects.LocalPlayer` | `Svc.ClientState.LocalPlayer`（削除済み） |
| オブジェクト ID | `IGameObject.BaseId` | `DataId`（Obsolete） |
| 距離 | `IGameObject.CurrentDistance` | `YalmDistanceX`（Obsolete） |
| ジョブ | `ClassJob.RowId` / `ClassJob.ValueNullable?.Name` | `ClassJob.Id` / `GameData.Name` |
| パーティ | `Svc.Party` (`IPartyList`) | `GroupManager` 経由（リーダーも HP も取れない） |
| ゾーンのインスタンス番号 | `Svc.ClientState.Instance` (uint) | — |

Lumina のシートは `ValueNullable?` で引く（`Value` は行が無いと投げる）。

```csharp
Svc.Data.GetExcelSheet<TerritoryType>().GetRowOrDefault(id)?.PlaceName.ValueNullable?.Name.ExtractText()
```

## 3. FFXIVClientStructs への依存

Dalamud の managed API に無い情報はここから読んでいる。**ゲームのパッチで最も壊れやすい箇所**
（構造体のオフセットやフィールド名が変わる）。

| 読んでいるもの | 使っているメンバ | 場所 |
|---------------|-----------------|------|
| 所持品 | `InventoryManager.Instance()` / `GetInventoryContainer` / `GetInventorySlot` / `GetInventoryItemCount` / `InventoryItem.{ItemId,Quantity,Flags,Condition,SpiritbondOrCollectability}` | `Game/Providers/InventorySnapshots.cs` |
| 天候 | `EnvManager.Instance()->{ActiveWeather,DayTimeSeconds}` | `Game/Providers/ClientStructSnapshots.cs` |
| エオルゼア時間 | `Framework.Instance()->ClientTime.EorzeaTime` | 同上 |
| マップのフラグ | `AgentMap.Instance()->{FlagMarkerCount,FlagMapMarkers,CurrentTerritoryId,CurrentMapId,CurrentMapSizeFactorFloat,MapTitleString}`、`FlagMapMarker.{TerritoryId,MapId,XFloat,YFloat,MapMarker.IconId}` | 同上 |
| 開いているアドオン | `RaptureAtkUnitManager.Instance()->DepthLayers`、`AtkUnitList.{Count,Entries}`、`AtkUnitBase.{NameString,IsVisible,Id,ParentId,X,Y,Scale}` | 同上 |

**同期時点: 2026-09-20 / 手元の FFXIVClientStructs.dll（Dalamud 15.0.3.5 同梱）**

壊れ方は 2 通り。**フィールド名の変更はビルドが落ちる**ので気づける。
**オフセットの変更は落ちずに値だけ嘘になる**ので、パッチ後は必ず実機で値を確認すること
（`get_environment` の天候名、`get_map_flag` の座標、`get_ui_state` のアドオン名）。

`ClientStructSnapshots` の各メソッドは `Instance()` の null を見てから読み、
取れなければ `available: false` を返す。1 つ壊れても他のツールを巻き込まない。

メンバー名と型は配布物から引ける。

```powershell
$p="$env:APPDATA\XIVLauncher\addon\Hooks\dev"
$asm=[System.Reflection.Assembly]::LoadFrom("$p\FFXIVClientStructs.dll")
$asm.GetType("FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentMap").GetFields() |
  ForEach-Object { "$($_.FieldType.Name) $($_.Name)" }
```

`ポインタを触る文だけ` を `unsafe { }` で囲む方針（型全体を unsafe にしない）。
`async` メソッドは `unsafe` ブロックの中で `await` できないので、
「ポインタ操作 → 値をローカルに退避 → ブロックの外で組み立て」の形にしてある。

## 4. dalamud.log の行形式

`Logs/DalamudLogTail.cs` の正規表現が依存している。

```
2026-09-20 20:36:21.647 +09:00 [INF] [PluginName] message
```

**同期時点: 2026-09-20 / Dalamud 15.0.3.5**

Dalamud のロガー設定が変わると壊れる。壊れたときは `entries` が空か、
全部が直前行への継続として連結されるので気づける。確認は次のコマンド。

```bash
tail -5 "$APPDATA/XIVLauncher/dalamud.log"
```

## 5. AtkNode まわり（アドオン内部の読み書き）

`Game/Providers/AddonSnapshots.cs` と `Game/Actions/AddonActions.cs` が依存している。

| 用途 | 使っているメンバ |
|------|-----------------|
| アドオン取得 | `Svc.GameGui.GetAddonByName(name, index).Address` → `AtkUnitBase*` |
| ノードツリー | `AtkUnitBase.RootNode`、`AtkResNode.{NodeId,Type,NodeFlags,X,Y,Width,Height,ChildCount,ChildNode,PrevSiblingNode}` |
| テキスト | `AtkTextNode.{NodeText,TextId}`、`Utf8String.GetText()`（ECommons。`ExtractText` は Obsolete） |
| コンポーネント | `AtkComponentNode.Component->UldManager.RootNode` |
| AtkValue | `AtkUnitBase.{AtkValues,AtkValuesCount}`、`AtkValue.{Type,Int,UInt,Bool,Float,String}`、`AtkValueType` |
| callback 送信 | `ECommons.Automation.Callback.Fire(AtkUnitBase*, bool updateState, params object[])` |

**同期時点: 2026-09-20 / Dalamud 15.0.3.5 同梱の FFXIVClientStructs**

ツリーの歩き方に注意: 子は `ChildNode` から入り、**`PrevSiblingNode` でたどる**（描画順の都合）。
`NextSiblingNode` で回すと逆順になり、取りこぼす。

コンポーネントノード（`(ushort)Type >= 1000`）の中身は親のノードツリーに現れないので、
`Component->UldManager.RootNode` へ降りる必要がある。**平坦な `UldManager.NodeList` だけを見ると
テキストの大半を取りこぼす**（`find_addon_text` で実際に踏んだ）。

`AtkValueType` は名前が変わることがある（`String8` は `ConstString` へ改名済み）。
