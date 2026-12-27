#!/usr/bin/env bash
# チケットごとの総量の記録（scripts/ticket-metrics.sh。#276、役割ごとの使用量は #618）を、偽の gh と偽の担当の記録で試す。
# 本物の GitHub には尋ねない。所要は数秒。
#
# 使い方（Linux。bash・jq が要る）：scripts/test-ticket-metrics.sh
# 終了コード：すべて通れば 0、1つでも通らなければ 1
set -uo pipefail
src="$(cd "$(dirname "$0")/.." && pwd)"
command -v jq >/dev/null 2>&1 || { echo "jq がありません。" >&2; exit 1; }

T="$(mktemp -d)"
trap 'rm -rf "$T"' EXIT
mkdir -p "$T/bin" "$T/home" "$T/fake"
export HOME="$T/home"
export PATH="$T/bin:/usr/local/bin:/usr/bin:/bin"
F="$T/fake"
export ZT_FAKE_DIR="$F"
A="$HOME/.local/state/zero/agents"
mkdir -p "$A"

pass=0; fail=0
ok() { echo "  ok   $1"; pass=$(( pass + 1 )); }
ng() { echo "  NG   $1"; fail=$(( fail + 1 )); }
# check <説明> <期待する文字列> <対象の文字列>
has() { if [[ "$3" == *"$2"* ]]; then ok "$1"; else ng "$1（「$2」がない）"; printf '%s\n' "$3" | sed 's/^/       | /'; fi; }
lacks() { if [[ "$3" != *"$2"* ]]; then ok "$1"; else ng "$1（「$2」がある）"; fi; }

# 偽の gh：引数の形ごとに、$ZT_FAKE_DIR のファイルを返す
cat >"$T/bin/gh" <<'EOF'
#!/usr/bin/env bash
F="$ZT_FAKE_DIR"
echo "$*" >>"$F/calls.log"
case "$1 $2" in
  "issue view") [[ -f "$F/issue-$3.json" ]] || { echo "not found" >&2; exit 1; }; cat "$F/issue-$3.json" ;;
  "issue list") cat "$F/issues.json" ;;
  "pr list")
    # 検索の番号ごとの答えがあればそれを、なければ共通の答えを返す
    [[ "$*" =~ --search\ ([0-9]+)\  && -f "$F/prs-${BASH_REMATCH[1]}.json" ]] && { cat "$F/prs-${BASH_REMATCH[1]}.json"; exit 0; }
    cat "$F/prs.json" ;;
  api*)
    path="${*: -1}"
    if [[ "$path" =~ issues/([0-9]+)/(timeline|comments)$ ]]; then
      f="$F/${BASH_REMATCH[2]}-${BASH_REMATCH[1]}.json"
      [[ -e "$F/fail-${BASH_REMATCH[2]}-${BASH_REMATCH[1]}" ]] && { echo "API rate limit exceeded" >&2; exit 1; }
      if [[ -f "$f" ]]; then cat "$f"; else echo '[]'; fi
    else exit 1; fi ;;
  *) echo "偽の gh が知らない呼び方：$*" >&2; exit 1 ;;
esac
EOF
chmod +x "$T/bin/gh"

# 偽の担当の記録：agent <ID> <開始の ISO 時刻> <終了コード> <使用量> [is_error]
agent() {
  local id=$1 d="$A/$1" role ticket
  role="$(sed -E 's/^[0-9]{8}T[0-9]{6}Z-(.*)-([0-9]+)$/\1/' <<<"$id")"
  ticket="$(sed -E 's/^.*-([0-9]+)$/\1/' <<<"$id")"
  mkdir -p "$d"
  printf 'role=%s\nticket=%s\nmodel=\nworktree=/x\nbase=0\nstarted=%s\nfinished=%s\n' \
    "$role" "$ticket" "$(date -d "$2" +%s)" "$(( $(date -d "$2" +%s) + 600 ))" >"$d/meta"
  echo "$3" >"$d/exit"
  printf '{"total_cost_usd": %s, "is_error": %s}\n' "$4" "${5:-false}" >"$d/out.json"
}

# ---- 偽の GitHub ----
issue() { # issue <番号> <state> <stateReason> <closedAt> <本文> <コメントの JSON 配列> [url の種類]
  jq -n --argjson n "$1" --arg st "$2" --arg sr "$3" --arg ca "$4" --arg body "$5" --argjson c "$6" --arg kind "${7:-issues}" \
    '{number: $n, title: "架空のチケット \($n) | 縦棒入り", url: "https://github.com/example/zero/\($kind)/\($n)",
      labels: [{name: "type:feature"}, {name: "risk:A"}, {name: "status:ready"}],
      state: $st, stateReason: $sr, closedAt: $ca, createdAt: "2026-11-30T00:00:00Z", body: $body, comments: $c}' \
    >"$F/issue-$1.json"
}
issue 50 CLOSED COMPLETED 2026-12-01T05:10:00Z $'## 受入条件\n- [ ] a\n- [ ] b' \
  '[{"body":"【受入条件】全部満たした","createdAt":"2026-12-01T05:00:00Z"},
    {"body":"メモ\n【受入条件】残したもの：帳票の出力（#60）\n詳細","createdAt":"2026-12-01T06:00:00Z"}]'
issue 52 CLOSED NOT_PLANNED 2026-11-25T00:00:00Z '- [ ] a' '[]'
issue 53 CLOSED COMPLETED 2026-11-25T00:00:00Z $'- [x] a\n- [X] b' '[]'
issue 54 CLOSED COMPLETED 2026-11-25T00:00:00Z $'- [x] a\n- [ ] b' '[]'
issue 501 MERGED "" 2026-12-01T05:00:00Z 'Closes #50' '[]' pull

cat >"$F/timeline-50.json" <<'EOF'
[{"event":"labeled","label":{"name":"status:ready"},"created_at":"2026-11-30T00:00:00Z"},
 {"event":"labeled","label":{"name":"status:in-progress"},"created_at":"2026-12-01T00:00:00Z"},
 {"event":"labeled","label":{"name":"status:in-progress"},"created_at":"2026-12-01T03:00:00Z"}]
EOF
cat >"$F/prs.json" <<'EOF'
[{"number":501,"title":"実装（#50）","body":"## 関連チケット\n\nCloses #50\n","mergedAt":"2026-12-01T05:00:00Z","state":"MERGED","createdAt":"2026-12-01T00:20:00Z","closingIssuesReferences":[{"number":50}]},
 {"number":502,"title":"#50 の受入テスト（実装前）","body":"実装前の受入テスト\n\nRefs #50","mergedAt":null,"state":"CLOSED","createdAt":"2026-12-01T00:15:00Z","closingIssuesReferences":[]},
 {"number":503,"title":"別の話","body":"例：#50 の話をしただけ","mergedAt":"2026-12-01T09:00:00Z","state":"MERGED","createdAt":"2026-12-01T08:00:00Z","closingIssuesReferences":[]},
 {"number":504,"title":"#500 の実装","body":"Closes #500","mergedAt":"2026-12-01T09:00:00Z","state":"MERGED","createdAt":"2026-12-01T08:00:00Z","closingIssuesReferences":[{"number":500}]}]
EOF
cat >"$F/comments-501.json" <<'EOF'
[{"created_at":"2026-12-01T01:00:00Z","body":"【レビュー結果】コード：要修正\n対象：abcdef1"},
 {"created_at":"2026-12-01T01:30:00Z","body":"本文の途中で【レビュー結果】セキュリティ：要修正 と書いた"},
 {"created_at":"2026-12-01T02:00:00Z","body":"## 【レビュー結果】臨床安全：要修正\n対象：abcdef2"},
 {"created_at":"2026-12-01T03:00:00Z","body":"【レビュー結果】コード：承認\n対象：abcdef3"}]
EOF
cat >"$F/comments-502.json" <<'EOF'
[{"created_at":"2026-12-01T00:30:00Z","body":"【レビュー結果】コード：要修正"}]
EOF
cat >"$F/comments-503.json" <<'EOF'
[{"created_at":"2026-12-01T08:30:00Z","body":"【レビュー結果】コード：要修正"}]
EOF
cat >"$F/issues.json" <<'EOF'
[{"number":70,"body":"不具合の説明\n\n取り込み後の不具合：#50、#51\n"},
 {"number":71,"body":"取り込み後の不具合：#500"},
 {"number":72,"body":"#50 の画面で気づいたこと（印なし）"},
 {"number":50,"body":"- [ ] a"}]
EOF

# 担当（#50 のチケットとPR）
agent 20261201T001000Z-developer-50 2026-12-01T00:10:00Z 0 2.00          # 初回の実装
agent 20261201T005000Z-code-reviewer-501 2026-12-01T00:50:00Z 0 1.00     # PR 501 の最初の要修正（01:00）より前：初回
agent 20261201T023000Z-code-reviewer-501 2026-12-01T02:30:00Z 0 0.50     # その後：やり直し
agent 20261201T011000Z-developer-50 2026-12-01T01:10:00Z 0 3.00          # 2回目の developer。初回（00:10）の後に要修正（00:30・01:00）：やり直し
agent 20261201T002000Z-qa-502 2026-12-01T00:20:00Z 124 0.25              # 時間切れ：やり直し
agent 20261201T000500Z-code-reviewer-50 2026-12-01T00:05:00Z 0 0.10 true # is_error：やり直し
agent 20261201T001500Z-developer-51 2026-12-01T00:15:00Z 0 9.00          # ほかのチケット：数えない
agent 20261201T001600Z-developer-503 2026-12-01T00:16:00Z 0 4.00         # #50 を参照しないPR：数えない
mkdir -p "$A/not-an-id"

S="$src/scripts/ticket-metrics.sh"
echo "1. 1件の行（row）"
out="$("$S" row 50 2>&1)"; rc=$?
[[ $rc == 0 ]] && ok "終了コード 0" || ng "終了コード $rc"
has "着手は status:in-progress が最初に付いた時刻（日本時間）" "| 2026-12-01 09:00 |" "$out"
has "取り込みはチケットを閉じるPRの取り込み時刻（参照だけのPR 503 は使わない）" "| 2026-12-01 14:00 |" "$out"
has "所要は着手から取り込みまで" "| 5.0時間 |" "$out"
has "担当は、チケットとそのPR（Closes・Refs）の番号のものだけ、役割ごとに数える" "| 6（code-reviewer3・developer2・qa1） |" "$out"
# developer 2.00＋3.00、code-reviewer 1.00＋0.50＋0.10、qa 0.25
has "使用量はその担当の合計に、役割ごとの内訳を多い順に添える（#618）" "| \$6.85（developer \$5.00・code-reviewer \$1.60・qa \$0.25） |" "$out"
has "やり直しは、失敗・時間切れと、要修正の後に起動した担当" "| \$3.85 |" "$out"
has "レビュー往復は行の頭の要修正だけ（本文の途中・参照だけのPRは数えない）" "| 3（コード2・臨床安全1） |" "$out"
has "受入条件は最後の【受入条件】のコメントの1行目" "| 残したもの：帳票の出力（#60） |" "$out"
has "取り込み後の不具合は印のある不具合のチケット（印のないもの・別の番号は数えない）" "| 1（#70） |" "$out"
has "題の縦棒は表を壊さない形に直す" "架空のチケット 50 ／ 縦棒入り" "$out"
has "種類・リスク" "| feature・A |" "$out"
[[ "$(tr -cd '|' <<<"$out" | wc -c)" == 13 ]] && ok "欄の数が見出しと同じ（12）" || ng "欄の数：$(tr -cd '|' <<<"$out" | wc -c)"

echo "1b. 関連として並べた Refs のPRと、役割ごとの最初の起動（code-reviewer の指摘。#246 で起きたこと）"
# #60：status:in-progress は 12-02 00:00。#601 は別のチケット（#59）の設計メモで、「Refs #60」と関連として並べたもの（題に #60 がない）。
# #600 はこのチケットの設計メモの下書きで、ラベルより前に作った（Refs、題に #60）。#602 はこのチケットの設計メモ（Refs、題に #60）、
# #603 は実装のPR（Closes）
issue 60 CLOSED COMPLETED 2026-12-02T07:00:00Z '本文' '[{"body":"【受入条件】全部満たした"}]'
cat >"$F/timeline-60.json" <<'EOF'
[{"event":"labeled","label":{"name":"status:in-progress"},"created_at":"2026-12-02T00:00:00Z"}]
EOF
cat >"$F/prs-60.json" <<'EOF'
[{"number":600,"title":"設計メモの下書き（#60）","body":"Refs #60","mergedAt":null,"state":"CLOSED","createdAt":"2026-12-01T23:00:00Z","closingIssuesReferences":[]},
 {"number":601,"title":"一本の流れの設計メモ（#59）","body":"## 関連チケット\n\nRefs #59\nRefs #60\nRefs #61","mergedAt":"2026-12-01T21:00:00Z","state":"MERGED","createdAt":"2026-12-01T20:00:00Z","closingIssuesReferences":[]},
 {"number":602,"title":"設計メモ（#60）","body":"設計メモ\n\nRefs #60","mergedAt":"2026-12-02T02:00:00Z","state":"MERGED","createdAt":"2026-12-02T00:20:00Z","closingIssuesReferences":[]},
 {"number":603,"title":"実装（#60）","body":"Closes #60","mergedAt":"2026-12-02T07:00:00Z","state":"MERGED","createdAt":"2026-12-02T03:50:00Z","closingIssuesReferences":[{"number":60}]}]
EOF
cat >"$F/comments-600.json" <<'EOF'
[{"created_at":"2026-12-01T23:30:00Z","body":"【レビュー結果】臨床安全：要修正"}]
EOF
cat >"$F/comments-601.json" <<'EOF'
[{"created_at":"2026-12-01T20:30:00Z","body":"【レビュー結果】コード：要修正"},
 {"created_at":"2026-12-01T20:31:00Z","body":"【レビュー結果】セキュリティ：要修正"}]
EOF
cat >"$F/comments-602.json" <<'EOF'
[{"created_at":"2026-12-02T01:00:00Z","body":"【レビュー結果】セキュリティ：要修正"}]
EOF
cat >"$F/comments-603.json" <<'EOF'
[{"created_at":"2026-12-02T04:30:00Z","body":"【レビュー結果】コード：要修正"}]
EOF
agent 20261201T202000Z-code-reviewer-601 2026-12-01T20:20:00Z 0 5.00        # 着手前の別チケットの設計メモ：数えない
agent 20261202T001000Z-architect-60 2026-12-02T00:10:00Z 0 1.00             # 設計メモの初回
agent 20261202T005000Z-security-reviewer-602 2026-12-02T00:50:00Z 0 0.20    # 設計メモの初回のレビュー
agent 20261202T013000Z-architect-60 2026-12-02T01:30:00Z 0 0.40             # 設計メモの要修正（01:00）を受けて直す：やり直し
agent 20261202T013500Z-security-reviewer-602 2026-12-02T01:35:00Z 0 0.10    # 設計メモの2回目のレビュー：やり直し
agent 20261202T020000Z-qa-60 2026-12-02T02:00:00Z 0 2.00                    # 受入テストの初回（要修正の後でも、qa の最初）：やり直しでない
agent 20261202T030000Z-developer-60 2026-12-02T03:00:00Z 0 8.00             # 実装の初回（要修正の後でも、developer の最初）：やり直しでない
agent 20261202T040000Z-code-reviewer-603 2026-12-02T04:00:00Z 0 1.00        # 実装のPRの初回のレビュー
agent 20261202T050000Z-developer-60 2026-12-02T05:00:00Z 0 3.00             # 実装のPRの要修正（04:30）を受けて直す：やり直し
agent 20261202T053000Z-code-reviewer-603 2026-12-02T05:30:00Z 0 0.50        # 実装のPRの2回目のレビュー：やり直し
# started が数でない記録（算術式で評価されると、中のコマンドが走る）。2回目の developer にして、時刻の比べに入る形にする
d="$A/20261202T060000Z-developer-60"; mkdir -p "$d"
printf 'role=developer\nticket=60\nstarted=HOME[$(touch %s)]\n' "$T/pwned" >"$d/meta"; echo 0 >"$d/exit"; echo '{"total_cost_usd": 0.05}' >"$d/out.json"
out="$("$S" row 60 2>"$T/err60")"; rc=$?
[[ $rc == 0 ]] && ok "終了コード 0" || ng "終了コード $rc"
has "着手は、ラベルとチケットのPRを作った時刻の早いほう（ラベルより前の設計メモ #600）" "| 2026-12-02 08:00 |" "$out"
has "関連として並べた Refs のPR（題に #60 がない）の要修正は往復に数えず、ラベルより前のチケットのPRの要修正は数える" "| 3（コード1・セキュリティ1・臨床安全1） |" "$out"
has "関連として並べた Refs のPRで起動した担当は数えない" "| 10（architect2・code-reviewer2・developer3・qa1・security-reviewer2） |" "$out"
# developer 8.00＋3.00＋0.05、qa 2.00、code-reviewer 1.00＋0.50、architect 1.00＋0.40、security-reviewer 0.20＋0.10
has "使用量はその担当の合計に、役割ごとに足した内訳を多い順に添える（#618）" \
  "| \$16.25（developer \$11.05・qa \$2.00・code-reviewer \$1.50・architect \$1.40・security-reviewer \$0.30） |" "$out"
# やり直し：architect 0.40 ＋ security-reviewer 0.10 ＋ developer 3.00 ＋ code-reviewer 0.50 ＝ 4.00
# （started が数でない developer は、時刻による判定から外し、ほかの developer の判定も変えない）
has "役割ごとの最初の起動（設計メモの要修正の後の受入テスト・実装の初回）はやり直しにしない" "| \$4.00 |" "$out"
[[ ! -e "$T/pwned" ]] && ok "担当の記録の started が数でなくても、中のコマンドを走らせない" || ng "started の中のコマンドが走った"
[[ ! -s "$T/err60" ]] && ok "started が数でなくても、エラーを出さない" || ng "標準エラー：$(cat "$T/err60")"

echo "1c. GitHub に尋ねられなければ止める（0件として記録しない）"
touch "$F/fail-timeline-60"
out="$("$S" row 60 2>&1)"; rc=$?
[[ $rc == 1 && "$out" == *"ラベルの履歴を読めません"* ]] && ok "ラベルの履歴が読めなければ終了コード 1" || ng "ラベルの履歴：rc=$rc $out"
rm -f "$F/fail-timeline-60"; touch "$F/fail-comments-603"
out="$("$S" row 60 2>&1)"; rc=$?
[[ $rc == 1 && "$out" == *"#603 のコメントを読めません"* ]] && ok "PRのコメントが読めなければ終了コード 1" || ng "PRのコメント：rc=$rc $out"
rm -f "$F/fail-comments-603"
jq -n '[range(200) | {number: (1000 + .), body: "#60", mergedAt: null, state: "OPEN", createdAt: "2026-12-02T00:00:00Z", closingIssuesReferences: []}]' >"$F/prs-60.json"
out="$("$S" row 60 2>&1)"; rc=$?
[[ $rc == 1 && "$out" == *"数えきれません"* ]] && ok "PRの検索が上限に達したら終了コード 1" || ng "PRの検索の上限：rc=$rc $out"
# 4（weekly）の期間の担当の合計を変えないよう、#60 の担当の記録を片付ける
rm -rf "$A"/2026120[12]T*-*-60 "$A"/2026120[12]T*-*-60[0-9]

echo "1d. 使用量の内訳：同じ額の並び、動作中の担当、形の違う記録（#618）"
# 担当の記録は 4（weekly）の期間（12-01〜12-07）より前の 11-20 に置き、週次の数字を変えない
issue 65 CLOSED COMPLETED 2026-11-21T00:00:00Z '本文' '[{"body":"【受入条件】全部満たした"}]'
agent 20261120T010000Z-security-reviewer-65 2026-11-20T01:00:00Z 0 1.00
agent 20261120T020000Z-devops-65 2026-11-20T02:00:00Z 0 1.00     # security-reviewer と同じ額：役割の名前の順に並べる
agent 20261120T030000Z-developer-65 2026-11-20T03:00:00Z 0 2.50
# 動作中（終わりの記録も使用量の記録もない）：$0.00 として内訳に並べ、「動作中あり」を付ける
d="$A/20261120T040000Z-code-reviewer-65"; mkdir -p "$d"
printf 'role=code-reviewer\nticket=65\nstarted=%s\n' "$(date -d 2026-11-20T04:00:00Z +%s)" >"$d/meta"
# 役割が決まった形でない（表の区切りの | を含む）：「不明」にまとめる
d="$A/20261120T050000Z-qa-65"; mkdir -p "$d"
printf 'role=x|y\nticket=65\nstarted=%s\n' "$(date -d 2026-11-20T05:00:00Z +%s)" >"$d/meta"; echo 0 >"$d/exit"
echo '{"total_cost_usd": 0.30}' >"$d/out.json"
# 使用量が数でない（改行とタブで、別の役割と額の行を作ろうとする）：使用量の記録がないものとして扱う
d="$A/20261120T060000Z-analyst-65"; mkdir -p "$d"
printf 'role=analyst\nticket=65\nstarted=%s\n' "$(date -d 2026-11-20T06:00:00Z +%s)" >"$d/meta"; echo 0 >"$d/exit"
printf '%s\n' '{"total_cost_usd": "9\nanalyst\t99"}' >"$d/out.json"
out="$("$S" row 65 2>&1)"; rc=$?
[[ $rc == 0 ]] && ok "終了コード 0" || ng "終了コード $rc"
has "同じ額は役割の名前の順、動作中と使用量が数でない担当は \$0.00、形の違う役割は「不明」、動作中ありは内訳の後" \
  "| \$4.80（developer \$2.50・devops \$1.00・security-reviewer \$1.00・不明 \$0.30・analyst \$0.00・code-reviewer \$0.00）（動作中あり） |" "$out"
has "起動した担当の欄も、形の違う役割は「不明」にまとめる" "不明1" "$out"
has "起動した担当の人数は、使用量の記録がない担当も数える" "| 6（" "$out"
lacks "数でない使用量の中の行を、役割や額として読まない" "99" "$out"
[[ "$(tr -cd '|' <<<"$out" | wc -c)" == 13 ]] && ok "内訳を添えても欄の数は見出しと同じ（12）" || ng "欄の数：$(tr -cd '|' <<<"$out" | wc -c)"

echo "2. 受入条件の代わりの読み方と、断る場合"
has "取り込まずに閉じたもの" "取り込まずに閉じた" "$("$S" row 52 2>&1)"
has "チェック欄が全部付いたもの" "全部満たした（チェック欄）" "$("$S" row 53 2>&1)"
has "チェック欄が残っていれば記録なし" "| 記録なし | 0 |" "$("$S" row 54 2>&1)"
has "担当の記録がなければ記録なし" "| 記録なし | 記録なし | 記録なし |" "$("$S" row 54 2>&1)"
out="$("$S" row 501 2>&1)"; rc=$?
[[ $rc == 1 && "$out" == *"チケットではありません"* ]] && ok "PRの番号は断る" || ng "PRの番号：rc=$rc $out"
"$S" row abc >/dev/null 2>&1; [[ $? == 2 ]] && ok "番号でなければ終了コード 2" || ng "番号でないとき"
"$S" row 999 >/dev/null 2>&1; [[ $? == 1 ]] && ok "読めないチケットは終了コード 1" || ng "読めないチケット"

echo "3. 書き込み（record）と数え直し（update）"
M="$T/metrics.md"; export ZERO_METRICS_FILE="$M"
"$S" record 50 >/dev/null 2>&1; [[ $? == 1 ]] && ok "記録のファイルがなければ書かない" || ng "記録のファイルがないとき"
{ echo "# 記録"; echo; sed -n 's/^header=.\(.*\).$/\1/p' "$S"; sed -n 's/^sep=.\(.*\).$/\1/p' "$S"; echo "| #9 | 前からある行 | x | | | | | | | | | 0 |"; } >"$M"
"$S" record 50 52 >/dev/null || ng "record が失敗した"
"$S" record 50 >/dev/null
[[ "$(grep -c '^| #50 |' "$M")" == 1 ]] && ok "同じチケットを書き直しても1行" || ng "#50 の行の数：$(grep -c '^| #50 |' "$M")"
grep -q '^| #9 | 前からある行 |' "$M" && ok "ほかの行は残す" || ng "ほかの行が消えた"
[[ "$(grep -n '^| #' "$M" | cut -d: -f1 | tr '\n' ' ')" == "5 6 7 " ]] && ok "新しい行は末尾に足す" || ng "行の並び：$(cat "$M")"
jq '. + [{"number":73,"body":"取り込み後の不具合：#9、#50"}]' "$F/issues.json" >"$F/i.tmp" && mv "$F/i.tmp" "$F/issues.json"
"$S" update || ng "update が失敗した"
has "update で不具合を数え直す" "| 2（#70・#73） |" "$(grep '^| #50 |' "$M")"
has "update は前からある行も数え直す" "| 前からある行 | x | | | | | | | | | 1（#73） |" "$(grep '^| #9 |' "$M")"
lacks "update はほかの欄を変えない" "記録なし | 記録なし | 記録なし" "$(grep '^| #50 |' "$M")"
has "record は内訳を添えた使用量を書き、update はそれを変えない（#618）" \
  "| \$6.85（developer \$5.00・code-reviewer \$1.60・qa \$0.25） | \$3.85 |" "$(grep '^| #50 |' "$M")"
"$S" record 501 >/dev/null 2>&1; [[ $? == 1 ]] && ok "PRの番号は書かない" || ng "PRの番号を書いた"
grep -q '^| #501 |' "$M" && ng "PRの行ができた" || ok "PRの行はできない"

echo "4. 週次報告の形（weekly）"
R="$T/run-costs.md"; export ZERO_METRICS_RUN_COSTS="$R"
cat >"$R" <<'EOF'
| 開始（日本時間） | 実行方法 | 結果 | 使用量の概算（ドル換算） | 所要 | API時間の合計 | 5時間枠（開始→終了） | 週間枠（開始→終了） |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 2026-11-20 10:00 | ヘッドレス | 成功 | 50 | 1分 | 1分 | 1%→99% | 1%→99% |
| 2026-12-01 10:00 | ヘッドレス | 成功 | 1 | 1分 | 1分 | 10%→20% | 10%→12% |
| 2026-12-01 11:00 | ヘッドレス | 失敗 | 1 | 1分 | 1分 | 記録なし | 記録なし |
| 2026-12-02 10:00 | ヘッドレス | 成功 | 1 | 1分 | 1分 | 20%→70% | 13%→95% |
| 2026-12-03 10:00 | ヘッドレス | 成功 | 1 | 1分 | 1分 | 5%→9% | 0%→5% |
| 2026-12-04 10:00 | ヘッドレス | 成功 | 1 | 1分 | 1分 | 9%→8% | 5%→4% |
| 2026-12-05 10:00 | ヘッドレス | 成功 | 1 | 1分 | 1分 | 8%→10% | 4%→6% |
EOF
# 内訳を添える前の形の行（#618 より前の docs/status/ticket-metrics.md の行）と、内訳を添えた形の行を混ぜる（#50 は record で書いた新しい形）
cat >>"$M" <<'EOF'
| #45 | 前の形の行（動作中あり） | infra・C | 2026-12-01 08:00 | 2026-12-01 10:00 | 2.0時間 | 2（code-reviewer1・devops1） | $3.00（動作中あり） | $1.00 | 0 | 記録なし | 0 |
| #46 | 新しい形の行（動作中あり） | infra・C | 2026-12-01 08:00 | 2026-12-01 10:00 | 2.0時間 | 2（developer1・qa1） | $5.00（developer $3.00・qa $2.00）（動作中あり） | $0.00 | 0 | 記録なし | 0 |
| #47 | 前の形の行 | infra・C | 2026-12-01 08:00 | 2026-12-01 10:00 | 2.0時間 | 1（devops1） | $2.00 | $0.50 | 0 | 記録なし | 0 |
| #48 | 担当の記録のない行 | infra・C | 2026-12-01 08:00 | 2026-12-01 10:00 | 2.0時間 | 記録なし | 記録なし | 記録なし | 0 | 記録なし | 0 |
EOF
out="$("$S" weekly --since 2026-12-01 --until 2026-12-07 2>&1)"; rc=$?
[[ $rc == 0 ]] && ok "終了コード 0" || ng "終了コード $rc"
has "期間に取り込んだチケットを載せる" "| #50 |" "$out"
lacks "期間の外に閉じたチケットは載せない" "| #52 |" "$out"
# 週間枠：10→12（+2）、→13（+1）、→95（+82）、→0（リセット）、→5（+5）、→5、→4（揺れ）、→4、→6（+2）＝92
has "週間枠の期間の消費は、増分の合計（リセットは足し、2ポイント以内の下がりは揺れとして足さない）" "期間に使った分 約92%" "$out"
has "週間枠の最後の値" "最後に測った値 6%" "$out"
# 5時間枠：10→20（+10）→20→70（+50）→5（リセット、+5）→9（+4）→9→8（揺れ）→8→10（+2）＝71
has "5時間枠の期間の消費と最大" "期間に使った分 約71%、測った値の最大 70%" "$out"
# ドル換算：PMの周 5（期間の外の 50 は数えない）、担当は期間に起動した全員 2+1+0.5+3+0.25+0.1+9+4＝19.85
has "ドル換算は補足（PMの周と担当）" "PMの周 \$6.00（6周）、担当 \$19.85（8人）" "$out"
# 週間枠の目安：92 ÷ (6 + 19.85) × 6.85 ＝ 24.4
has "チケットの週間枠の目安" "| 約24.4% |" "$out"
has "使用量とやり直しを並べる" "\$6.85（うちやり直し \$3.85）" "$out"
has "weekly も不具合を数え直した後の値を出す" "2（#70・#73）" "$out"
# 前の形と新しい形の行が混ざっても、どちらも合計から週間枠の目安を出し、合計と「動作中あり」とやり直しを並べる（#618）
# 週間枠の目安：92 ÷ 25.85 ＝ 3.5590 を掛ける（3.00 → 10.7、5.00 → 17.8、2.00 → 7.1）
has "前の形の行（動作中あり）も今までどおり読む" "| 約10.7% | \$3.00（動作中あり）（うちやり直し \$1.00） |" "$out"
has "新しい形の行（動作中あり）は、合計と「動作中あり」だけを出す" "| 約17.8% | \$5.00（動作中あり）（うちやり直し \$0.00） |" "$out"
has "前の形の行も今までどおり読む" "| 約7.1% | \$2.00（うちやり直し \$0.50） |" "$out"
has "担当の記録のない行は記録なしのまま" "| - | 記録なし |" "$out"
lacks "チケットごとの表には役割の内訳を出さない（新しい形の行 #46）" "developer \$3.00" "$out"
lacks "チケットごとの表には役割の内訳を出さない（record で書いた #50）" "developer \$5.00" "$out"
has "weekly の数え直しの後も、前の形の行はそのまま" "| \$3.00（動作中あり） | \$1.00 | 0 | 記録なし | 0 |" "$(grep '^| #45 |' "$M")"
has "weekly の数え直しの後も、新しい形の行の内訳はそのまま" "| \$5.00（developer \$3.00・qa \$2.00）（動作中あり） | \$0.00 |" "$(grep '^| #46 |' "$M")"
# 役割ごとの使用量（期間に起動した担当）：developer 2＋3＋9＋4、code-reviewer 1＋0.5＋0.1、qa 0.25。1回あたり＝合計÷回数
roles_tbl='| 役割 | 起動の回数 | 使用量の合計 | 1回あたり |
| --- | --- | --- | --- |
| developer | 4 | $18.00 | $4.50 |
| code-reviewer | 3 | $1.60 | $0.53 |
| qa | 1 | $0.25 | $0.25 |
| 計 | 8 | $19.85 | $2.48 |'
has "期間の役割ごとの使用量の合計と1回あたりを、使用量の多い順に並べる（#618）" "$roles_tbl" "$out"
has "役割ごとの表の見出し" "#### 役割ごとの使用量（2026-12-01〜2026-12-07 に起動した担当。ドル換算）" "$out"
lacks "期間の外（11-20）に起動した担当は、役割ごとの表に入れない" "| devops |" "$out"
lacks "使用量の記録がない担当がいなければ、その注記は出さない" "使用量の記録がない担当" "$out"
out="$("$S" weekly --since 2026-12-02 --until 2026-12-07 2>&1)"
lacks "期間の前に取り込んだチケットは載せない" "| #50 |" "$out"
has "載せるチケットがなければ「なし」" "| なし |" "$out"
has "期間に使用量の記録がある担当がいなければ、役割ごとの表の代わりにそう書く" "使用量の記録がある担当はいない。" "$out"
lacks "役割ごとの表を出さないときは、見出しの行も出さない" "| 役割 |" "$out"
"$S" weekly --since 12/01 >/dev/null 2>&1; [[ $? == 2 ]] && ok "日付の形が違えば終了コード 2" || ng "日付の形"

echo "4b. 使用量の記録がない担当は、役割ごとの表に入れず、人数だけを添える（#618）"
# 動作中（終わりの記録も使用量の記録もない）
d="$A/20261203T000000Z-ux-designer-99"; mkdir -p "$d"
printf 'role=ux-designer\nticket=99\nstarted=%s\n' "$(date -d 2026-12-03T00:00:00Z +%s)" >"$d/meta"
# 時間切れで止められ、out.json が空（scripts/agents.sh は result の行がないと out.json を空にする）
agent 20261203T010000Z-devops-98 2026-12-03T01:00:00Z 124 0; : >"$A/20261203T010000Z-devops-98/out.json"
# 使用量が数でない（改行とタブで、qa の行を足そうとする）
agent 20261203T020000Z-qa-97 2026-12-03T02:00:00Z 0 0
printf '%s\n' '{"total_cost_usd": "9\nqa\t99"}' >"$A/20261203T020000Z-qa-97/out.json"
out="$("$S" weekly --since 2026-12-01 --until 2026-12-07 2>&1)"; rc=$?
[[ $rc == 0 ]] && ok "終了コード 0" || ng "終了コード $rc"
has "使用量の記録がない担当は、役割ごとの回数にも1回あたりにも入れない" "$roles_tbl" "$out"
has "使用量の記録がない担当の人数を添える" "使用量の記録がない担当（動作中、途中で止めた、など）3人は、この表に入れていない" "$out"
has "補足の担当の人数には、使用量の記録がない担当も入る" "担当 \$19.85（11人）" "$out"
lacks "使用量の記録がない役割の行は出さない" "| ux-designer |" "$out"

echo "5. PRの本文が大きいチケット（1つの引数の上限 128KB を超える。#1291）"
issue 66 CLOSED COMPLETED 2026-12-10T05:00:00Z '本文' '[]'
cat >"$F/timeline-66.json" <<'EOF'
[{"event":"labeled","label":{"name":"status:in-progress"},"created_at":"2026-12-10T00:00:00Z"}]
EOF
jq -n '[{number: 660, title: "実装（#66）", body: ("Closes #66\n" + ("x" * 300000)), mergedAt: "2026-12-10T05:00:00Z",
  state: "MERGED", createdAt: "2026-12-10T01:00:00Z", closingIssuesReferences: [{number: 66}]}]' >"$F/prs-66.json"
out="$("$S" row 66 2>"$T/err66")"; rc=$?
[[ $rc == 0 ]] && ok "終了コード 0" || ng "終了コード $rc"
has "着手・取り込み・所要が出る" "| 2026-12-10 09:00 | 2026-12-10 14:00 | 5.0時間 |" "$out"
[[ ! -s "$T/err66" ]] && ok "エラーを出さない" || ng "標準エラー：$(cat "$T/err66")"

echo "6. 途中の jq が失敗したら、行を書かずに止まる（#1291）"
# N 回目の jq だけを失敗させる偽の jq。N を1から順に増やし、全部の呼び出しを1つずつ落とす。
# 担当の記録を読む jq（失敗は「記録なし」として扱う）が混ざらないように、担当の記録のない HOME で動かす
real_jq="$(command -v jq)"
mkdir -p "$T/badjq" "$T/nohome"
cat >"$T/badjq/jq" <<EOF
#!/usr/bin/env bash
c=\$(( \$(cat "$T/jqcount") + 1 )); echo "\$c" >"$T/jqcount"
[[ \$c == "\$ZT_JQ_FAIL_AT" ]] && exit 5
exec "$real_jq" "\$@"
EOF
chmod +x "$T/badjq/jq"
# break_each <説明> <ticket-metrics.sh の引数>...
break_each() {
  local label=$1 i=0 rc bad="" before; shift
  before="$(cat "$M")"
  while (( i < 100 )); do
    i=$(( i + 1 )); echo 0 >"$T/jqcount"
    HOME="$T/nohome" PATH="$T/badjq:$PATH" ZT_JQ_FAIL_AT=$i "$S" "$@" >/dev/null 2>&1; rc=$?
    (( $(cat "$T/jqcount") >= i )) || break   # i 回目の jq はなかった＝全部落とし終えた
    [[ $rc != 0 && "$(cat "$M")" == "$before" ]] || bad+=" ${i}回目(rc=$rc)"
    printf '%s\n' "$before" >"$M"
  done
  printf '%s\n' "$before" >"$M"
  if (( i > 1 && i < 100 )) && [[ -z "$bad" ]]; then ok "$label（$(( i - 1 ))回の呼び出し）"; else ng "$label：$bad（i=$i）"; fi
}
break_each "record：PRとコメントのあるチケット" record 50
break_each "record：受入条件をチェック欄から読むチケット" record 54
break_each "update" update

echo
echo "通った ${pass}、通らなかった ${fail}"
(( fail == 0 ))
