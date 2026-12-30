#!/usr/bin/env bash
# 検査の式は check で後から eval するので、単一引用符の中の $ は意図どおり（SC2016）
# shellcheck disable=SC2016
# Issue・PR を共同作業者の書き込みだけに絞って読む scripts/read-thread.sh を、偽の gh で試す（#1060）。本物の GitHub には尋ねない。
#
# 使い方（bash・jq が要る）：scripts/test-read-thread.sh
# 終了コード：すべて通れば 0、1つでも通らなければ 1
set -uo pipefail
src="$(cd "$(dirname "$0")/.." && pwd)"
command -v jq >/dev/null 2>&1 || { echo "jq がありません。" >&2; exit 1; }
T="$(mktemp -d)"
trap 'rm -rf "$T"' EXIT
mkdir -p "$T/bin" "$T/f"
export ZT_F="$T/f" PATH="$T/bin:$PATH"

# 偽の gh：パスの「/」と「?」の後ろを除いた名前のファイルを返す。<名前>.fail があれば、途中まで出して失敗する
cat >"$T/bin/gh" <<'EOF'
#!/usr/bin/env bash
[[ "$1" == api ]] && shift
[[ "$1" == --paginate ]] && shift
p="${1#"repos/{owner}/{repo}/"}"; p="${p%%\?*}"; p="$ZT_F/${p//\//-}"
echo "$1" >>"$ZT_F/log"
[[ -f "$p" ]] || { echo '{"message":"Not Found"}'; exit 1; }
cat "$p"
[[ ! -e "$p.fail" ]]
EOF
chmod +x "$T/bin/gh"

# w <関係> <書いた人> <本文> <時刻>：書き込み1件（関係が「なし」なら項目ごと書かない）
w() {
  jq -nc --arg a "$1" --arg u "$2" --arg b "$3" --arg t "$4" '{user: {login: $u}, body: $b, created_at: $t, submitted_at: $t, path: "src/A.cs", line: 3}
    + (if $a == "なし" then {} else {author_association: $a} end)'
}
# thread <番号> <関係> <PRか>：本文
thread() {
  jq -nc --argjson n "$1" --arg a "$2" --argjson p "$3" '{number: $n, title: "題その\($n)", state: "open", body: "本文その\($n)", user: {login: "u"},
    created_at: "2026-12-01T00:00:00Z", labels: [{name: "risk:B"}], author_association: $a} + (if $p then {pull_request: {}} else {} end)' >"$T/f/issues-$1"
}
thread 1 COLLABORATOR false
# 2ページに分けて返す
{ echo "[$(w COLLABORATOR taiki510-agent 内のコメント 2026-12-02T00:00:00Z),$(w NONE evil 外のコメント一 2026-12-03T00:00:00Z)]"
  echo "[$(w OWNER taiki510 持ち主のコメント 2026-12-04T00:00:00Z),$(w CONTRIBUTOR evil 外のコメント二 2026-12-05T00:00:00Z),$(w なし evil 外のコメント三 2026-12-05T00:00:00Z)]"
} >"$T/f/issues-1-comments"
thread 2 NONE false; echo '[]' >"$T/f/issues-2-comments"
thread 3 COLLABORATOR true; echo '[]' >"$T/f/issues-3-comments"
echo "[$(w COLLABORATOR r 内のレビュー 2026-12-02T00:00:00Z),$(w NONE evil 外のレビュー 2026-12-02T00:00:00Z),$(w NONE evil "" 2026-12-02T00:00:00Z)]" >"$T/f/pulls-3-reviews"
echo "[$(w COLLABORATOR r 内の行コメント 2026-12-02T00:00:00Z),$(w FIRST_TIME_CONTRIBUTOR evil 外の行コメント 2026-12-02T00:00:00Z)]" >"$T/f/pulls-3-comments"

pass=0; failn=0
check() {
  if eval "$2"; then echo "  OK  $1"; pass=$((pass+1)); else echo "  NG  $1"; failn=$((failn+1)); sed 's/^/      | /' "$T/out"; fi
}
read_thread() { "$src/scripts/read-thread.sh" "$@" >"$T/out" 2>"$T/err"; RC=$?; }

read_thread 1
check "持ち主と共同作業者の本文・コメントを、全ページ分出す" \
  '[[ $RC == 0 ]] && grep -q "題その1" "$T/out" && grep -q "本文その1" "$T/out" && grep -q "内のコメント" "$T/out" && grep -q "持ち主のコメント" "$T/out"'
check "外の人（NONE・CONTRIBUTOR・関係の分からないもの）のコメントは出さず、件数を出す" \
  '! grep -q "外のコメント[一二三]" "$T/out" && grep -q "本文 0件、コメント 3件、レビュー 0件、行へのコメント 0件" "$T/out"'
read_thread '#2'
check "外の人が書いた Issue は、題も本文も出さず、外の人が書いたことを出す" \
  '[[ $RC == 0 ]] && ! grep -q "その2" "$T/out" && grep -q "題は外の人が書いたので出さない" "$T/out" && grep -q "本文 1件、コメント 0件" "$T/out"'
read_thread 3
check "PR では、レビューと行へのコメントも同じに絞る（本文の空のレビューは数えない）" \
  '[[ $RC == 0 ]] && grep -q "内のレビュー" "$T/out" && grep -q "内の行コメント" "$T/out" && ! grep -qE "外のレビュー|外の行コメント" "$T/out" && grep -q "レビュー 1件、行へのコメント 1件" "$T/out"'

for f in issues-3 issues-3-comments pulls-3-reviews pulls-3-comments; do
  touch "$T/f/$f.fail"; read_thread 3
  check "途中で読めなければ、何も出さず終了コード1（$f）" '[[ $RC == 1 && ! -s "$T/out" ]] && grep -q "読めませんでした" "$T/err"'
  rm -f "$T/f/$f.fail"
done
read_thread 9
check "ない番号は終了コード1" '[[ $RC == 1 && ! -s "$T/out" ]]'
: >"$T/f/log"
for a in "" abc "1 2" "../x" "https://github.com/o/r/issues/1"; do
  read_thread "$a"
  check "番号でない引数（「$a」）は断る" '[[ $RC == 2 ]]'
done
check "番号でない引数では、GitHub に尋ねない" '[[ ! -s "$T/f/log" ]]'

echo "通過 ${pass}、失敗 ${failn}"
(( failn == 0 ))
