#!/bin/bash
# アプリを実際に動かして確かめる（お試し・コピー・元に戻す・全タブの表示）。まれに止まる不具合も見つけられるように繰り返す
# 使い方: MusicExplorer.Mac/macos/check-app.sh <実行ファイル> [回数] [画像の保存先]
# 設定・履歴・デモの曲は一時フォルダに置くので、利用者の音楽や設定には触れない
set -euo pipefail
exe="$1"
count="${2:-10}"
shots="${3:-artifacts/screenshots}"

for i in $(seq "$count"); do
    echo "== $i 回目"
    "$exe" --screenshots "$shots" & pid=$!
    for _ in $(seq 90); do kill -0 $pid 2> /dev/null || break; sleep 1; done
    if kill -0 $pid 2> /dev/null; then
        echo "アプリが 90 秒たっても終わりません"
        if command -v sample > /dev/null; then sample $pid 3 -file "$shots/hang.txt" > /dev/null || true; fi
        kill -9 $pid
        exit 1
    fi
    wait $pid
done
