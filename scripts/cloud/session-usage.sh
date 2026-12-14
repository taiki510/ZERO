#!/usr/bin/env bash
# クラウドの PM の周が、周の終わりに、自分のセッションが使ったトークンを数える（#746）。サイクルの記録
# （docs/status/cycle-log.md）の「費用」の欄に、出力の1行をそのまま書く（.claude/skills/pm-cycle/cloud.md の「7. 記録の読み替え」）。
#
# 数えるもの：Claude Code がセッションごとに書く記録（~/.claude/projects/<作業フォルダの名前>/<セッションの ID>.jsonl）の、
# アシスタントの行の message.usage の input_tokens・output_tokens・cache_creation_input_tokens・cache_read_input_tokens。
# 1つの応答が複数の行に分かれて同じ usage を持つので、message.id ごとに1回だけ数える（欄ごとにいちばん大きい値）。
# そのセッションのサブエージェントの記録（<セッションの ID>/subagents/*.jsonl）も足す。担当は別のセッションなので入らない。
# 会話の中身は読み出さない（数だけを取り出す）。
#
# どの記録が今のセッションか：
#   1. 引数で記録のファイルを渡したら、それ
#   2. 環境変数 CLAUDE_CODE_SESSION_ID・CLAUDE_SESSION_ID・CLAUDE_CODE_REMOTE_SESSION_ID（頭の cse_・session_ を
#      除いたものも）の名前の記録が ~/.claude/projects/*/ にあれば、それ
#   3. なければ、作業フォルダ（CLAUDE_PROJECT_DIR か git の最上位）の名前のフォルダで、いちばん新しい記録。
#      そのフォルダがなければ ~/.claude/projects/*/ でいちばん新しい記録（クラウドのセッションは周ごとに
#      まっさらなので、ふつうは今の周の記録だけがある）
# 取れないとき（記録がない・読めない・jq がない）は「記録なし（理由）」と出して 0 で終える（PM の周を止めない）。
# 使い方：scripts/cloud/session-usage.sh [<記録のファイル>]
# 出力：トークン 合計 <N>（入力 <a>・出力 <b>・キャッシュ書き込み <c>・キャッシュ読み込み <d>。応答 <m> 件）
set -uo pipefail
projects="$HOME/.claude/projects"

none() { echo "トークン 記録なし（$1）"; exit 0; }
command -v jq >/dev/null 2>&1 || none "jq がない"

newest() { ls -t "$@" 2>/dev/null | head -n 1; }

file="" how=""
if [[ -n "${1:-}" ]]; then
  file="$1"; how="引数"
else
  for id in "${CLAUDE_CODE_SESSION_ID:-}" "${CLAUDE_SESSION_ID:-}" "${CLAUDE_CODE_REMOTE_SESSION_ID:-}"; do
    [[ "$id" =~ ^[A-Za-z0-9_-]+$ ]] || continue
    for name in "$id" "${id#cse_}" "${id#session_}"; do
      f="$(newest "$projects"/*/"$name".jsonl)"
      [[ -n "$f" ]] && { file="$f"; how="環境変数"; break 2; }
    done
  done
  if [[ -z "$file" ]]; then
    top="${CLAUDE_PROJECT_DIR:-$(git rev-parse --show-toplevel 2>/dev/null)}"
    dir="$projects/$(printf '%s' "$top" | sed 's/[^A-Za-z0-9]/-/g')"
    if [[ -n "$top" && -d "$dir" ]]; then file="$(newest "$dir"/*.jsonl)"; fi
    [[ -n "$file" ]] || file="$(newest "$projects"/*/*.jsonl)"
    how="いちばん新しい記録"
  fi
fi
[[ -n "$file" ]] || none "セッションの記録が見つからない"
[[ -f "$file" && -r "$file" ]] || none "セッションの記録を読めない"

files=("$file")
sub="${file%.jsonl}/subagents"
if [[ -d "$sub" ]]; then
  for f in "$sub"/*.jsonl; do [[ -f "$f" ]] && files+=("$f"); done
fi

# 1行ずつ読み、壊れた行（書きかけの最後の行など）は飛ばす。ファイルと行の番号は、ID のない応答の代わりの鍵にする
# shellcheck disable=SC2016  # jq の $ 変数
out="$(for i in "${!files[@]}"; do
    jq -R -c --arg f "$i" 'fromjson? | select(type == "object" and .type == "assistant" and (.message.usage | type) == "object")
      | def n: if type == "number" and . >= 0 then floor else 0 end;
        [(.message.id // .uuid // "\($f):\(input_line_number)" | tostring),
         (.message.usage | (.input_tokens | n), (.output_tokens | n), (.cache_creation_input_tokens | n), (.cache_read_input_tokens | n))]' \
      "${files[$i]}" 2>/dev/null
  done | jq -s -r 'group_by(.[0]) | map([.[0][0], ([.[][1]] | max), ([.[][2]] | max), ([.[][3]] | max), ([.[][4]] | max)])
      | if length == 0 then "none" else
          ([map(.[1]), map(.[2]), map(.[3]), map(.[4])] | map(add)) as [$i, $o, $cw, $cr]
          | "トークン 合計 \($i + $o + $cw + $cr)（入力 \($i)・出力 \($o)・キャッシュ書き込み \($cw)・キャッシュ読み込み \($cr)。応答 \(length) 件）"
        end' 2>/dev/null)"
[[ -n "$out" ]] || none "セッションの記録を読めない"
[[ "$out" == none ]] && none "記録に使用量の行がない"
echo "$out"
echo "（数えた記録：$(basename "$file")、決め方：${how}、サブエージェントの記録 $(( ${#files[@]} - 1 )) 件）" >&2
exit 0
