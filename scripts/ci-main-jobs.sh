#!/usr/bin/env bash
# main へのプッシュのCIで、流すジョブを決める（#1031。設計は docs/specs/ci-verify-dedup.md）。ci.yml の changes のジョブが使う。
# 関門のファイル（scripts/protected-paths.regex）。
#
# 取り込みの検査は、PRの最後のコミットでCIが通ったことを求めている。取り込んだ main の中身が、PRのCIが試した中身（試しの
# 取り込み）と同じなら、もう一度流しても同じものを同じ手順で確かめるだけになる。そこで、ジョブごとに次のどちらかなら流さない。
#   1. 変わっていない：最後にCIが通った main から今の main までの差が、そのジョブに関係しない（scripts/ci-select-jobs.sh の規則）。
#      比べる相手は1つ前の main でなく「最後に通った main」なので、落ちたまま・取り消されたままの変更は、通るまで次の回に引き継がれる
#   2. PRで確かめた：中身の印（下の content_key）が同じPRのCIが通っていて、その中でそのジョブが実際に流れて通っている
#      （PRで飛ばしたジョブは、確かめたことにしない）
# 迷ったら流す側に倒す。印・差・GitHub の答えのどれかが読めなければ、その分は流す。毎日1回の実行（schedule）は、いつもすべて流す。
#
# 使い方（リポジトリの作業コピーの中で）
#   scripts/ci-main-jobs.sh key
#       HEAD の中身の印（40桁の16進数）を出す。PRのCIは、これを名前に入れた成果物（ci-key-<印>）を置く
#   GH_TOKEN=… GITHUB_REPOSITORY=<所有者/名前> scripts/ci-main-jobs.sh select <イベント名>
#       流すジョブを、scripts/ci-select-jobs.sh と同じ形で標準出力に出す。理由は標準エラーに書く
# 終了コード：0、2（使い方の誤り）。key は、印を作れなければ 1
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
jobs_all="backend frontend e2e container_job ops"

# ジョブの表示名の頭（ci.yml の name:）。scripts/test-ci-main-jobs.sh が ci.yml と照らす
job_name() {
  case "$1" in
    backend) echo "バックエンド（" ;;
    frontend) echo "画面（" ;;
    e2e) echo "画面の通し試験（" ;;
    container_job) echo "コンテナ（" ;;
    ops) echo "運用のスクリプト（" ;;
  esac
}

# 中身の印：追跡しているファイルの、種類・中身のハッシュ・名前の一覧から作る。除くのは、PMが main に直接書く記録
# （docs/status/ と docs/process/lessons.md）だけ。どのジョブも読まず、ほぼ毎周変わるので、入れると同じものがなくなる
content_key() {
  local list
  list="$(git ls-tree -r --full-tree HEAD 2>/dev/null | grep -vE $'\t(docs/status/|docs/process/lessons\\.md$)')" || return 1
  [[ -n "$list" ]] || return 1
  printf '%s\n' "$list" | git hash-object --stdin 2>/dev/null
}

need_backend=true; need_frontend=true; need_e2e=true; need_container_job=true; need_ops=true
emit() {
  local j v
  for j in $jobs_all; do v="need_$j"; echo "$j=${!v}"; done
  echo "acceptance=false"
  exit 0
}

case "${1:-}" in
  key) (( $# == 1 )) || exit 2; content_key; exit ;;
  select) (( $# == 2 )) || exit 2 ;;
  *) echo "使い方: $0 key | select <イベント名>" >&2; exit 2 ;;
esac
if [[ "$2" != push ]]; then echo "すべて流す：イベントが push でない（$2）" >&2; emit; fi
repo="${GITHUB_REPOSITORY:-}"
api() { timeout 60 gh api "repos/$repo/$1" 2>/dev/null; }

# 1. 最後にCIが通った main からの差
since_green() {
  local green files sel j
  green="$(api 'actions/workflows/ci.yml/runs?branch=main&status=success&per_page=50' \
    | jq -r '[.workflow_runs[] | select(.event == "push" or .event == "schedule")][0].head_sha // empty')"
  [[ "$green" =~ ^[0-9a-f]{40}$ ]] || { echo "最後にCIが通った main が分からない" >&2; return; }
  git cat-file -e "$green^{commit}" 2>/dev/null || git fetch -q --no-tags --depth=1 origin "$green" 2>/dev/null
  files="$(git -c core.quotePath=false diff --no-renames --no-relative --name-only "$green" HEAD 2>/dev/null)" \
    || { echo "最後にCIが通った main（${green:0:7}）との差を取れない" >&2; return; }
  echo "最後にCIが通った main（${green:0:7}）からの差で選ぶ" >&2
  sel="$(printf '%s\n' "$files" | "$here/ci-select-jobs.sh" pull_request main --files)" || return
  for j in $jobs_all; do
    if grep -qx "$j=false" <<<"$sel"; then printf -v "need_$j" false; fi
  done
}

# 2. 同じ中身を確かめたPRのCI
proven_by_pr() {
  local key ids id run jobs j
  key="$(content_key)" && [[ "$key" =~ ^[0-9a-f]{40}$ ]] || { echo "中身の印を作れない" >&2; return; }
  # 別のリポジトリ（フォーク）からのPRが置いた印は使わない
  ids="$(api "actions/artifacts?name=ci-key-$key&per_page=20" \
    | jq -r '.artifacts[].workflow_run | select(.head_repository_id == .repository_id) | .id')"
  [[ -n "$ids" ]] || { echo "同じ中身を試したPRのCIはない（印 ${key:0:12}）" >&2; return; }
  while IFS= read -r id; do
    [[ "$id" =~ ^[0-9]+$ ]] || continue
    run="$(api "actions/runs/$id")"
    jq -e '.event == "pull_request" and .conclusion == "success" and .path == ".github/workflows/ci.yml"' >/dev/null 2>&1 <<<"$run" || continue
    jobs="$(api "actions/runs/$id/jobs?per_page=100")"
    echo "同じ中身を試して通ったPRのCI：https://github.com/$repo/actions/runs/$id" >&2
    for j in $jobs_all; do
      # その名前のジョブが1つ以上あり、すべて通っている（飛ばしたものは skipped なので当たらない）
      if jq -e --arg n "$(job_name "$j")" '[.jobs[] | select(.name | startswith($n)) | .conclusion] | length > 0 and all(. == "success")' \
          >/dev/null 2>&1 <<<"$jobs"; then
        printf -v "need_$j" false
        echo "  $j：このPRのCIで流れて通っている" >&2
      fi
    done
  done <<<"$ids"
}

since_green
proven_by_pr
emit
