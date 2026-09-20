# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## プロジェクト概要

DalamudMcp は FFXIV のクライアント状態・プラグインログ・UI の中身を MCP サーバとして公開する
Dalamud プラグイン。**目的は自作プラグイン（`../AutoTreasure` など）のデバッグ支援**で、
状態取得・ログ取得・アドオン内部の 3 経路を持つ。

既定は読み取り専用。書き込みは `unsafe_fire_callback` の 1 つだけで、
`Configuration.AllowMutatingTools` を有効にしたときしか公開されない。

実装状況の表は `README.md`、計画は `docs/PLAN.md`、ツール仕様は `docs/TOOLS.md`。

## ビルド

```bash
dotnet build -c Release     # → DalamudMcp/bin/Release/DalamudMcp/latest.zip
```

- Dalamud API 15 / Dalamud.NET.Sdk 15.0.0 / .NET 10 / ECommons 3.2.1.18
- **ビルドは 0 エラー 0 警告**。警告を増やさないこと
- テストプロジェクトは無い

### 実機での検証ができる

Dev Plugin として登録してあれば、**Release ビルドをし直すと Dalamud が自動リロードする**。
その後 `curl` で直接叩いて確認できる。推測で「動くはず」と書かずに、必ず叩いて確かめること。

```bash
curl -s -X POST http://127.0.0.1:47800/mcp -H "Content-Type: application/json" \
  -d '{"jsonrpc":"2.0","id":1,"method":"tools/list"}'

curl -s -X POST http://127.0.0.1:47800/mcp -H "Content-Type: application/json" \
  -d '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"get_client_state","arguments":{}}}'
```

ゲームが起動していない / プラグインが落ちている場合は接続できないので、
`%APPDATA%\XIVLauncher\dalamud.log` の `[DalamudMcp]` 行を見る。

## アーキテクチャ

```
MCP クライアント
  │ POST http://127.0.0.1:47800/mcp （Streamable HTTP / JSON-RPC 2.0）
  ▼
HttpListenerTransport   受信専用スレッド 1 本 + リクエストごとに ThreadPool
  ▼
McpEndpoint             HTTP 検証（Origin/認証/メソッド）→ era 判定 → ディスパッチ
  ▼
ToolRegistry            ツール定義と inputSchema
  ▼
GameStateAccess         ★フレームスレッドへのマーシャリング（タイムアウト付き）
  ▼
StateSnapshots          ゲーム状態の読み取り（フレームスレッド上で動く）
```

ログ経路はゲームスレッドを通らない別系統。

```
Logs/DalamudLogTail     dalamud.log の末尾読み（FileShare.ReadWrite）
Logs/EventBuffer        IPC で push された構造化イベントのリングバッファ
Logs/LogIpc             DalamudMcp.Log.Push / DalamudMcp.Log.IsAvailable の提供
```

| ファイル | 役割 |
|---------|------|
| `DalamudMcp.cs` | エントリポイント。`P` / `C` シングルトン、`/dmcp` コマンド |
| `Configuration.cs` | 設定。ポート・トークン・公開範囲・strict 検証 |
| `Log.cs` | **自身の**ログ（`Svc.Log` + UI 表示用リングバッファ） |
| `Mcp/McpProtocol.cs` | プロトコル定数。バージョンを足すときはここだけ |
| `Mcp/JsonRpc.cs` | メッセージ組み立てとエラーコード、出力用 `JsonSerializerOptions` |
| `Mcp/McpEndpoint.cs` | 検証とディスパッチ。プロトコルの判断はすべてここ |
| `Mcp/HttpListenerTransport.cs` | HTTP。差し替え可能なように閉じてある |
| `Mcp/Tools/*.cs` | ツール登録。1 領域 = 1 ファイル |
| `Game/GameStateAccess.cs` | フレームスレッドへの唯一の窓口 |
| `Game/Providers/StateSnapshots.cs` | 状態の読み取り本体（Dalamud の managed API） |
| `Game/Providers/ObjectSnapshots.cs` | 周辺オブジェクトの走査 |
| `Game/Providers/InventorySnapshots.cs` | 所持品（FFXIVClientStructs） |
| `Game/Providers/ClientStructSnapshots.cs` | 天候・ET・マップフラグ・アドオン一覧（FFXIVClientStructs） |
| `Logs/*.cs` | ログ経路 |

## 実装上の約束

### ゲームスレッド

**HTTP はワーカースレッドで動く。そこからゲーム構造体を読んではいけない。**
読み取りは必ず `GameStateAccess.ReadAsync(...)` を通す。`StateSnapshots` のメソッドは
すべて「フレームスレッド上で呼ばれる」前提で書かれている。

`GameStateAccess` は必ずタイムアウトを付ける（既定 2 秒）。ログイン画面やロード中は
Framework が回らないので、付けないとリクエストが永久に返らない。
タイムアウトはプロトコルエラーにせず、`isError: true` のツール結果として返す
（「ゲームが tick していない」こと自体が知りたい情報なので）。

### ツールは失敗させない

未ログイン・エリア移動中・パーティ未編成は例外ではなく、
`available: false` + `unavailableReason` や `inParty: false` として返す。
デバッグ用途では「取れなかった理由」が答えそのものになる。

### 名前空間の衝突

- `DalamudMcp.Log`（クラス）があるので、ログ経路の名前空間は `DalamudMcp.Logs`。
  `Log` という名前空間を作らないこと
- `global.cs` に `FFXIVClientStructs.FFXIV.Client.Game` は**入れていない**。
  `ObjectKind` / `InventoryManager` などが Dalamud 側と衝突するため。
  FFXIVClientStructs を使うときはファイル単位で using し、
  衝突する型はエイリアスで固定する（`using LuminaItem = Lumina.Excel.Sheets.Item;` など）

### FFXIVClientStructs

Dalamud の managed API で取れないものだけここから読む（所持品・天候・ET・マップフラグ・アドオン一覧）。
**ゲームのパッチで最も壊れやすい。** フィールド名の変更はビルドが落ちるので気づけるが、
オフセットの変更は落ちずに値だけ嘘になる。パッチ後は実機で値を確認すること。
読んでいるメンバの一覧と確認手順は `docs/UPSTREAM.md` の「FFXIVClientStructs への依存」。

ポインタを触る文だけを `unsafe { }` で囲む（型全体を unsafe にしない）。
`Instance()` の null を必ず見て、取れなければ `available: false` を返す
（1 つ壊れても他のツールを巻き込まないため）。

### 設定と ImGui

`Configuration` のメンバはプロパティなので `ref` で渡せない。
ローカル変数に写して、戻り値が true のときだけ書き戻して `Save()` する。

### JSON

出力は `JsonRpc.Output` / `JsonRpc.Readable` を使う。既定のエンコーダは非 ASCII を
`\uXXXX` に落とすので、日本語のゾーン名やキャラ名が読めなくなる。

`JsonNode` を 2 箇所の親に入れると例外になる。使い回すときは `DeepClone()`。

## プロトコルを触るときの注意

MCP 2026-07-28 は**ステートレス**で、`initialize` ハンドシェイクが存在しない。
バージョンと capabilities は毎リクエストの `params._meta` に載る。
旧クライアントは `initialize` を使うため、このサーバは**両方に応答する dual-era サーバ**。
era はリクエスト単位で判定する（`McpEndpoint.IsModernRequest`）。

modern で要求される挙動:

- `resultType: "complete"` を結果に含める
- `_meta.io.modelcontextprotocol/serverInfo` を付ける
- ヘッダ（`MCP-Protocol-Version` / `Mcp-Method` / `Mcp-Name`）と本文の一致検証
- 未知メソッドは HTTP 404 + `-32601`、未対応バージョンは 400 + `-32022`
- GET / DELETE は 405、`Mcp-Session-Id` と `Last-Event-ID` は無視
- `server/discover` の実装が MUST
- **キャッシュヒントが MUST**。`server/discover` / `tools/list` / `resources/list` /
  `resources/read` の結果に `ttlMs`(整数 >= 0) と `cacheScope`("public" | "private") を付ける。
  実際、これが無いと Claude Code は `Invalid result for tools/list` で接続を落とす
  （`McpEndpoint.Ok` の `cacheTtlMs` 引数で付けている）

**仕様の記述を推測で埋めないこと。** リビジョン番号・ヘッダ名・エラーコードの確認先と、
意図的に緩めている箇所の一覧は `docs/UPSTREAM.md` にある。

## 作業するときの注意

- ゲームを操作するツールは `unsafe_fire_callback` の 1 つだけ。増やす場合も必ず
  `ToolKind.Mutating` で登録し、`Configuration.AllowMutatingTools` の下に隠し、
  名前を `unsafe_*` にし、実装は `Game/Actions/` に置き、実行のたびに警告ログを残す。
  読み取りの実装（`Game/Providers/`）に書き込みを混ぜない
- `dalamud.log` は 15 MB を超える。全文を読むコードを書かない（末尾だけ読む）
- コメントは日本語。既存のスタイルに合わせる
- API 名を推測しない。`docs/UPSTREAM.md` の調べ方に従って配布物から引く

## 設定 UI

`Windows/ConfigWindow.cs` の 5 タブ。**UI はゲーム内でしか確認できない**ので、
変更したら「未検証」と明示すること。

- ツールの個別無効化は `Configuration.DisabledTools`。判定は `ToolRegistry.IsEnabled`
  （書き込み系の封印と個別トグルの両方を見る）。`tools/list` と `tools/call` の両方に効く
- リクエストの記録は `Mcp/RequestLog.cs`。`McpEndpoint.HandleAsync` が
  `HandleCoreAsync` を包んで時間とステータスを残す。**MCP 越しには公開していない**
  （ゲーム内から接続状況を見るためのもの）

## アドオン（UI）を触るとき

`Game/Providers/AddonSnapshots.cs`（読み）と `Game/Actions/AddonActions.cs`（書き）。

ツリーの歩き方は **`ChildNode` から入って `PrevSiblingNode` でたどる**。
コンポーネントノード（`(ushort)Type >= 1000`）の中身は親のツリーに出てこないので
`Component->UldManager.RootNode` へ降りる。**平坦な `UldManager.NodeList` だけを見ると
テキストの大半を取りこぼす**（実際に踏んだ）。

ノード数が多いので、深さと件数の上限を必ず効かせる（`find_addon_text` は
1 アドオン 600 ノード・深さ 12 で打ち切っている）。

詳細は `docs/UPSTREAM.md` の「AtkNode まわり」。
