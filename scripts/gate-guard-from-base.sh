#!/usr/bin/env bash
# CI の関門の変更検知（.github/workflows/gate-guard.yml）から呼ぶ入口（#46）。
# 比較元（ふつうは main）のコミットから scripts/gate-guard.sh と scripts/protected-paths.regex を
# 一時フォルダに取り出し、その版で検知する。PR の中で検知のスクリプトや関門のファイルの一覧を
# 書き換えても、そのPR自身は書き換える前（main）の版で検査される。書き換えが効くのは、
# 取り込まれた後の次のPRから。
#
# 使い方: scripts/gate-guard-from-base.sh <比較元のコミット> <ラベルの有無 true|false> <比較元のブランチ名>
#   作業コピー（PR の内容）のルートで動かす。検知する差分は「比較元...HEAD」。
#   CI は比較元に refs/remotes/origin/<向き先>（チェックアウトしたときの向き先の先端）を渡す。PR の
#   base.sha はPRを開いたときの main のまま古くなり、その後 main に入った変更までPRの変更として検知するため（#630）。
#   比較元のブランチ名は PR の向き先（github.event.pull_request.base.ref）。main 以外なら判定しない（下を参照）。
# 終了コード: gate-guard.sh と同じ（0 = 検知なし、またはラベルあり / 1 = 検知してラベルなし /
#             2 = 判定そのものに失敗。比較元から取り出せないとき、比較元のブランチ名がないか main 以外の
#             ときもここ。ラベルの有無にかかわらず通さない）
#
# main 以外へ向けたPR（PRの上に重ねたPRなど）は対象外にして、終了コード2で止める（#53）。
# 比較元は PR の向き先で決まるので、向き先が main 以外だと、検知に使う gate-guard.sh と関門のファイルの
# 一覧も、差分の起点も、その（関門の検知を通っていない）ブランチのものになる。そこで通った結果は、
# 後で向き先を main に変えても同じコミットの結果として残り、main の版で検知していないのに通って見える。
# 向き先を main に変えると、ワークフローの edited のイベントで動き直す。
# 試験は scripts/test-gate-guard.sh の「比較元の版で検知する」。
#
# 限界：この入口とワークフローの定義（gate-guard.yml）は、pull_request のイベントでは PR 側の版が動く。
# この2つを書き換えれば、比較元の版を使わないようにできる（どちらも関門のファイルとして検知はされるが、
# 検知するのは書き換えた後の版）。ここは独立レビューで止める前提（docs/process/workflow.md）。
#
# gate-guard.sh が読むファイルを増やすときは、2段階に分ける（docs/process/workflow.md の
# 「関門の検知が読むファイルを増やす手順」）。この入口は PR 側の版、gate-guard.sh は比較元の版が動くため。
#   1つ目のPR：新しいファイルだけを足す（protected-paths.regex にも足す）。下の files にも、gate-guard.sh
#     にも、まだ手を付けない。files に足すと、比較元（main）にまだないファイルを取り出そうとして
#     終了コード2になる。
#   2つ目のPR（1つ目が取り込まれた後）：下の files に足し、gate-guard.sh がそのファイルを読むようにする。
#     このPR自身は、比較元の版の gate-guard.sh（まだ読まない版）で検知される。読む変更が効くのは、
#     2つ目が取り込まれた後のPRから。
# files に足さずに gate-guard.sh だけを読むように変えると、取り込んだ後のPRがすべて、比較元の版の
# gate-guard.sh が読みに行って見つからず終了コード2になる（通さない側に倒れるので、すり抜けにはならない）。
set -euo pipefail

base="${1:?比較元のコミットを指定してください}"
approved="${2:-false}"
base_ref="${3:-}"

fail_closed() {
  echo "関門の変更検知（比較元の版の取り出し）に失敗しました: $1" >&2
  echo "判定できないため、ラベルの有無にかかわらず通しません。" >&2
  exit 2
}

[[ -n "$base_ref" ]] || fail_closed "比較元のブランチ名（PR の向き先）が渡されていません"
if [[ "$base_ref" != "main" ]]; then
  fail_closed "PR の向き先が main ではありません（${base_ref}）。main 以外へ向けたPRは、関門の検知の対象外です。向き先を main に変えると動き直します"
fi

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
