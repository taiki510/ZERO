#!/usr/bin/env bash
# Issue・PR の本文とコメントを、リポジトリの持ち主と共同作業者が書いたものだけに絞って出す（#1060）。読むだけで、何も変えない。
# 公開リポジトリでは誰でも書き込めるようになりうる（ADR-0061）。外の人の文に担当が動かされないよう、PMと担当はチケット・PRを
# これで読む。外の書き込みは中身を出さず、件数だけを出す。
#
# 出すもの：題・状態・ラベル、本文、コメント。PR なら、レビューの本文と、差分の行へのコメントも
# 数えるのは、書いた人とリポジトリの関係（author_association）が OWNER か COLLABORATOR のものだけ。それ以外（Dependabot などの
# ボット、関係の分からないものも）は「外の書き込み」にする
# 使い方：scripts/read-thread.sh <番号>
# 終了コード：0＝全部読めた、1＝読めない（途中まで読めたものも出さない。「ない」と取り違えないため）、2＝使い方の誤り
set -uo pipefail
cd "$(dirname "$0")/.." || exit 1

n="${1:-}"; n="${n#\#}"
[[ $# == 1 && "$n" =~ ^[1-9][0-9]*$ ]] || { echo "使い方: $0 <Issue か PR の番号>" >&2; exit 2; }
tmp="$(mktemp -d)" || exit 1
trap 'rm -rf "$tmp"' EXIT
cannot() { echo "読めませんでした：#$n の$1（「ない」とは扱わない）" >&2; exit 1; }

# list <名前> <パス>：全ページを1つの配列にする（gh api --paginate は、ページごとの配列を続けて出す）
list() {
  timeout 60 gh api --paginate "repos/{owner}/{repo}/$2?per_page=100" >"$tmp/$1.raw" 2>/dev/null || return 1
  jq -cs 'if length > 0 and all(.[]; type == "array") then add else error("形が違う") end' "$tmp/$1.raw" >"$tmp/$1" 2>/dev/null
}

timeout 60 gh api "repos/{owner}/{repo}/issues/$n" >"$tmp/issue" 2>/dev/null || cannot "本文"
jq -e --argjson n "$n" '.number == $n and (.title | type == "string")' "$tmp/issue" >/dev/null 2>&1 || cannot "本文"
list comments "issues/$n/comments" || cannot "コメント"
echo '[]' >"$tmp/reviews"; echo '[]' >"$tmp/lines"
if jq -e '.pull_request != null' "$tmp/issue" >/dev/null; then
  list reviews "pulls/$n/reviews" || cannot "レビュー"
  list lines "pulls/$n/comments" || cannot "行へのコメント"
fi

jq -r --slurpfile c "$tmp/comments" --slurpfile r "$tmp/reviews" --slurpfile l "$tmp/lines" '
  def inside: .author_association == "OWNER" or .author_association == "COLLABORATOR";
  ($c[0] | map(. + {k: "コメント", t: .created_at})) as $c
  | ($r[0] | map(select((.body // "") != "") | . + {k: "レビュー", t: .submitted_at})) as $r
  | ($l[0] | map(. + {k: "行へのコメント（\(.path)\(if .line then ":\(.line)" else "" end)）", t: .created_at})) as $l
  | def out($x): $x | map(select(inside | not)) | length;
  "# \(if .pull_request then "PR" else "Issue" end) #\(.number) \(if inside then .title else "（題は外の人が書いたので出さない）" end)",
  "状態：\(.state)　ラベル：\([.labels[].name] | join("、") | if . == "" then "なし" else . end)　書いた人：\(.user.login)（\(.created_at)）",
  "外の書き込み（持ち主・共同作業者以外。ボットを含む。中身は出さない）：本文 \(if inside then 0 else 1 end)件、コメント \(out($c))件、レビュー \(out($r))件、行へのコメント \(out($l))件",
  "", "## 本文", "", (if inside then (.body // "（なし）") else "（外の人が書いたので出さない）" end),
  ($c + $r + $l | map(select(inside)) | sort_by(.t)[]
    | "", "## \(.k)：\(.user.login)（\(.t)）", "", (.body // ""))' "$tmp/issue" >"$tmp/out" 2>/dev/null || cannot "書き込みの形"
cat "$tmp/out"
