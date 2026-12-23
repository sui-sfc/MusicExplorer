# Common（共通ライブラリ）

PhotoExplorer と MusicExplorer が共有するコードです。**このフォルダの中身は、両リポジトリで常に同一**にします。

- `Explorer.Common` … ファイル操作・ハッシュ・重複検出・SQLite・操作ジャーナル・「元に戻す」・設定ファイルなど（Linux でも動く）
- `Explorer.Common.Wpf` … WPF の共通部品（コマンド・ダイアログ・エクスプローラー連携・コンバーターなど）

## 決まり

- 写真・音楽のどちらかにしか関係しない処理は置かない。アプリごとの違いは引数・継承・インターフェイスで受け取る。
- 直したら、フォルダごともう片方のリポジトリへコピーして、両方でテストを通す。
- ずれは `git diff --no-index PhotoExplorer/Common MusicExplorer/Common` で確かめられる（CI でも、ずれていれば警告を出す）。
