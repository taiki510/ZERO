#!/usr/bin/env bash
# CI の関門の変更検知（.github/workflows/gate-guard.yml）から呼ぶ入口（#46）。
# 比較元（ふつうは main）のコミットから scripts/gate-guard.sh と scripts/protected-paths.regex を
# 一時フォルダに取り出し、その版で検知する。PR の中で検知のスクリプトや関門のファイルの一覧を
# 書き換えても、そのPR自身は書き換える前（main）の版で検査される。書き換えが効くのは、
# 取り込まれた後の次のPRから。
#
# 使い方: scripts/gate-guard-from-base.sh <比較元のコミット> <ラベルの有無 true|false>
#   作業コピー（PR の内容）のルートで動かす。検知する差分は「比較元...HEAD」。
# 終了コード: gate-guard.sh と同じ（0 = 検知なし、またはラベルあり / 1 = 検知してラベルなし /
#             2 = 判定そのものに失敗。比較元から取り出せないときもここ。ラベルの有無にかかわらず通さない）
# 試験は scripts/test-gate-guard.sh の「比較元の版で検知する」。
#
# 限界：この入口とワークフローの定義（gate-guard.yml）は、pull_request のイベントでは PR 側の版が動く。
# この2つを書き換えれば、比較元の版を使わないようにできる（どちらも関門のファイルとして検知はされるが、
# 検知するのは書き換えた後の版）。ここは独立レビューで止める前提（docs/process/workflow.md）。
#
# gate-guard.sh が読むファイルを増やしたら、下の files にも足すこと（足さないと、比較元の版の
# gate-guard.sh が読みに行って見つからず、判定に失敗する＝通さない側に倒れる）。
set -euo pipefail

base="${1:?比較元のコミットを指定してください}"
approved="${2:-false}"

fail_closed() {
  echo "関門の変更検知（比較元の版の取り出し）に失敗しました: $1" >&2
  echo "判定できないため、ラベルの有無にかかわらず通しません。" >&2
  exit 2
}

git rev-parse --verify --quiet "${base}^{commit}" >/dev/null \
  || fail_closed "比較元のコミット（${base}）が見つかりません"

work="$(mktemp -d)" || fail_closed "一時フォルダを作れません"
trap 'rm -rf "$work"' EXIT

files=(gate-guard.sh protected-paths.regex)
for f in "${files[@]}"; do
  # ふつうのファイル（100644・100755）だけを受け付ける。シンボリックリンク（120000）だと、
  # 取り出せるのはリンク先の名前の文字列になり、別のファイルを指させることもできるため。
  entry="$(git ls-tree "$base" -- "scripts/$f")" \
    || fail_closed "比較元の scripts/${f} を調べられません"
  mode="${entry%% *}"
  [[ -n "$entry" ]] || fail_closed "比較元に scripts/${f} がありません"
  [[ "$mode" == 100644 || "$mode" == 100755 ]] \
    || fail_closed "比較元の scripts/${f} がふつうのファイルではありません（種類 ${mode}）"
  # cat-file blob は .gitattributes の変換（textconv・filter）を通さず、中身をそのまま出す。
  git cat-file blob "${base}:scripts/${f}" >"$work/$f" \
    || fail_closed "比較元の scripts/${f} を取り出せません"
done

base_short="$(git rev-parse --short "${base}^{commit}")" || fail_closed "比較元のコミットを読めません"
echo "比較元（${base_short}）の scripts/gate-guard.sh と scripts/protected-paths.regex で検知します。"
for f in "${files[@]}"; do
  if [[ ! -f "scripts/$f" ]] || ! cmp -s "scripts/$f" "$work/$f"; then
    echo "  このPRは scripts/${f} を変えています。その変更は、取り込まれた後の次のPRから効きます。"
  fi
done

rc=0
bash "$work/gate-guard.sh" "$base" "$approved" || rc=$?
case "$rc" in
  0 | 1 | 2) exit "$rc" ;;
  *) fail_closed "比較元の gate-guard.sh が想定外の終了コード（${rc}）で終わりました" ;;
esac
