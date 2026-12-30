#!/usr/bin/env bash
# scripts/ci-main-jobs.sh（main へのプッシュのCIで流すジョブの選び方。#1031）の試験。使い捨てのリポジトリと偽の gh で確かめる。
#   - PRで同じ中身を確かめたジョブと、最後に通った main から関係する変更のないジョブだけを飛ばすこと
#   - 落ちたまま・PRで飛ばしたまま・中身が違う・答えを読めないときは流すこと
#   - 印が、PMの記録だけの違いでは変わらず、ほかのどのファイルの違いでも変わること
#   - ci.yml のジョブの名前と、ci.yml が印を残す名前・渡す答えが、スクリプトと合っていること
# 使い方（bash・git・jq が要る。GitHub には問い合わせない）：scripts/test-ci-main-jobs.sh。CI の ops-scripts と verify.sh で動く。
# 終了コード：すべて通れば 0、1つでも通らなければ 1
set -uo pipefail
src="$(cd "$(dirname "$0")/.." && pwd)"
T="$(mktemp -d)"
trap 'rm -rf "$T"' EXIT
export GIT_CONFIG_NOSYSTEM=1 HOME="$T/home" GITHUB_REPOSITORY=o/r F="$T/f"
mkdir -p "$HOME" "$T/bin" "$F"
pass=0; fail=0
ok() { pass=$((pass + 1)); echo "  通過：$1"; }
ng() { fail=$((fail + 1)); echo "  失敗：$1"; [[ -z "${2:-}" ]] || sed 's/^/      /' <<<"$2"; }

R="$T/repo"; mkdir -p "$R/scripts" "$R/src" "$R/web/src" "$R/docs/status" "$R/docs/process" "$R/docs/specs"
cp "$src/scripts/ci-main-jobs.sh" "$src/scripts/ci-select-jobs.sh" "$R/scripts/"
g() { git -C "$R" -c user.name=t -c user.email=t@example.invalid "$@"; }
for f in src/A.cs web/src/a.ts scripts/x.sh docs/status/STATUS.md docs/process/lessons.md docs/process/workflow.md docs/specs/x.md README.md; do echo 1 >"$R/$f"; done
git init -q -b main "$R"; g add -A; g commit -q -m base; base="$(g rev-parse HEAD)"
# put <ファイル…>：base の上に、それぞれのファイルを変えたコミットを作る
put() { g checkout -q -f --detach "$base"; for f in "$@"; do echo 2 >>"$R/$f"; done; g add -A; g commit -q --allow-empty -m x; }
key() { (cd "$R" && scripts/ci-main-jobs.sh key); }

# 偽の gh：gh api <パス> に、パスの種類ごとのファイルを返す。ファイルがなければ失敗する
cat >"$T/bin/gh" <<'GH'
#!/usr/bin/env bash
[[ "$1" == api ]] || exit 9
case "$2" in
  # 条件（main の、通った実行だけ）を付けずに尋ねたら答えない
  repos/o/r/actions/workflows/ci.yml/runs*) [[ "$2" == *branch=main* && "$2" == *status=success* ]] || exit 9; cat "$F/green.json" ;;
  repos/o/r/actions/artifacts\?name=ci-key-*) k="${2#*name=ci-key-}"; cat "$F/art-${k%%&*}.json" 2>/dev/null || { [[ ! -e "$F/art-broken" ]] && echo '{"artifacts":[]}'; } ;;
  repos/o/r/actions/runs/*/jobs*) i="${2#repos/o/r/actions/runs/}"; cat "$F/jobs-${i%%/*}.json" ;;
  repos/o/r/actions/runs/*) cat "$F/run-${2##*/}.json" ;;
  *) exit 9 ;;
esac
GH
printf '#!/usr/bin/env bash\nshift\nexec "$@"\n' >"$T/bin/timeout"
chmod +x "$T/bin/gh" "$T/bin/timeout"
green() { printf '{"workflow_runs":[{"event":"pull_request","head_sha":"%040d"},{"event":"%s","head_sha":"%s"}]}' 0 "${2:-push}" "$1" >"$F/green.json"; }
# pr_run <ID> <印> <結論> <飛ばしたジョブの頭…>：PRのCIの実行。飛ばしたジョブのほかは通った
pr_run() {
  local id="$1" k="$2" c="$3" n s jobs=""; shift 3
  printf '{"artifacts":[{"workflow_run":{"id":%s,"repository_id":1,"head_repository_id":%s}}]}' "$id" "${HEAD_REPO:-1}" >"$F/art-$k.json"
  printf '{"event":"%s","conclusion":"%s","path":".github/workflows/%s"}' "${EVENT:-pull_request}" "$c" "${WORKFLOW:-ci.yml}" >"$F/run-$id.json"
  for n in "バックエンド（ビルド・テスト 1/9）" "バックエンド（ビルド・テスト 2/9）" "バックエンド（ビルド・テスト 3/9）" "バックエンド（ビルド・テスト 4/9）" "バックエンド（ビルド・テスト 5/9）" "バックエンド（ビルド・テスト 6/9）" "バックエンド（ビルド・テスト 7/9）" "バックエンド（ビルド・テスト 8/9）" "バックエンド（ビルド・テスト 9/9）" "画面（lint）" "画面の通し試験（ブラウザ 1/6）" "画面の通し試験（ブラウザ 2/6）" "画面の通し試験（ブラウザ 3/6）" "画面の通し試験（ブラウザ 4/6）" "画面の通し試験（ブラウザ 5/6）" "画面の通し試験（ブラウザ 6/6）" "運用のスクリプト（偽の claude）" "コンテナ（ビルド）"; do
    s=success; [[ " $* " != *" ${n%%（*} "* ]] || s=skipped
    jobs+="${jobs:+,}{\"name\":\"$n\",\"conclusion\":\"$s\"}"
  done
  echo "{\"jobs\":[$jobs]}" >"$F/jobs-$id.json"
}
reset() { rm -f "$F"/*; green "$base"; }
# want <説明> <流すジョブ> [イベント]
want() {
  local j expected="" got
  for j in backend frontend e2e container_job ops; do
    if [[ " $2 " == *" $j "* ]]; then expected+="$j=true"$'\n'; else expected+="$j=false"$'\n'; fi
  done
  expected+="acceptance=false"
  got="$(cd "$R" && PATH="$T/bin:$PATH" scripts/ci-main-jobs.sh select "${3:-push}" 2>"$T/err")"
  if [[ "$got" == "$expected" ]]; then ok "$1"; else ng "$1" "$got"$'\n'"$(cat "$T/err")"; fi
}
ALL="backend frontend e2e container_job ops"

echo "== PRで同じ中身を確かめたとき"
reset; put src/A.cs scripts/x.sh; pr_run 11 "$(key)" success 画面
want "PRで流れて通ったジョブは流さない" ""
put src/A.cs scripts/x.sh docs/status/STATUS.md docs/process/lessons.md
want "取り込みの後にPMの記録だけが変わっていても、同じ中身とみなす" ""
put src/A.cs web/src/a.ts; pr_run 11 "$(key)" success 画面 コンテナ
want "PRで飛ばしたジョブは、確かめたことにせず流す" "frontend container_job"
put src/A.cs scripts/x.sh web/src/a.ts
want "ほかの変更が混ざって中身が違えば、関係するジョブを流す" "$ALL"
reset; put src/A.cs; pr_run 11 "$(key)" failure
want "PRのCIが落ちていれば、使わない" "backend e2e container_job"
EVENT=push pr_run 11 "$(key)" success
want "PRのCIでない実行の印は、使わない" "backend e2e container_job"
HEAD_REPO=2 pr_run 11 "$(key)" success
want "別のリポジトリ（フォーク）からのPRの印は、使わない" "backend e2e container_job"
WORKFLOW=other.yml pr_run 11 "$(key)" success
want "CIでないワークフローの実行の印は、使わない" "backend e2e container_job"
pr_run 11 "$(key)" success; echo '{"jobs":[]}' >"$F/jobs-11.json"
want "PRのCIにそのジョブが1つもなければ、流す" "backend e2e container_job"
pr_run 11 "$(key)" success; rm "$F/jobs-11.json"
want "PRのCIのジョブを読めなければ、流す" "backend e2e container_job"
pr_run 11 "$(key)" success; sed -i.bak 's|\(3/9）","conclusion":"\)success|\1failure|' "$F/jobs-11.json"
want "バックエンドの9つの組の1つでも通っていなければ、バックエンドを流す" "backend"

echo "== 最後に通った main からの差"
reset; put web/src/a.ts
want "画面だけの変更：バックエンドと運用のスクリプトは流さない" "frontend e2e container_job"
red="$(put src/A.cs; g rev-parse HEAD)"; g checkout -q -f "$red"; echo 2 >>"$R/web/src/a.ts"; g commit -qam y
want "1つ前の main が落ちたままなら、その変更に関係するジョブも流す" "backend frontend e2e container_job"
green "$red" schedule
want "毎日の全件が通った main も、比べる相手に使う" "frontend e2e container_job"

echo "== 読めないとき・決められないとき（流す）"
reset; put web/src/a.ts; rm "$F/green.json"
want "最後に通った main を読めない" "$ALL"
green 1111111111111111111111111111111111111111
want "最後に通った main のコミットを取れない" "$ALL"
echo 'not json' >"$F/green.json"
want "GitHub の答えの形が違う" "$ALL"
reset; : >"$F/art-broken"; want "印を探せない（差では選べる）" "frontend e2e container_job"
reset; g checkout -q -f --detach "$base"; want "最後に通った main と同じコミット（流し直し）" "$ALL"
reset; put src/A.cs; pr_run 11 "$(key)" success
want "毎日の全件（schedule）" "$ALL" schedule
(cd "$R" && scripts/ci-main-jobs.sh >/dev/null 2>&1); rc=$?
if [[ $rc == 2 ]]; then ok "使い方を誤ったら終了コード2"; else ng "使い方を誤ったら終了コード2（実際 $rc）"; fi

echo "== 中身の印"
put; k0="$(key)"
for f in docs/status/STATUS.md docs/process/lessons.md; do put "$f"; if [[ "$(key)" == "$k0" ]]; then ok "$f の違いでは変わらない"; else ng "$f の違いで変わる"; fi; done
for f in src/A.cs web/src/a.ts scripts/x.sh docs/process/workflow.md docs/specs/x.md README.md; do put "$f"; if [[ "$(key)" != "$k0" ]]; then ok "$f の違いで変わる"; else ng "$f が違っても変わらない"; fi; done
g checkout -q -f --detach "$base"; chmod +x "$R/src/A.cs"; g commit -qam mode
if [[ "$(key)" != "$k0" ]]; then ok "実行の印だけの違いでも変わる"; else ng "実行の印だけの違いでは変わらない"; fi

echo "== ci.yml とのつなぎ目"
Y="$src/.github/workflows/ci.yml"
for p in backend:バックエンド frontend:画面 e2e:画面の通し試験 ops-scripts:運用のスクリプト container:コンテナ; do
  name="$(awk -v j="  ${p%%:*}:" '$0 == j {f=1} f && /^    name:/ {sub(/^    name: /, ""); print; exit}' "$Y")"
  if [[ "$name" == "${p#*:}（"* ]] && grep -qF "echo \"${p#*:}（\"" "$src/scripts/ci-main-jobs.sh"; then ok "ジョブ ${p%%:*} の名前が、スクリプトの探す名前と合っている"
  else ng "ジョブ ${p%%:*} の名前（$name）が、スクリプトの探す名前と違う"; fi
done
# shellcheck disable=SC2016
for line in '          name: ci-key-${{ steps.key.outputs.key }}' '          key="$(scripts/ci-main-jobs.sh key)"' \
  '            scripts/ci-main-jobs.sh select "$EVENT" >"$RUNNER_TEMP/ci-select.txt" 2>"$RUNNER_TEMP/ci-select.log"' \
  '    - cron: "23 19 * * *"' "    if: \${{ github.event_name != 'schedule' }}"; do
  if grep -qxF -- "$line" "$Y"; then ok "ci.yml にある：${line#"${line%%[! ]*}"}"; else ng "ci.yml にない：$line"; fi
done
# 毎日の全件では changes が飛ばされるので、!cancelled() がないジョブは一緒に飛ばされる
for j in $ALL; do
  if grep -qF "\${{ !cancelled() && needs.changes.outputs.$j != 'false'" "$Y"; then ok "毎日の全件で $j のジョブが飛ばされない条件がある"; else ng "ci.yml の $j のジョブの条件に !cancelled() がない"; fi
done

echo
echo "通過 $pass 件、失敗 $fail 件"
(( fail == 0 ))
