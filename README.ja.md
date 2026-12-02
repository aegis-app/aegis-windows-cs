# 🛡️ AEGIS Windows版 (C# クライアント)

[README (日本語・主文書)](README.md)

| 項目 | 内容 |
|---|---|
| バージョン | 1.0.0 |
| 状態 | 再実装 (旧 aegis-windows-cs v1.9.1 の機能を全て再現し、統一開発フローへ移行) |
| 稼働先 | Windows (ユーザー PC) |
| 実装 | C# / .NET 8 / WinForms (`net8.0-windows`)、外部依存なし (標準ライブラリのみ) |

地震・津波・緊急地震速報 (EEW)・気象警報・台風・天気・レーダーを
1つのウィンドウに集約する Windows デスクトップクライアントです。
本書は README.md (日本語が主文書) の日本語版ミラーです。内容は
README.md と同一で、更新は README.md を正として両方に反映します。

## 📥 ビルド

- 必要環境: .NET SDK 8
- 一括ビルド (テスト → 単一ファイル exe): `build.bat` (Windows) / `./build.sh` (Linux クロスビルド)
- 成果物: `out/AEGIS.exe` (自己完結・圧縮つき単一ファイル、約69MB)

## 🖥️ 画面構成

- **ブリーフィング**: 「📌 現在のまとめ」カード + 地点別天気カード +
  時間別・週間予報の表
- **地震**: 最新地震の大型カード + 一覧 (30秒自動更新)
- **レーダー**: 気象庁ナウキャスト (主) / RainViewer (代替) +
  地理院タイル、5分自動更新
- **ニュース**: NHK RSS、災害関連を優先表示
- **設定**: 取得方式 (直接/サーバー)、地点追加、接続診断、
  EEW デモ表示、トレイ・通知、A.A.S 連携

EEW 発表時はカウントダウン付きのピン留めカードが全タブ共通で
最上部に出ます (1秒更新)。

## 📡 データソース

- 地震・津波・EEW・気象警報・台風: **A.A.S (Aegis Alert Service) のみ**
  (SSE `/v1/stream` が主、REST `/v1/events` が初期同期・履歴回収)。
  A.A.S のデータは再配布しません
- 天気予報: 気象庁 予報 JSON + Open-Meteo
- レーダー: 気象庁ナウキャスト + RainViewer + 地理院タイル
- ニュース: NHK RSS

## ⚙️ 設定・保存先

- 設定: `%AppData%\AEGIS\settings.json`
- 前回ブリーフィングのキャッシュ: `%AppData%\AEGIS\briefing-cache.json`
- 書き込みは一時ファイル経由のアトミック置換です

## 🔔 通知

- トレイ常駐 + バルーン通知 (地震は震度下限つき、EEW は震度が
  上がった続報のみ再通知)
- 初回チェック時は既存イベントをすべて既読化し、起動直後の
  一斉通知を防ぎます

## ⌨️ CLI

- `AEGIS.exe --version` : バージョン表示
- `AEGIS.exe --cli` : ブリーフィングを標準出力へ
- `AEGIS.exe --diag` : 接続診断を標準出力へ

## 📚 ドキュメント

- [DESIGN.md](DESIGN.md) — 旧→新の対応表と判断記録
- [CHANGELOG.md](CHANGELOG.md) — 変更履歴
- [CONTRIBUTING.md](CONTRIBUTING.md) — 開発フロー (統一開発フロー準拠)
- [SECURITY.md](SECURITY.md) — 脆弱性の報告方法
- [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md) — 行動規範
- [LICENSE](LICENSE) — MIT License
