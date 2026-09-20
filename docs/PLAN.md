# DalamudMcp 作業計画

FFXIV に Dalamud プラグインとして読み込み、ゲームクライアントのインスタンス情報を
MCP (Model Context Protocol) サーバとして外部の AI クライアントへ公開する。

## 目的

**自作プラグイン（AutoTreasure など）が想定外の挙動をしたときのデバッグ経路**として使う。
実機を見ながら人間が報告する代わりに、AI が直接クライアントを覗けるようにするのが狙い。
そのため次の 2 経路を両方用意する。

1. **状態取得の経路** — 「今どうなっているか」を直接読む。
   プレイヤー・パーティ・ターゲット・テリトリ・インスタンス・周辺オブジェクト・コンテンツ進行。
   「AutoTreasure が止まった」ときに、未ログインなのか、エリア移動中なのか、
   ターゲットが取れていないのか、インベントリが埋まっているのかを AI 側から切り分けられる。
2. **ログ取得の経路** — 「何が起きたか」を時系列で読む。
   - **受動 (tail)**: `%APPDATA%\XIVLauncher\dalamud.log` を末尾から読む。
     対象プラグインに手を入れずに全プラグインのログが取れる。既存の AutoTreasure の
     `Svc.Log.*` 出力はそのまま拾える。
   - **能動 (push)**: `DalamudMcp.Log.Push` という IPC を公開し、デバッグしたいプラグインから
     構造化イベント（タグ・フェーズ・任意の key/value）を投げてもらってリングバッファに溜める。
     tail の文字列パースに頼らず「どの Phase まで進んだか」を機械可読で取れる。

この 2 経路が本命なので、ログ経路は状態取得と同じ Phase 2 の扱いにする（下記 Phase 2b）。

## 0. 前提・バージョン方針

`../AutoTreasure` と同一スタックに揃える（同じ Dalamud 配布物を参照するため）。

| 項目 | 採用値 | 根拠 |
|------|--------|------|
| SDK | `Dalamud.NET.Sdk/15.0.0` | AutoTreasure と同一 |
| Dalamud API | 15（手元の配布物は 15.0.3.5） | `%APPDATA%\XIVLauncher\addon\Hooks\dev\` |
| TFM | .NET 10（SDK が決定） | `Dalamud.runtimeconfig.json` = `net10.0` |
| ECommons | 3.2.1.18 | `Svc.*` / `AddonMaster` を使うため |
| JSON | `System.Text.Json`（共有フレームワーク同梱） | 依存 DLL を増やさない |
| MCP 仕様 | **2026-07-28** | ステートレス・コア、Streamable HTTP |

- 検証手段は「ビルド（0 エラー 0 警告を維持）」と「`curl` による JSON-RPC 疎通」。
  **Dev Plugin 登録済みなら Release ビルドで Dalamud が自動リロードするので、実機の実データで確認できる**
  （当初は不可と見ていたが、実際には毎フェーズこの方法で確認した）。
  ただし**ゲーム内 UI の見た目と操作は確認できない**ので、そこは未検証と明示して報告する。
- 公式 C# SDK (`ModelContextProtocol`) は ASP.NET Core / `Microsoft.Extensions.*` に依存し、
  Dalamud のランタイムには ASP.NET Core 共有フレームワークが無い。Phase 0 で
  `ModelContextProtocol.Core` 単体（トランスポート抜き）が追加 DLL 数個で載るかを検証し、
  **載らなければ JSON-RPC を自前実装**（プロトコル面は薄いので現実的）。

## 1. アーキテクチャ

```
MCP クライアント (Claude Code 等)
  │  Streamable HTTP (JSON-RPC 2.0 / POST http://127.0.0.1:<port>/mcp)
  ▼
HttpServer            … HttpListener、127.0.0.1 のみ bind、専用スレッドで GetContext ループ
  ▼
JsonRpcDispatcher     … initialize / ping / tools/list / tools/call / resources/* のルーティング
  ▼
ToolRegistry          … ツール定義（名前・説明・inputSchema）とハンドラの対応表
  ▼
GameStateAccess       … ★ここでゲームスレッドへマーシャリング
  ▼
Providers (ClientStateProvider / PartyProvider / ObjectProvider / DutyProvider …)
  ▼
DTO (record) → JSON
```

### 設計上の要点

1. **ゲームスレッド制約が最重要**。HTTP はワーカースレッドで動くので、ゲーム構造体を
   そのスレッドから読んではいけない。すべての読み取りを
   `Svc.Framework.RunOnFrameworkThread(...)` 経由にし、**必ずタイムアウトを付ける**
   （ログイン画面やロード中に Framework が回らずデッドロックするのを防ぐ）。
   タイムアウト時は JSON-RPC エラーを返す。
2. オブジェクトテーブル全走査のような重い取得は、`Framework.Update` で
   N フレームごとにスナップショット（immutable record）を作って差し替え、
   HTTP 側はその参照を読むだけにする。フレーム負荷をリクエスト数から切り離す。
3. **既定は読み取り専用**。当初は「書き込みは一切実装しない（層とスイッチだけ用意）」で始めたが、
   Phase 3c で AtkNode を触る実装を支えるため、**ユーザーの判断で `unsafe_fire_callback` を追加した**。
   層とスイッチの決め事はそのまま生きている:
   - `ToolRegistry` にツールの分類（`ReadOnly` / `Mutating`）を持たせる
   - `Mutating` は `Configuration.AllowMutatingTools`（既定 false）が true のときだけ `tools/list` に出す
   - ツール名は `unsafe_*` プレフィックスで分ける
   - 書き込みの実体は `Game/Actions/` に分離する（読み取りの `Game/Providers/` に混ぜない）
   - 実行のたびに警告ログを残す
4. セキュリティ: `127.0.0.1` 固定 bind / `Origin` ヘッダ検証 / 任意の
   `Authorization: Bearer <token>`。ローカルの任意プロセスからキャラ情報が読めるため、
   既定ポートは非自明な値にし、設定 UI でトークン必須にできるようにする。
5. 仕様 2026-07-28 はステートレスなので、セッション ID 管理も SSE も必須ではない。
   まず **POST 単発 + `application/json` レスポンス**だけを実装し、SSE は後回し。

## 2. ファイル構成（予定）

```
DalamudMcp.sln
DalamudMcp/
  DalamudMcp.csproj          Dalamud.NET.Sdk/15.0.0 + ECommons
  DalamudMcp.json            プラグインマニフェスト
  global.cs                  global using（AutoTreasure と同形）
  DalamudMcp.cs              IDalamudPlugin。P / C シングルトン、/dmcp コマンド
  Configuration.cs           ポート・トークン・自動起動・公開範囲トグル
  Mcp/
    HttpServer.cs            HttpListener とスレッド管理
    JsonRpcDispatcher.cs     JSON-RPC 2.0（単発 / バッチ / エラーコード）
    McpProtocol.cs           initialize 応答・protocolVersion・capabilities
    ToolRegistry.cs          ツール定義と inputSchema
    Tools/*.cs               ツール 1 個 = 1 ファイル
  Game/
    GameStateAccess.cs       Framework マーシャリング + タイムアウト
    SnapshotService.cs       毎フレームのスナップショット更新
    Providers/*.cs           領域別の読み取り
  Dto/*.cs                   シリアライズ用 record
  Windows/ConfigWindow.cs    設定 UI（状態表示・ポート・トークン・接続ログ）
docs/PLAN.md, docs/TOOLS.md, docs/UPSTREAM.md
CLAUDE.md, README.md
```

命名の注意（AutoTreasure で踏んだ地雷）: `InventoryManager` / `ObjectKind` /
`BattleNpcSubKind` は Dalamud 側と FFXIVClientStructs 側の両方に存在する。
`global.cs` で `FFXIVClientStructs.FFXIV.Client.Game` を global using するなら、
using エイリアスでどちら側かを固定する。

## 3. 公開するツール（段階導入）

| ツール | 返す内容 | 主な API | Phase |
|--------|---------|----------|-------|
| `get_client_state` | ログイン有無、キャラ名 / ワールド / ホームワールド、テリトリ ID と名前、インスタンス番号、duty 進行、ブロック系フラグ。**天候と ET は未実装**（Dalamud に API が無く FFXIVClientStructs が必要） | `Svc.ClientState`（`Instance` が公開インスタンス番号）, `Svc.DutyState`, `Svc.Condition`, `Svc.Data`(Lumina) | 2 |
| `get_player` | HP/MP、ジョブ（`ClassJob.RowId` / `.Value.Name`）、レベル、座標・向き、Condition フラグ（戦闘中・搭乗中・エリア移動中） | `Svc.Objects.LocalPlayer`, `Svc.Condition` | 2 |
| `get_party` | メンバー一覧（名前・ジョブ・HP・座標）、リーダー、クロスワールドか | `Svc.Party`, `Svc.Party.PartyLeaderIndex` | 2 |
| `get_target` | 現在・フォーカス・自分を対象にしている敵の情報 | `Svc.Targets` | 2 |
| `get_nearby_objects` | 半径・種別・名前・件数でフィルタしたオブジェクト一覧 | `Svc.Objects`（リクエストごとに 1 回走査。テーブルが 600 件程度なのでスナップショットは持たせていない） | 3 |
| ~~`get_duty_state`~~ | `get_client_state` の `duty` に統合した（`IDutyState.IsDutyStarted` と `ContentFinderCondition` のみ。ボス名とワイプ判定は Dalamud の API に無いので未実装） | `IDutyState` | 2 |
| `get_inventory` | ギル、空きスロット、所持アイテム（要オプトイン） | `InventoryManager.Instance()` | 3 |
| `get_ui_state` | 開いているアドオン一覧（AI に「今どの画面か」を教える） | `RaptureAtkUnitManager`（`Svc.GameGui` では一覧が取れない） | 3b |
| `get_environment` | 天候とエオルゼア時間 | `EnvManager`, `Framework.Instance()->ClientTime` | 3b |
| `get_map_flag` | 地図のフラグマーカーと現在のマップ | `AgentMap` | 3b |

ログ経路のツール:

| ツール | 返す内容 | 実装 | Phase |
|--------|---------|------|-------|
| `get_log` | Dalamud ログの末尾 N 行。プラグイン名 / レベル / 時刻 / 正規表現でフィルタ | `dalamud.log` を `FileShare.ReadWrite` で開いて末尾から読む | 2b |
| `get_events` | IPC で push された構造化イベント（リングバッファ） | `Log/EventBuffer.cs` | 2b |
| `get_log_sources` | ログに出ているプラグイン名の一覧と最終出力時刻 | tail の集計 | 2b |

- `dalamud.log` はゲームが書き込み中のファイルなので、必ず `FileShare.ReadWrite` で開き、
  末尾からのシーク読みにする（全文ロードしない）。ローテーション（`dalamud.log.old`）に注意。
- push 用 IPC は `DalamudMcp.Log.Push` = `Action<string, string, string>`（source, level, json）で公開。
  未インストール時は呼び出し側で no-op になるよう、AutoTreasure 側にも薄いラッパを置く想定
  （AutoTreasure の `Integration/VnavmeshIPC.cs` と同じ書き方）。

公開範囲は「クライアント状態を広く」で確定（ユーザー決定）。上表がそのまま最終スコープ。
書き込み系は `Game/Actions/` に集約する（現在は `unsafe_fire_callback` のみ）。

`resources` としても同じ内容を `ffxiv://state/client` 等で読めるようにする（Phase 3）。
`Svc.ClientState.Login/Logout/TerritoryChanged` を購読して `notifications/resources/updated`
を送るのは SSE 実装後の任意項目。

各ツールは「値が取れない理由」（未ログイン、エリア移動中、パーティ未編成）を
エラーではなく構造化フィールドで返す。AI が状態を誤解しないようにするため。

## 4. フェーズとタスク

### 進捗（2026-09-20）

| Phase | 状態 |
|-------|------|
| 0 足場 | 完了。実機ロード確認済み |
| 1 トランスポート | 完了。実機で `curl` 疎通確認済み。dual-era（modern + legacy）で応答 |
| 2 コア情報ツール | 完了。`ping_game` / `get_client_state` / `get_player` / `get_party` / `get_target` を実データで確認 |
| 2b ログ経路 | 完了。`get_log` / `get_log_sources` / `get_events` を実データで確認。IPC は `/dmcp testevent` で送受信・JSON の構造化保存・`afterSequence` の差分取得まで確認済み |
| 3 拡張と resources | 完了。`get_nearby_objects` / `get_inventory` / `resources/list` `resources/read` を実データで確認 |
| 3b FFXIVClientStructs | 完了。`get_environment`（天候・ET）/ `get_map_flag`（フラグマーカー）/ `get_ui_state`（開いているアドオン）を実データで確認 |
| 3c アドオン内部 | 完了。`get_addon` / `get_addon_values` / `find_addon_text` を実データで確認。`unsafe_fire_callback` は封印動作のみ確認、**実射は未検証** |
| 4 設定 UI | 完了。5 タブ（サーバ / ツール / ログ経路 / リクエスト / 自身のログ）。**UI 操作は未確認** |
| 5 配布 | README / CLAUDE.md / docs は作成済み。リポジトリ JSON は未 |

Phase 0 で挙げた未確定事項は両方解決した。

1. 公式 C# SDK は不採用。JSON-RPC を自前実装した（プロトコル面は薄く、依存 DLL も増えない）
2. `HttpListener` は**非管理者権限のままポート 47800 に bind できた**。URL 予約は不要だった。
   `TcpListener` へのフォールバックは未使用のまま（トランスポート層は分離してある）


### Phase 0 — 足場づくり（検証: プラグインがロードされ `/dmcp` が応答する）
1. `git init`、`.gitignore`（AutoTreasure のものを流用）
2. `DalamudMcp.sln` / `.csproj` / `.json` / `global.cs` を作成
3. 最小の `IDalamudPlugin` + `ConfigWindow` + `/dmcp` コマンド
4. `dotnet build -c Release` が 0 エラー 0 警告
5. 公式 C# SDK 採否を決定（`ModelContextProtocol.Core` の依存 DLL を実測）

### Phase 1 — MCP トランスポート（検証: `curl` と MCP Inspector で疎通）
1. `HttpServer`（HttpListener / 専用スレッド / Dispose で確実停止）
2. `JsonRpcDispatcher`（`-32700`〜`-32603` のエラーコード、未知メソッドの扱い）
3. `initialize` / `ping` / `tools/list` / `tools/call`、`protocolVersion: 2026-07-28`
4. ダミーツール `ping_game` 1 個で往復を確認
5. `GameStateAccess`（Framework マーシャリング + タイムアウト + 例外の JSON-RPC 変換）
6. `claude mcp add --transport http ffxiv http://127.0.0.1:<port>/mcp` での接続確認

### Phase 2 — コア情報ツール（検証: ビルド + Inspector でスキーマと応答形）
`get_client_state` / `get_player` / `get_party` / `get_target` を実装。
API 名は推測せず、`Dalamud.xml` から実際の定義を引いて確認する。

```bash
D="$APPDATA/XIVLauncher/addon/Hooks/dev"
grep -o 'name="[PMF]:Dalamud.Plugin.Services.IObjectTable[^"]*"' "$D/Dalamud.xml" | sort -u
```

Dalamud 15 で変わった箇所（AutoTreasure の CLAUDE.md にある表）に注意:
`Svc.Objects.LocalPlayer`（`ClientState.LocalPlayer` は削除済み）、`ClassJob.RowId`、
`BattleNpcSubKind.Combatant`、パーティ情報は `GroupManager` ではなく `IPartyList`。

### Phase 2b — ログ経路（検証: ビルド + `get_log` が実ログを返すこと）
1. `Log/DalamudLogTail.cs` — `dalamud.log` の末尾読み、行パース（時刻 / レベル / ソース / 本文）、ローテーション対応
2. `Log/EventBuffer.cs` — push イベントのリングバッファ（既定 2000 件、スレッドセーフ）
3. `Log/LogIpc.cs` — `DalamudMcp.Log.Push` の `IDalamudPluginInterface.GetIpcProvider` 登録
4. `get_log` / `get_events` / `get_log_sources` ツール
5. AutoTreasure 側に置く送信ラッパのサンプルを `docs/TOOLS.md` に載せる（本体の改造は別作業）

### Phase 3 — 拡張情報と resources
`SnapshotService`、`get_nearby_objects`、`get_duty_state`、`get_inventory`（オプトイン）、
`resources/list` + `resources/read`。

### Phase 4 — 設定 UI と運用
ポート / 自動起動 / トークン / ツールごとの公開トグル / 直近リクエストログ表示。
ImGui へのバインドは「ローカル変数に写して `true` のときだけ書き戻して `Save()`」の形（AutoTreasure と同じ）。

### Phase 5 — ドキュメントと配布
`README.md`（機能・実装状況表・クライアント設定例）、`CLAUDE.md`（この計画の要約と規約）、
`docs/TOOLS.md`（ツール仕様）、`docs/UPSTREAM.md`（MCP 仕様リビジョンと Dalamud SDK の同期時点）、
`bin/Release/DalamudMcp/latest.zip` とサードパーティリポジトリ用 JSON。

## 5. リスク・未確定事項

| リスク | 対応 |
|--------|------|
| `HttpListener` の URL 予約（非管理者権限での bind 失敗） | Splatoon が `http://127.0.0.1:<port>/` で運用できている前提。失敗時は `TcpListener` + 最小 HTTP 実装にフォールバックできるよう、トランスポート層を差し替え可能にしておく |
| Framework スレッド待ちでのデッドロック / ゲーム側のスタッタ | 全アクセスにタイムアウト。重い取得はスナップショット化。同時リクエスト数を制限 |
| MCP 仕様の更新（`_meta`、ステートレス化、拡張） | `docs/UPSTREAM.md` に参照リビジョンを記録。`protocolVersion` は定数 1 箇所に集約 |
| ローカルの他プロセスからキャラ情報が読める | localhost 固定、`Origin` 検証、トークン、既定は読み取り専用 |
| Dalamud のパッチで API が変わる | 推測でメンバー名を書かず `Dalamud.xml` / メタデータから確認する運用を CLAUDE.md に明記 |

## 6. 参照

- MCP 仕様 2026-07-28: https://modelcontextprotocol.io/specification/2026-07-28
- 先行実装（プラグイン内 HTTP サーバ）: `D:\git\Splatoon\Splatoon\Modules\HTTPServer.cs`
- 構成・規約の参考: `D:\git\AutoTreasure\CLAUDE.md`
