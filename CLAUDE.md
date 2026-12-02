# MusicExplorer

このリポジトリの姉妹リポジトリは `sui-sfc/PhotoExplorer` です。

## 姉妹リポジトリとの同期

`sui-sfc/PhotoExplorer`（写真）と `sui-sfc/MusicExplorer`（音楽）は、扱うメディアが違うだけで同じ設計の姉妹アプリです。
片方の共通部分を変更したら、もう片方にも同じ変更を反映します（毎日夜の定期タスクが、マージ済み PR を自動で反映する PR を作ります）。

### 構成（両リポジトリ共通）

- `*.Core/Domain` … エンティティ・値オブジェクト・列挙型・サービスのインターフェイス
- `*.Core/Infrastructure` … スキャン・ハッシュ・重複検出・パス解決・ファイル操作・SQLite・操作ジャーナル など
- `*.Core/Application` … 整理ユースケース・ライブラリ・統計・Undo・CSV 出力・設定検証
- `*/Presentation` … WPF（WPF UI）の ViewModel / View / Converter / Service
- `*.Tests` … xUnit テスト（Linux でも実行可能）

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
3. 既定のブランチで CI を手動実行してリリースを作る。
   `gh api -X POST repos/sui-sfc/MusicExplorer/actions/workflows/ci.yml/dispatches --input -` に
   `{"ref":"main","inputs":{"release":"true","commit_screenshots":"false"}}` を渡す。
   - CI の「リリースを作成」が、`docs/releases/vX.Y.Z.md` とダウンロード手順をリリースノートにして、`MusicExplorer-win-x64.zip` を Releases に公開する。
   - 公開は既定のブランチでの手動実行だけ（コミットメッセージの [release] では公開しない）。同じバージョンが公開済み、またはリリースノートがないときは失敗する（上書きしない）。
4. Releases にタグ `vX.Y.Z` と zip ができたことを確かめる。

ドキュメント・テスト・CI だけの変更ではリリースしません。毎晩の同期 PR も、利用者に届く変更を含むなら同じ手順でリリースします。

