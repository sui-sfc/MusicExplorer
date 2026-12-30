# MusicExplorer

このリポジトリの姉妹リポジトリは `sui-sfc/PhotoExplorer` です。

## 姉妹リポジトリとの同期

`sui-sfc/PhotoExplorer`（写真）と `sui-sfc/MusicExplorer`（音楽）は、扱うメディアが違うだけで同じ設計の姉妹アプリです。
片方の共通部分を変更したら、もう片方にも同じ変更を反映します（毎日朝（日本時間 6:47）の定期タスクが、マージ済み PR を自動で反映する PR を作ります）。

### 構成（両リポジトリ共通）

- `*.Core/Domain` … エンティティ・値オブジェクト・列挙型・サービスのインターフェイス
- `*.Core/Infrastructure` … スキャン・ハッシュ・重複検出・パス解決・ファイル操作・SQLite・操作ジャーナル など
- `*.Core/Application` … 整理ユースケース・ライブラリ・統計・Undo・CSV 出力・設定検証
- `*/Presentation` … WPF（WPF UI）の ViewModel / View / Converter / Service
- `*.Mac` … macOS 版（Avalonia）。ViewModel は WPF 側のファイルをリンクして使い、画面（`Views/*.axaml`）と OS に依存する Service だけを持つ。
  ViewModel では `System.Windows.*` を直接使わず、`GlobalUsings.cs` の別名と `PlatformText` で OS の違いを吸収する。画面を変えるときは `MainWindow.xaml` と `Views/*.axaml` の両方を直す
- `MusicExplorer.Mac.Tests` … macOS 版の画面を組み立てて全タブを通すテスト（Linux でも実行可能）
- `*.Tests` … xUnit テスト（Linux でも実行可能）
- `Common/` … 両アプリの共通ライブラリ（`Explorer.Common` と、WPF 用の `Explorer.Common.Wpf`、macOS 用の `Explorer.Common.Mac`）。**両リポジトリで中身を完全に同一にする**。
  片方で変えたら `Common/` をフォルダごと相手側へコピーし、両方でテストを通す。片方のアプリだけに要る処理は入れない

### ファイルの対応表

名前空間・プロジェクト名の `PhotoExplorer` ↔ `MusicExplorer` を置き換えれば、以下以外のファイルはパスも役割も 1 対 1 で対応します。

| PhotoExplorer | MusicExplorer |
|---|---|
| `Domain/Entities/ImageAsset.cs` | `Domain/Entities/TrackAsset.cs`（+ `CompanionFile.cs`） |
| `Domain/ValueObjects/ExifData.cs` | `Domain/ValueObjects/AudioMetadata.cs` |
| `Domain/MediaFormats.cs` / `Enums/MediaKind.cs` | `Domain/AudioFormats.cs` / `Enums/AudioQualityTier.cs`, `Enums/CompanionKind.cs` |
| `Infrastructure/ExifToolMetadataExtractor.cs`, `FastExifReader.cs` | `Infrastructure/AtlMetadataExtractor.cs` |
| `Infrastructure/EmbeddedPreviewExtractor.cs` | （対応なし。ジャケット抽出は `ArtworkLoader` / 整理時の書き出し） |
| `Presentation/Services/ThumbnailLoader.cs` | `Presentation/Services/ArtworkLoader.cs` |
| `Presentation/ViewModels/ImageAssetViewModel.cs` | `Presentation/ViewModels/TrackAssetViewModel.cs` |
| `Tests/ValidationAndExifTests.cs` | `Tests/ValidationAndMetadataTests.cs` |

### 反映の基準

- **反映する**: 上記の共通部分のバグ修正・高速化・UI/UX 改善・ファイル操作や Undo の安全性向上・テスト・CI の改善。
  識別子は相手側の型名に合わせ（`ImageAsset`→`TrackAsset`、EXIF→音声メタデータ など）、相手側にしかない機能（例: MusicExplorer の `OperationKind.Create`）を壊さないこと。
- **反映しない**: 写真専用（EXIF・RAW・動画など）や音楽専用（タグ・音質・ジャケット・歌詞など）の機能、スクリーンショット画像、バージョン番号・リリース。
- 同じ処理でも実装の書き方が違う箇所は、無理に揃えず「変更の意図」を相手側の書き方で再現する。
- 反映後は相手側で `dotnet test <Name>.Tests/<Name>.Tests.csproj` を通す。

## リリース

利用者に届く変更（機能追加・改善・不具合の修正）を既定のブランチ（`main`）にマージしたら、リリースまで行います。
バージョンは両リポジトリで別々に管理します（姉妹リポジトリと揃えない）。

1. 作業ブランチで次の 2 つを入れて PR にします（機能の PR に含めても、別の PR にしてもよい）。
   - `MusicExplorer/MusicExplorer.csproj` の `<Version>` を上げる。機能追加・改善はマイナー（例: 2.3.0 → 2.4.0）、不具合の修正だけならパッチ（例: 2.4.0 → 2.4.1）。
   - `docs/releases/vX.Y.Z.md` に、前回のリリースからの変更点を利用者向けに書く（「新機能」「改善」「不具合の修正」）。
2. CI が通ったらマージする。
3. マージ（既定のブランチへの push）で CI が動き、「リリースを作成」が自動で公開する。
   - csproj の Version がまだ公開されておらず、`docs/releases/vX.Y.Z.md` があるときだけ公開する。リリースノートとダウンロード手順を本文にして、`MusicExplorer-win-x64.zip` と `MusicExplorer-macos-arm64.zip` を Releases に載せる（すべてのジョブが通ったときだけ）。
   - macOS 版は Linux のジョブで作る（GitHub の Mac は使わない。Intel 版は作らない）。macOS 版に関わる変更は、マージの前に実機の Mac で `MusicExplorer.Mac/macos/build-app.sh` と `check-app.sh`、`dotnet test MusicExplorer.Mac.Tests` を通す。
   - 公開済みのバージョンやリリースノートがないときは何もしない（上書きしない）。
   - 既定のブランチ以外（作業ブランチ・PR）では公開しない。
   - 手動実行（workflow_dispatch で release を指定）でも公開できる。ただし Claude のセッションの GitHub 権限では手動実行できない（403）ので、マージで公開する。
4. Releases にタグ `vX.Y.Z` と zip ができたことを確かめる。

ドキュメント・テスト・CI だけの変更ではリリースしません。毎朝の同期 PR も、利用者に届く変更を含むなら同じ手順でリリースします。

