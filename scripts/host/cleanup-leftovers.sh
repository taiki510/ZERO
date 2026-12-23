#!/usr/bin/env bash
# 作業 VM の残りものを片付ける（#812）。既定では消すものの一覧を出すだけで、何も消さない。--apply を付けたときだけ消す。
#
#   1. 途中で止められた試験の DB：共用の開発用 DB（deploy/compose.yaml の db。コンテナ zero-db-1）に残った
#      zero_test_<32桁>・zero_test_template_<32桁>（tests/Zero.Api.Tests/TestDatabase.cs が作る名前）
#   2. 使っていない Docker のボリューム：どのコンテナ（止まっているものを含む）にも付いていないもの。
#      ほとんどは CI のバックエンドのジョブの DB（サービスのコンテナ）が残した名前のないボリューム
#   3. ビルドのキャッシュ：しばらく使っていないもの（docker buildx prune --filter until=…）
#
# 動いている試験・担当・CI のものに触れないための決まり（抜け道の考え方は docs/process/gate-details.md の「残りものの片付け」）：
#   - 試験の DB：名前が上の形にちょうど合い、接続が1本もなく、作られてから ZERO_CLEANUP_DB_MIN_AGE_HOURS（既定6）時間以上
#     たったものだけ。試験の DB は試験1件（ひな形は試験の処理1回）の間だけ使うもので、担当の終わりのフック（60分）や
#     CI のバックエンドのジョブ（上限23分。#1054）より長く生きることはない。作られた時刻は DB のフォルダの PG_VERSION の更新時刻で見る
#     （CREATE DATABASE が書く。読めなければ消さない）。消すときは WITH (FORCE) を付けない（接続があれば PostgreSQL が断る）
#   - ボリューム：どのコンテナにも付いていない（dangling）うえに、作られてから ZERO_CLEANUP_VOLUME_MIN_AGE_HOURS（既定24）
#     時間以上たったものだけ。共用の開発用 DB の compose（プロジェクト名 zero）のボリュームは、付いていなくても消さない
#     （コンテナを作り直している間に消すと、開発用 DB の中身がなくなるため）。使っているボリュームは docker が消すのを断る
#   - ビルドのキャッシュ：ZERO_CLEANUP_BUILD_CACHE_DAYS（既定3）日より長く使っていないものだけ（最後に使った時刻で見る）。ビルドの途中で使っている
#     ものは BuildKit が消さない
#
# 使い方：scripts/host/cleanup-leftovers.sh [--apply] [db|volumes|build-cache …]
#   種類を書かなければ3つとも。終了コード：0 成功、1 失敗（一部を確かめられなかった・消せなかった）、2 使い方の誤り
# PM の周（scripts/pm-cycle.sh）が1時間に1回、裏で --apply を付けて動かす（記録は ~/.local/state/zero/cleanup-leftovers.log）。
#
# 設定（環境変数）
#   ZERO_CLEANUP_DB_CONTAINER          開発用 DB のコンテナ（既定 zero-db-1）
#   ZERO_CLEANUP_DB_USER               開発用 DB の管理用の利用者（既定 zero。deploy/compose.yaml）
#   ZERO_CLEANUP_DB_MIN_AGE_HOURS      試験の DB を残りものとみなすまでの時間（既定 6。1以上の整数）
#   ZERO_CLEANUP_VOLUME_MIN_AGE_HOURS  ボリュームを残りものとみなすまでの時間（既定 24。1以上の整数）
#   ZERO_CLEANUP_BUILD_CACHE_DAYS      ビルドのキャッシュを残りものとみなすまでの日数（既定 3。1以上の整数）
#   ZERO_CLEANUP_TIME_LIMIT            試験の DB を消すのに使う時間の上限（秒。既定 900）。残りは次の回に消す
set -uo pipefail

apply=0
kinds=()
for a in "$@"; do
  case "$a" in
    --apply) apply=1 ;;
    db | volumes | build-cache) kinds+=("$a") ;;
    *) echo "使い方：$0 [--apply] [db|volumes|build-cache …]" >&2; exit 2 ;;
  esac
done
(( ${#kinds[@]} )) || kinds=(db volumes build-cache)

container="${ZERO_CLEANUP_DB_CONTAINER:-zero-db-1}"
db_user="${ZERO_CLEANUP_DB_USER:-zero}"
db_age="${ZERO_CLEANUP_DB_MIN_AGE_HOURS:-6}"
vol_age="${ZERO_CLEANUP_VOLUME_MIN_AGE_HOURS:-24}"
cache_days="${ZERO_CLEANUP_BUILD_CACHE_DAYS:-3}"
time_limit="${ZERO_CLEANUP_TIME_LIMIT:-900}"
for v in db_age vol_age cache_days time_limit; do
  [[ "${!v}" =~ ^[1-9][0-9]*$ ]] || { echo "cleanup: ${v} の値（${!v}）は1以上の整数にしてください" >&2; exit 2; }
done
cache_until="$(( cache_days * 24 ))h"
[[ "$container" =~ ^[A-Za-z0-9][A-Za-z0-9_.-]*$ && "$db_user" =~ ^[a-z_][a-z0-9_]*$ ]] || { echo "cleanup: コンテナ名か利用者名の形が違います" >&2; exit 2; }
for cmd in docker jq; do
  command -v "$cmd" >/dev/null 2>&1 || { echo "cleanup: ${cmd} がありません" >&2; exit 1; }
done

# 同時に2つ動かさない（PM の周が裏で動かしている間に、人が手で動かしたときなど）
state_dir="$HOME/.local/state/zero"
mkdir -p "$state_dir" || exit 1
exec 8>>"$state_dir/cleanup-leftovers.lock" || exit 1
if command -v flock >/dev/null 2>&1 && ! flock -n 8; then
  echo "cleanup: ほかの片付けが動いているため、今回はしません"
  exit 0
fi

rc=0
mode="一覧だけ（消すときは --apply）"
(( apply )) && mode="消す"
echo "== 残りものの片付け：$(date '+%F %T')、${mode} =="

# 試験の DB の名前の形（TestDatabase.cs の zero_test_{Guid:N} と zero_test_template_{Guid:N}）。SQL と bash の両方で確かめる
db_name_re='^zero_test_(template_)?[0-9a-f]{32}$'

psql_dev() { docker exec -i "$container" psql -U "$db_user" -d postgres -AtqX -v ON_ERROR_STOP=1 "$@" 8>&-; }

cleanup_db() {
  echo "-- 1. 試験の DB（コンテナ ${container}。名前の形が合い、接続がなく、作られてから ${db_age}時間以上）"
  if [[ "$(docker inspect -f '{{.State.Running}}' "$container" 2>/dev/null)" != true ]]; then
    echo "   開発用 DB のコンテナ（${container}）が動いていないため、確かめません"
    return 0
  fi
  local list
  # 作られた時刻：DB のフォルダの PG_VERSION の更新時刻（CREATE DATABASE が書く）。読めない DB は候補にしない（missing_ok で NULL）
  if ! list="$(psql_dev -F $'\t' <<SQL
SELECT d.datname, pg_database_size(d.oid), floor(extract(epoch FROM now() - f.modification) / 3600)::bigint
FROM pg_database d
CROSS JOIN LATERAL pg_stat_file('base/' || d.oid || '/PG_VERSION', true) AS f
WHERE d.datname ~ '${db_name_re}'
  AND d.dattablespace = (SELECT oid FROM pg_tablespace WHERE spcname = 'pg_default')
  AND f.modification IS NOT NULL
  AND f.modification < now() - interval '${db_age} hours'
  AND NOT EXISTS (SELECT 1 FROM pg_stat_activity a WHERE a.datid = d.oid)
ORDER BY f.modification;
SQL
  )"; then
    echo "   開発用 DB に問い合わせられませんでした" >&2
    return 1
  fi
  local names=() total=0 name size age
  while IFS=$'\t' read -r name size age; do
    [[ -n "$name" ]] || continue
    [[ "$name" =~ $db_name_re && "$size" =~ ^[0-9]+$ ]] || { echo "   想定しない行を読み飛ばします：${name}" >&2; continue; }
    names+=("$name"); total=$(( total + size ))
    printf '   %s\t%s MB\t%s時間前\n' "$name" "$(( size / 1048576 ))" "$age"
  done <<<"$list"
  echo "   合計 ${#names[@]}個、$(( total / 1048576 )) MB"
  (( apply && ${#names[@]} )) || return 0
  # WITH (FORCE) を付けない：一覧の後に接続した試験があれば、PostgreSQL が断り、その DB は残る（その行だけ失敗して続ける）。
  # DROP DATABASE は1文ずつ（トランザクションの中では動かない）。時間の上限を過ぎたら、残りは次の回に回す
  local dropped=0 failed=0 deadline=$(( SECONDS + time_limit ))
  for name in "${names[@]}"; do
    if (( SECONDS >= deadline )); then
      echo "   時間の上限（${time_limit}秒）に達したため、残り $(( ${#names[@]} - dropped - failed ))個は次の回に消します"
      break
    fi
    if psql_dev -c "DROP DATABASE IF EXISTS \"${name}\"" >/dev/null 2>&1; then
      dropped=$(( dropped + 1 ))
    else
      failed=$(( failed + 1 )); echo "   消せませんでした（接続があるなど）：${name}"
    fi
  done
  echo "   消した ${dropped}個、消せなかった ${failed}個"
  return 0
}

cleanup_volumes() {
  echo "-- 2. Docker のボリューム（どのコンテナにも付いていない、作られてから ${vol_age}時間以上、開発用 DB の compose のものを除く）"
  local ids info name created project now cutoff epoch names=()
  if ! ids="$(docker volume ls -q --filter dangling=true 2>/dev/null)"; then
    echo "   ボリュームの一覧を読めませんでした" >&2; return 1
  fi
  now=$(date +%s); cutoff=$(( now - vol_age * 3600 ))
  [[ -n "$ids" ]] || { echo "   合計 0個"; return 0; }
  # 一覧の後に消えたボリュームがあると inspect は失敗で終わるが、ほかのものは出すので、終了コードでは止めない
  info="$(xargs docker volume inspect --format '{{.Name}}	{{.CreatedAt}}	{{index .Labels "com.docker.compose.project"}}' <<<"$ids" 2>/dev/null)"
  [[ -n "$info" ]] || { echo "   ボリュームの中身を読めませんでした" >&2; return 1; }
  while IFS=$'\t' read -r name created project; do
    [[ -n "$name" ]] || continue
    [[ "$project" == zero ]] && continue
    epoch="$(date -d "$created" +%s 2>/dev/null)" || continue
    (( epoch <= cutoff )) || continue
    names+=("$name")
    printf '   %s\t作成 %s%s\n' "$name" "${created%%.*}" "${project:+	compose: ${project}}"
  done <<<"$info"
  echo "   合計 ${#names[@]}個（大きさは docker system df の Local Volumes の RECLAIMABLE で見る）"
  (( apply && ${#names[@]} )) || return 0
  # docker volume rm は、一覧の後にコンテナに付けられたボリュームを断る（in use）。断られたものは残して続ける
  local removed
  removed="$(printf '%s\n' "${names[@]}" | xargs -n 50 docker volume rm 2>/dev/null | grep -c .)"
  echo "   消した ${removed}個、消せなかった $(( ${#names[@]} - removed ))個"
  return 0
}

cleanup_build_cache() {
  echo "-- 3. ビルドのキャッシュ（${cache_days}日より長く使っていないもの）"
  local out list
  # docker buildx du は until の絞り込みを効かせない（2026-12-16、buildx 0.39 で、数分前に使ったものも出た）ので、
  # 最後に使った時刻（LastUsedAt。「6 days ago」のような人向けの書き方）で、ここで絞る。消すのは BuildKit の prune の
  # until（最後に使った時刻で判断する）で、一覧はその見込み。日の単位で丸めるので、境目の1日分は一覧と食い違いうる
  if ! out="$(docker buildx du --format json 2>&1)"; then
    echo "   キャッシュの一覧を読めませんでした：${out}" >&2; return 1
  fi
  list="$(jq -r --argjson d "$cache_days" '
      select(.Reclaimable == true)
      | select((.LastUsedAt // "") | test("^([0-9]+) days ago$") and (capture("^(?<n>[0-9]+)") .n | tonumber) >= $d
               or test("(weeks|months|years) ago$"))
      | "\(.ID)\t\(.Size)\t最後に使ったのは \(.LastUsedAt)"' <<<"$out" 2>/dev/null)" || {
    echo "   キャッシュの一覧を読めませんでした（jq）" >&2; return 1; }
  [[ -n "$list" ]] && sed 's/^/   /' <<<"$list"
  echo "   合計 $(grep -c . <<<"$list")個（大きさの合計は docker system df の Build Cache の RECLAIMABLE で見る）"
  (( apply )) || return 0
  if ! out="$(docker buildx prune -f --filter "until=${cache_until}" 2>&1)"; then
    echo "   キャッシュを消せませんでした：${out}" >&2; return 1
  fi
  echo "   $(tail -n 1 <<<"$out")"
  return 0
}

for k in "${kinds[@]}"; do
  case "$k" in
    db) cleanup_db || rc=1 ;;
    volumes) cleanup_volumes || rc=1 ;;
    build-cache) cleanup_build_cache || rc=1 ;;
  esac
done
docker system df 2>/dev/null | sed 's/^/   /'
exit "$rc"
