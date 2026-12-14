# AI 使用量モニター (AiUsageMonitor)

**Claude Code**、**Google Antigravity（Gemini 群 / Claude・GPT 群）**、**OpenAI Codex** の **5時間枠**・**7日間（週次）枠** の使用制限量を Windows 11 タスクバーに常時表示し、クリックでモダンな日本語ポップアップを開く軽量ネイティブアプリです。

## 主な特徴

- **4プロバイダー独立対応 & 個別表示切替**
  - **Claude Code**
  - **Antigravity（Gemini 群）**
  - **Antigravity（Claude / GPT 群）**
  - **Codex (OpenAI)**
  - 設定画面のトグルから、タスクバーおよびポップアップに表示する項目を個別に ON/OFF できます。
- **タスクバー常時表示の2重リングウィジェット**
  - 外周リング：**5時間枠** ／ 内周リング：**7日間（週次）枠** を高DPI対応ベクター描画
  - 各リングに経過時間に応じた白いペース目盛りを表示
  - 右横に上下2段で `%` を表示（フルスクリーンアプリ起動時は自動非表示）
- **Windows 11 Fluent ダークガラス UI（日本語 / 英語 バイリンガル対応）**
  - タスクバーのリングをクリックすると、Windows 11 ネイティブ Acrylic 半透明ガラスのポップアップが直上に表示
  - 設定画面から **自動（OS言語連動） / 日本語 / English** を再起動なしで即時切替可能
  - ペース判定バッジ（`余裕あり` / `ペース良好` / `やや高め` / `ハイペース` / `上限間近`）
  - 経過時間マーカー付きプログレスバー、リセット残り時間、上限到達予測、Claude Code の週間内訳を表示
- **GitHub Releases 自動更新機能**
  - 起動時および定期的（6時間ごと）に GitHub Releases の最新版を自動チェック（認証不要・Public リポジトリ対応）
  - 新バージョンがある場合はポップアップ上部に通知バナーを表示し、ワンクリックでダウンロード・自動置換・再起動が可能
- **プライバシー重視・ローカル完結**
  - 外部の第三者サーバーへデータや認証情報を送信しません
  - お使いのPCにローカル保存されている Claude Code / Codex の認証情報と Antigravity CLI (`agy`) を直接参照します

## 動作環境

- Windows 10 / Windows 11 (x64)
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/ja-jp/download/dotnet/8.0)（単一ファイル版 `AiUsageMonitor.exe` 利用時）
- 各プロバイダーのデータ取得要件：
  - **Claude Code**：`claude` CLI でログイン済み（`~/.claude/.credentials.json`）
  - **Antigravity（Gemini 群 / Claude・GPT 群）**：公式 CLI（`agy`）をインストール＆ログイン済み（`%LOCALAPPDATA%\agy\bin\agy.exe` を自動検出）
  - **Codex**：Codex CLI で ChatGPT アカウントにログイン済み（`~/.codex/auth.json` または `%CODEX_HOME%\auth.json`）

## インストール・使い方

1. [Releases](https://github.com/kitsunejai/AiUsageMonitor/releases/latest) から最新の `AiUsageMonitor.exe` をダウンロードし、任意のフォルダに配置して起動します。
2. タスクバー右側に2重リングと `%` が表示されます。
3. リングをクリックすると詳細ポップアップが開きます。
4. ポップアップ右下の歯車アイコン（設定）から以下をカスタマイズできます：
   - 自動更新の間隔（2分 / 3分 / 5分 / 10分）
   - タスクバー水平位置の微調整スライダー
   - 各プロバイダーの表示 ON/OFF
   - フルスクリーン時の自動非表示
   - Windows 起動時の自動起動
   - アップデートの自動確認・手動チェック

## ソースからのビルド

```powershell
# 単一実行ファイル（.NET 8 Desktop Runtime 依存・軽量版）
dotnet publish AiUsageMonitor.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

## ライセンス

[MIT License](LICENSE)
