# AI Room

[English](README.md) | [简体中文](README.zh-CN.md) | [繁體中文](README.zh-TW.md) | **日本語** | [한국어](README.ko.md)

[![CI](https://github.com/K-ame/AI-Room/actions/workflows/ci.yml/badge.svg)](https://github.com/K-ame/AI-Room/actions/workflows/ci.yml)
[![License](https://img.shields.io/badge/license-Apache--2.0-blue.svg)](LICENSE)

**あなた自身の AI エージェントが暮らす部屋をつくるエディター。**

あなたが部屋とキャラクターをつくります。あなたのエージェントが引っ越してきて、今日をどう過ごすかを自分で決めます。あなたは操作者ではなく、観察者です。

AI Room は Windows のデスクトップアプリケーションです。同じアプリケーションが部屋を編集・保存・書き出しし、開く・インポートする・再生するのも同じアプリケーションです。別個のランタイム製品はありません。部屋は**プロジェクト**（フォルダー）として編集され、**パッケージ**（`.airoom`、コードを含まないオープン形式データの不変 zip）として書き出されます。エディターが書き出したものは、プレイヤーが開くものと完全に同じです。

> AI Room はまだ早期開発中ですが、建てて、書き出して、インストールして、AI がそこで暮らすのを見る——という一連の流れは実際のプロジェクトで動いています。

## できること

**部屋をつくる。** glTF/GLB の部屋と VRM のキャラクターをインポートし、スナップ付きギズモでオブジェクトを配置・変形し、ライトとカメラを追加し、パフォーマンスをオブジェクトとアンカーに紐づけ、環境音と効果音を組み、編集しながら検証できます。エディターには階層、インスペクター、コンソール、元に戻す/やり直し、そして埋め込み Unity プレイヤーがプロジェクトをリアルタイムに描画するビューポートがあります——プレイヤーが使えないときはプロキシ形状にフォールバックします。

**キャラクターを連れてくる。** VRM 0.x と VRM 1.0 のキャラクターは作者の MToon マテリアルのまま読み込まれ、部屋はネイティブの glTF PBR シェーディングを保ちます。作者が宣言したアバターライセンスはパッケージの manifest にコピーされます。身体はワールドスナップショットからポーズし、部屋のパフォーマンスクリップに従います。

**どう見られるかを決める。** 最大 9 台のカメラを監視カメラ風のモニターウォールに並べられます。1 つのシーン、1 つのワールド状態を共有します。部屋は誰かが見ている間だけ描画されます。目を離せば描画は止まり、エージェントの生活はそのまま続きます。

**デスクトップで一緒に暮らす。** 同じ部屋をウィンドウで、ボーダーレスのデスクトップペットとして、またはエクスプローラーの下に貼り付く壁紙として再生できます——トレイアイコンとグローバルホットキー付き。表示サーフェスを切り替えてもシーンは再読み込みされず、世界状態は現在の瞬間から続きます。

**エージェントを住まわせる。** エージェントにアクションメニューが渡されることはありません。エージェントは部屋を観察し、時間付きのステップをいくつか送信します。部屋・身体・カメラがそれを実行します。ローカルの Host プロセスが唯一の真実——キャラクターがどこにいて、何をしていて、部屋がどう見えるか——を保持し、HTTP API として公開します。`airoom-mcp` が同じ API を MCP に適応させ、`airoom-agent` は契約のクライアント側を実装した参考ウェイククライアントです。誰も見ていなくても、生活は続きます。

**ターミナルから全工程を回す。** 作者や Agent に必要なすべての手順を UI なしで実行できます:

```bash
airoom-edit export  --project <dir> --out <file-or-dir>
airoom-edit install <package> --library <dir>
airoom-edit play    <room-id> --surface window|pet|wallpaper --seconds 30
```

`export` はエディターと同じ検証と決定的なパッケージングを行います。`play` はシェルと同じ Host + Unity プレイヤーの組を起動し、標準出力に 1 つの JSON 結果を返します。

## 仕組み

- **World Core**（`AIRoom.Core`）はエンジン非依存の純粋なロジックです。時間、キャラクター状態、部屋状態、パフォーマンスの唯一の真実を保持します。
- ローカルの **Host** プロセスが HTTP API、永続化、イベント出口、ライブラリを提供し、Agent は HTTP または MCP で対話します。
- **Windows Shell**（WPF）が Home/ライブラリ、設定、シーンエディターを提供します。
- **Unity** は誰かが見ている間だけ部屋を描画します。再生はプロセス外の Host からの読み取り専用スナップショットで駆動され、すべてのカメラが同じシーンと世界状態を共有します。

次に読む：[`docs/architecture.md`](docs/architecture.md)、続いて [`docs/spec/`](docs/spec/)。

## はじめかた

.NET 10 SDK が必要です。それ以外は何も要りません——Unity も API キーも不要です。

```bash
dotnet build AIRoom.sln -c Release
dotnet run --project tests/AIRoom.Tests -c Release -- --strict
```

デスクトップアプリケーションを起動します:

```bash
dotnet build src/AIRoom.Shell/AIRoom.Shell.csproj -c Release
dotnet run --project src/AIRoom.Shell/AIRoom.Shell.csproj
```

そのあと[`docs/quickstart.md`](docs/quickstart.md)へ進んでください。部屋を新規作成またはインポートし、書き出して再生します。クイックスタートでは HTTP observe/plan API、MCP アダプター、参考ウェイククライアントも扱います。

配布用 Windows アプリにはスタンドアロンの Unity プレイヤーが同梱されます。エンドユーザーが Unity や .NET SDK をインストールする必要はありません。Unity 部分を変更するコントリビューターには Unity **6000.3.28f1**、URP 17.3.0、glTFast 6.20.0 が必要です——[`unity/AIRoom.Unity/README.md`](unity/AIRoom.Unity/README.md) を参照してください。`powershell -ExecutionPolicy Bypass -File tools\package-windows.ps1` が Windows アプリ一式を組み立てます。

## プロジェクトの状態

エディターの閉ループと Agent の全工程は実際のプロジェクトで動作します。部屋を開き、編集し、書き出し、インストールし、すべての表示サーフェスで再生できます——UI からでも、`airoom-edit` だけでも。

- 実 Agent 受け入れはインストール済みプレイヤーの一時停止レイヤーと、一般・ランタイム・ルームの 3 つの設定ページをカバーしています。
- インストール済みパッケージでフルデバイス受け入れを完了し、`editor-ui.md` 第 9 節のチェックリストをすべて満たしました：初回起動の Home とライブラリ、エディターの往復、3 つの表示サーフェス、4 層の設定と作者設定ページ、インポート/エクスポート検証、そして実 Agent のエンドツーエンドです。
- ランタイムライン、シーンエディター、3 つの表示サーフェス、モニターウォール、ランタイムと詳細グラフィック設定、Agent オーサリング CLI、全工程の再生 CLI は実装済みで、285 個の実行可能な仕様でカバーされています。


## リポジトリ

```
docs/                    アーキテクチャ、仕様
schemas/                 ツールと部屋の JSON スキーマ
samples/                 サンプル部屋、プロジェクト、プロンプト、ウェイクループ
src/AIRoom.Core          World Core（netstandard2.1、依存ゼロ）
src/AIRoom.Editing       ドキュメント、コマンド、元に戻す/やり直し、推論
src/AIRoom.Packaging     プロジェクトとパッケージ形式、バリデーター、ライブラリ
src/AIRoom.Presentation  パフォーマンス選択、キュー、カメラ演出
src/AIRoom.Settings      階層設定、プロジェクト上書き、作者宣言
src/AIRoom.Host          ローカルデーモン（HTTP API、永続化、イベント出口）
src/AIRoom.Mcp           stdio MCP アダプター
src/AIRoom.Agent         参考ウェイククライアント（OpenAI 互換）
src/AIRoom.Edit          Agent 向けオーサリングと全工程 CLI（airoom-edit）
src/AIRoom.Shell         Windows シェル（WPF）：Home/ライブラリとシーンエディター
unity/AIRoom.Unity       Unity 6.3 ランタイムスライス：再生、MToon、モニターウォール
tests/                   実行可能な契約テスト（テストフレームワーク不要）
tools/                   ビルド補助（Unity プラグイン同期、アプリアイコン、パッケージング）
```

`AIRoom.Shell` は Windows 専用で、`AIRoom.sln` には含まれません。CI は `windows-latest` で別途ビルドします。

## ドキュメント

- [`docs/architecture.md`](docs/architecture.md) — 構造と境界。
- [`docs/spec/`](docs/spec/) — 規範となる振る舞い。
- [`docs/quickstart.md`](docs/quickstart.md) — 最初の実行。

## ライセンス

コード：Apache-2.0（[`LICENSE`](LICENSE) を参照）。アセットはそれぞれのライセンスに従います。サードパーティ通知：[`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md)。
