# DalamudMcp

FFXIV のクライアント状態とプラグインログを、MCP (Model Context Protocol) サーバとして
外部の AI クライアントへ公開する Dalamud プラグイン。

## 何のために作ったか

自作プラグイン（AutoTreasure など）が想定外の挙動をしたときのデバッグ経路。
実機を見ながら人間が報告する代わりに、AI が直接クライアントを覗けるようにする。

1. **状態取得** — 今どうなっているか。未ログイン / エリア移動中 / ターゲット無し /
   パーティ未編成のどれで止まっているのかを切り分けられる
2. **ログ取得** — 何が起きたか。`dalamud.log` の tail（対象プラグインを改造せず全プラグイン分）と、
   IPC で push してもらう構造化イベントの 2 通り

3. **アドオン（UI）の内部** — ノードツリー・テキスト・`AtkValue`。`AtkNode` を触る実装を書く前に、
   ノードインデックスを推測せず実物を確かめられる

既定では**読み取り専用**。ゲームを操作するツール（`unsafe_fire_callback`）は 1 つだけあり、
設定の `AllowMutatingTools` を有効にしたときしか `tools/list` に出ない。

## 使い方

```bash
claude mcp add --transport http ffxiv http://127.0.0.1:47800/mcp
```

ゲーム内では `/dmcp` でウィンドウ、`/dmcp status` で状態表示。
サーバは既定でプラグイン読み込み時に自動起動する。

| コマンド | 動作 |
|---------|------|
| `/dmcp` | ウィンドウの開閉 |
| `/dmcp start` / `stop` / `restart` | サーバの操作（ポート変更後は restart） |
| `/dmcp status` | 状態をログに出す |
| `/dmcp testevent` | IPC にテストイベントを流す（`get_events` の確認用） |

ウィンドウは 5 タブ。**サーバ**（状態・起動停止・ポート・トークン生成・クライアント設定のコピー）、
**ツール**（ツールごとの公開トグル、インベントリ公開の切替）、**ログ経路**（tail 設定と IPC の受信状況）、
**リクエスト**（直近 200 件のメソッド・ステータス・所要時間）、**自身のログ**。

ツールの一覧と引数、IPC の送信例は [docs/TOOLS.md](docs/TOOLS.md)。

## 実装状況

| Phase | 内容 | 状態 |
|-------|------|------|
| 0 | 足場（プラグイン・設定・UI・コマンド） | 完了・実機確認済み |
| 1 | MCP トランスポート（Streamable HTTP / JSON-RPC / dual-era） | 完了・実機確認済み |
| 2 | 状態取得ツール 4 種 + `ping_game` | 完了・実機確認済み |
| 2b | ログ経路（tail / IPC push / ソース一覧） | 完了・実機確認済み（IPC の送受信も `/dmcp testevent` で確認） |
| 3 | `get_nearby_objects` / `get_inventory` / resources | 完了・実機確認済み |
| 3b | FFXIVClientStructs 経由（`get_environment` / `get_map_flag` / `get_ui_state`） | 完了・実機確認済み |
| 3c | アドオン内部（`get_addon` / `get_addon_values` / `find_addon_text`） | 完了・実機確認済み |
| 3c | 書き込み系 `unsafe_fire_callback` | 実装済み・封印動作は確認。**実際に撃つ動作は未検証**（`AllowMutatingTools` を有効にして要確認） |
| 4 | 設定 UI（ツール個別トグル・リクエストログ・トークン生成・設定コピー） | 完了。**UI の見た目と操作は未確認**（ゲーム内でしか触れない） |
| 5 | 配布（サードパーティリポジトリ用 JSON） | 未着手 |

## セキュリティ

ローカルの任意プロセスからキャラクター情報が読めてしまう点に注意。

- bind は `127.0.0.1` のみ
- `Origin` ヘッダが localhost 由来でなければ 403（DNS リバインディング対策）
- 設定でトークンを入れると `Authorization: Bearer <token>` を要求する
- インベントリ内容の公開は既定で無効（`ExposeInventory`）
- 書き込み系ツールは既定で無効（`AllowMutatingTools`）。有効にすると `unsafe_fire_callback` が
  公開され、**UI 操作をプログラムから撃てるようになる**。撃った内容は毎回警告ログに残る

## ビルド

```bash
dotnet restore
dotnet build                # Debug
dotnet build -c Release     # Release → DalamudMcp/bin/Release/DalamudMcp/latest.zip
```

- Dalamud API 15 / Dalamud.NET.Sdk 15.0.0 / .NET 10 / ECommons 3.2.1.18
- Dalamud のアセンブリは `%APPDATA%\XIVLauncher\addon\Hooks\dev\` から参照される
- テストプロジェクトは無い。検証はビルドと、実機に読み込ませて `curl` で叩くこと
- **ビルドは 0 エラー 0 警告**。警告を増やさないこと

Dev Plugin Locations には `DalamudMcp/bin/Release/DalamudMcp.dll` を登録する。

## プロトコル

MCP リビジョン **2026-07-28** と、`initialize` を使う旧リビジョン
（2025-11-25 / 2025-06-18 / 2025-03-26）の両方に応答する dual-era サーバ。
仕様との差分は [docs/UPSTREAM.md](docs/UPSTREAM.md) を参照。
