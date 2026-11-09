# AI Room

[English](README.md) | [简体中文](README.zh-CN.md) | **繁體中文** | [日本語](README.ja.md) | [한국어](README.ko.md)

[![CI](https://github.com/K-ame/AI-Room/actions/workflows/ci.yml/badge.svg)](https://github.com/K-ame/AI-Room/actions/workflows/ci.yml)
[![License](https://img.shields.io/badge/license-Apache--2.0-blue.svg)](LICENSE)

**一個讓 AI 角色居住的房間編輯器。**

你建房間、捏角色，AI 自己搬進來，決定今天做什麼。你是看客，不是操作員。

AI Room 是一個 Windows 桌面應用。同一個應用編輯、儲存、匯出房間，也開啟、匯入、播放它們——沒有單獨的執行時產品。房間以**專案**（一個資料夾）的形式編輯，匯出為**包**（`.airoom`，一個不含程式碼、格式開放的不可變 zip）。編輯器匯出的東西，就是播放器開啟的東西。

> AI Room 仍在早期開發中，但完整閉環已經在真實專案上跑通：建一個房間，匯出、安裝，然後看著 AI 在裡面生活。

## 你能做什麼

**建一個房間。** 匯入 glTF/GLB 房間與 VRM 角色，用帶吸附的手柄擺放和變換物件，新增燈光與機位，把表演繫結到物件與錨點，編排環境音與音效，邊編輯邊校驗。編輯器提供層級、檢查器、控制檯、撤銷/重做，以及一個由內嵌 Unity 播放器實時渲染專案的視口——播放器不可用時回退為代理幾何體。

**帶一個角色進來。** VRM 0.x 與 VRM 1.0 角色連同作者做的 MToon 材質一起載入；房間保持原生 glTF PBR 著色。作者宣告的角色許可會寫進包的清單。身體從世界快照擺姿勢，並跟隨房間的表演 clip。

**決定怎麼被觀看。** 最多九路機位可以鋪成監視牆，共享一份場景與一份世界狀態。只有有人觀看時房間才渲染；移開視線，渲染就停，而 AI 的世界照常繼續。

**讓它住在桌面上。** 同一個房間可以在視窗裡播放，變成無邊框桌寵，或掛到資源管理器之下的桌面桌布——有托盤圖示與全域快捷鍵。切換呈現面不會過載場景，世界狀態從當前時刻繼續。

**讓你的 AI 搬進來。** AI 面前沒有動作選單。它觀察房間，提交幾個帶時間段的步驟；房間、身體和機位負責執行。本地的 Host 行程掌握唯一的真相——角色在哪、在做什麼、房間是什麼樣——並透過 HTTP API 對外提供。`airoom-mcp` 把同一套 API 適配為 MCP，`airoom-agent` 是實現客戶端一側契約的參考喚醒客戶端。沒人觀看時，生活照常繼續。

**在終端裡跑完整條流水線。** 作者或 Agent 需要的每一步都不需要點 UI：

```bash
airoom-edit export  --project <dir> --out <file-or-dir>
airoom-edit install <package> --library <dir>
airoom-edit play    <room-id> --surface window|pet|wallpaper --seconds 30
```

`export` 執行與編輯器相同的校驗與確定性打包。`play` 啟動與外殼相同的 Host + Unity 播放器組合，並在標準輸出上返回一個 JSON 結果。

## 工作原理

- **世界核心**（`AIRoom.Core`）是沒有引擎依賴的純邏輯：時間、角色狀態、房間狀態與表演的唯一真相。
- 本地 **Host** 行程提供 HTTP API、持久化、事件出口與庫；Agent 透過 HTTP 或 MCP 與它對話。
- **Windows 外殼**（WPF）提供 Home/庫、設定與場景編輯器。
- **Unity** 只在有人觀看時渲染房間。播放由行程外 Host 的只讀快照驅動，所有機位共享同一份場景與世界狀態。

接著讀：[`docs/architecture.md`](docs/architecture.md)，然後 [`docs/spec/`](docs/spec/)。

## 開始使用

需要 .NET 10 SDK，不需要別的東西——不用裝 Unity，也不用 API key。

```bash
dotnet build AIRoom.sln -c Release
dotnet run --project tests/AIRoom.Tests -c Release -- --strict
```

執行桌面應用：

```bash
dotnet build src/AIRoom.Shell/AIRoom.Shell.csproj -c Release
dotnet run --project src/AIRoom.Shell/AIRoom.Shell.csproj
```

然後跟著[`docs/quickstart.md`](docs/quickstart.md)走：新建或匯入一個房間，匯出並播放。快速上手也覆蓋 HTTP observe/plan API、MCP 配接器與參考喚醒客戶端。

分發的 Windows 應用自帶獨立 Unity 播放器；終端使用者不需要安裝 Unity 或 .NET SDK。要改 Unity 部分的貢獻者需要 Unity **6000.3.28f1**、URP 17.3.0 與 glTFast 6.20.0——見 [`unity/AIRoom.Unity/README.md`](unity/AIRoom.Unity/README.md)。`powershell -ExecutionPolicy Bypass -File tools\package-windows.ps1` 組裝完整的 Windows 應用。

## 專案狀態

編輯器的完整閉環與 Agent 全鏈路已經在真實專案上工作：開啟房間、編輯、匯出、安裝，並在每一種呈現面上播放——既能用 UI，也能只用 `airoom-edit`。

- 真實 Agent 驗收已覆蓋安裝後的播放器：暫停層與通用、執行時、房間三個設定頁。
- 安裝後的整機包已完成一次整機驗收，`editor-ui.md` 第 9 節清單全部勾選：首次執行的 Home 與本地庫、編輯器往返、三種呈現面、四層設定與作者設定頁、匯入/匯出校驗，以及真實 Agent 端到端。
- 執行時線、場景編輯器、三種呈現面、監控牆、執行時與高階圖形設定、Agent 創作 CLI 與全鏈路播放 CLI 均已實現，並由 285 項可執行規格覆蓋。


## 倉庫結構

```
docs/                    架構、規範
schemas/                 工具與房間 JSON schema
samples/                 示例房間、專案、提示詞與喚醒迴圈
src/AIRoom.Core          世界核心（netstandard2.1，零依賴）
src/AIRoom.Editing       文件、命令、撤銷/重做、推斷
src/AIRoom.Packaging     專案與包格式、校驗器、庫
src/AIRoom.Presentation  表演選擇、cue、鏡頭導演
src/AIRoom.Settings      分層設定、專案覆蓋、作者宣告
src/AIRoom.Host          本地守護行程（HTTP API、持久化、事件出口）
src/AIRoom.Mcp           stdio MCP 配接器
src/AIRoom.Agent         參考喚醒客戶端（OpenAI 相容）
src/AIRoom.Edit          面向 Agent 的創作與全鏈路 CLI（airoom-edit）
src/AIRoom.Shell         Windows 外殼（WPF）：Home/庫與場景編輯器
unity/AIRoom.Unity       Unity 6.3 執行時切片：播放、MToon、監控牆
tests/                   可執行契約測試（不需要測試框架）
tools/                   建置輔助（Unity 外掛同步、應用圖示、打包）
```

`AIRoom.Shell` 只支援 Windows，不在 `AIRoom.sln` 中；CI 在 `windows-latest` 上單獨建置它。

## 文件

- [`docs/architecture.md`](docs/architecture.md) — 結構與邊界。
- [`docs/spec/`](docs/spec/) — 規範行為。
- [`docs/quickstart.md`](docs/quickstart.md) — 第一次執行。

## 許可

程式碼：Apache-2.0（見 [`LICENSE`](LICENSE)）。資產各自攜帶許可。第三方宣告：[`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md)。
