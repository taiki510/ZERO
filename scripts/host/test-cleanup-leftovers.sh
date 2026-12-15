#!/usr/bin/env bash
# 作業 VM の残りものの片付け（scripts/host/cleanup-leftovers.sh。#812）の試験。偽の docker で、
# 既定では何も消さないこと、--apply のときだけ消すこと、触れてはいけないものを候補にしないことを確かめる。
# 試験の DB の選び方（SQL）は本物の PostgreSQL では確かめない（作業 VM の開発用 DB に一覧だけを出して確かめた。PR #812 の本文）。
# ここでは、SQL が決まりの条件（名前の形・接続なし・作られてからの時間・WITH (FORCE) を付けない）を持つことと、
# 返ってきた行の扱いを確かめる。
set -uo pipefail
src="$(cd "$(dirname "$0")/../.." && pwd)"
S="$src/scripts/host/cleanup-leftovers.sh"
for cmd in jq flock; do
  command -v "$cmd" >/dev/null 2>&1 || { echo "test-cleanup-leftovers: ${cmd} がありません" >&2; exit 1; }
done

T="$(mktemp -d)"
trap 'rm -rf "$T"' EXIT
mkdir -p "$T/bin" "$T/home"
export HOME="$T/home" F="$T"
export PATH="$T/bin:$PATH"
unset ZERO_CLEANUP_DB_CONTAINER ZERO_CLEANUP_DB_USER ZERO_CLEANUP_DB_MIN_AGE_HOURS ZERO_CLEANUP_VOLUME_MIN_AGE_HOURS \
  ZERO_CLEANUP_BUILD_CACHE_DAYS ZERO_CLEANUP_TIME_LIMIT

old="$(date -u -d '-3 days' '+%Y-%m-%dT%H:%M:%SZ')"
new="$(date -u -d '-1 hours' '+%Y-%m-%dT%H:%M:%SZ')"
# 偽の docker：呼ばれ方を docker.log に、psql に渡した SQL を sql.log に残す。
#   開発用 DB の問い合わせには db.tsv を返す。DROP は drop-fail に書いた名前だけ失敗させる
#   使っていないボリューム：anon-old（古い名前なし）、anon-new（新しい）、zero_db-data（開発用 DB の compose。古い）、wt-old（作業コピーの compose。古い）
cat >"$T/bin/docker" <<EOF
#!/usr/bin/env bash
echo "docker \$*" >>"\$F/docker.log"
case "\$1 \$2" in
  "inspect -f") [[ -e "\$F/db-down" ]] && exit 1; echo true ;;
  "exec -i")
    if [[ " \$* " == *" -c "* ]]; then
      sql="\${@: -1}"; echo "\$sql" >>"\$F/drops.log"
      for n in \$(cat "\$F/drop-fail" 2>/dev/null); do [[ "\$sql" == *"\$n"* ]] && exit 1; done
      exit 0
    fi
    cat >>"\$F/sql.log"; cat "\$F/db.tsv" ;;
  "volume ls") printf '%s\n' anon-old anon-new zero_db-data wt-old ;;
  "volume inspect")
    printf 'anon-old\t$old\t\nanon-new\t$new\t\nzero_db-data\t$old\tzero\nwt-old\t$old\tzero-wt-x\n' ;;
  "volume rm") shift 2; printf '%s\n' "\$@" >>"\$F/vol-rm.log"; printf '%s\n' "\$@" ;;
  "buildx du")
    echo '{"ID":"c-old","Reclaimable":true,"Size":"1GB","LastUsedAt":"6 days ago"}'
    echo '{"ID":"c-weeks","Reclaimable":true,"Size":"2GB","LastUsedAt":"3 weeks ago"}'
    echo '{"ID":"c-new","Reclaimable":true,"Size":"3GB","LastUsedAt":"2 hours ago"}'
    echo '{"ID":"c-2d","Reclaimable":true,"Size":"4GB","LastUsedAt":"2 days ago"}'
    echo '{"ID":"c-used","Reclaimable":false,"Size":"5GB","LastUsedAt":"9 days ago"}' ;;
  "buildx prune") echo "Total:	1GB" ;;
  "system df") echo "TYPE TOTAL" ;;
  *) exit 1 ;;
esac
EOF
chmod +x "$T/bin/docker"
a=zero_test_0123456789abcdef0123456789abcdef
b=zero_test_template_fedcba9876543210fedcba9876543210
printf '%s\t%s\t%s\n' "$a" 20971520 50 "$b" 10485760 9 "zero_test_evil\"; DROP DATABASE zero; --" 1 99 >"$T/db.tsv"

fails=0
check() { if eval "$2"; then echo "ok   - $1"; else echo "FAIL - $1"; fails=$((fails + 1)); fi; }
reset() { rm -f "$T"/docker.log "$T"/sql.log "$T"/drops.log "$T"/vol-rm.log "$T"/drop-fail "$T"/db-down; }

# 1. 既定（--apply なし）：一覧を出すだけで、何も消さない
reset
out="$("$S" 2>&1)"; r=$?
check "既定では一覧を出すだけで、DB・ボリューム・キャッシュのどれも消さない" \
  '[[ ! -e "$T/drops.log" && ! -e "$T/vol-rm.log" ]] && ! grep -qE "^docker (buildx prune|volume rm)" "$T/docker.log" && grep -q "一覧だけ" <<<"$out"'
check "試験の DB の一覧に、名前・大きさ・作られてからの時間と合計を出す" \
  'grep -q "$a	20 MB	50時間前" <<<"$out" && grep -q "$b	10 MB	9時間前" <<<"$out" && grep -q "合計 2個、30 MB" <<<"$out"'
check "名前の形が合わない行は、DB から返ってきても候補にしない" '! grep -q "zero_test_evil" <<<"$(grep -v 想定しない <<<"$out")" && grep -q "想定しない行を読み飛ばします" <<<"$out"'
check "SQL は、名前の形・接続がないこと・作られてから6時間以上（既定）を条件にする" \
  'grep -qF "~ '"'"'^zero_test_(template_)?[0-9a-f]{32}\$'"'"'" "$T/sql.log" && grep -q "NOT EXISTS (SELECT 1 FROM pg_stat_activity a WHERE a.datid = d.oid)" "$T/sql.log" && grep -qF "interval '"'"'6 hours'"'"'" "$T/sql.log" && grep -q "PG_VERSION" "$T/sql.log"'
check "ボリュームは、古い・名前なしのものと作業コピーの compose のものを候補にし、新しいもの・開発用 DB の compose のものは候補にしない" \
  'grep -q "anon-old" <<<"$out" && grep -q "wt-old" <<<"$out" && ! grep -q "anon-new" <<<"$out" && ! grep -q "zero_db-data" <<<"$out" && grep -q "合計 2個（大きさ" <<<"$out"'
check "ビルドのキャッシュは、3日（既定）より長く使っていない、消せるものだけを一覧に出す" \
  'grep -q "c-old" <<<"$out" && grep -q "c-weeks" <<<"$out" && ! grep -qE "c-new|c-2d|c-used" <<<"$out" && grep -q "合計 2個（大きさの合計" <<<"$out"'
check "（成功）終了コード0" '[[ $r == 0 ]]'

# 2. --apply：候補だけを消す。DB は WITH (FORCE) を付けずに1つずつ。消せなかった DB は残して続ける
reset
echo "$a" >"$T/drop-fail"
out="$("$S" --apply 2>&1)"; r=$?
check "--apply では、候補の DB を1つずつ消し、WITH (FORCE) を付けない" \
  '[[ $(wc -l <"$T/drops.log") == 2 ]] && grep -qx "DROP DATABASE IF EXISTS \"$b\"" "$T/drops.log" && ! grep -qi force "$T/drops.log"'
check "消せなかった DB（接続があるなど）は残して、ほかを続ける" 'grep -q "消せませんでした（接続があるなど）：$a" <<<"$out" && grep -q "消した 1個、消せなかった 1個" <<<"$out"'
check "--apply では、候補のボリュームだけを消す" '[[ "$(sort "$T/vol-rm.log" | tr "\n" " ")" == "anon-old wt-old " ]]'
check "--apply では、ビルドのキャッシュを「最後に使ってから72時間」で消す" 'grep -qx "docker buildx prune -f --filter until=72h" "$T/docker.log"'

# 3. 種類を絞る・開発用 DB が動いていない・設定の誤り
reset
"$S" --apply volumes >/dev/null 2>&1
check "種類を書けば、その種類だけを扱う" '[[ -e "$T/vol-rm.log" && ! -e "$T/drops.log" ]] && ! grep -q "buildx" "$T/docker.log"'
reset; touch "$T/db-down"
out="$("$S" --apply db 2>&1)"; r=$?
check "開発用 DB のコンテナが動いていなければ、DB は何もしない" '[[ $r == 0 && ! -e "$T/sql.log" && ! -e "$T/drops.log" ]] && grep -q "動いていないため" <<<"$out"'
bad=0
for v in "ZERO_CLEANUP_DB_MIN_AGE_HOURS=0" "ZERO_CLEANUP_DB_MIN_AGE_HOURS=1;x" "ZERO_CLEANUP_VOLUME_MIN_AGE_HOURS=abc" "ZERO_CLEANUP_BUILD_CACHE_DAYS=-1" "ZERO_CLEANUP_DB_CONTAINER=a;b" "ZERO_CLEANUP_DB_USER=x\"y"; do
  reset
  env "$v" "$S" --apply >/dev/null 2>&1; [[ $? == 2 && ! -e "$T/docker.log" ]] || bad=$((bad + 1))
done
"$S" --nonsense >/dev/null 2>&1; [[ $? == 2 ]] || bad=$((bad + 1))
check "設定・引数の誤りは、docker を呼ばずに終了コード2" '[[ $bad == 0 ]]'

# 4. 同時に2つ動かさない
reset
exec 7>>"$HOME/.local/state/zero/cleanup-leftovers.lock" 2>/dev/null || { mkdir -p "$HOME/.local/state/zero"; exec 7>>"$HOME/.local/state/zero/cleanup-leftovers.lock"; }
flock -n 7
out="$("$S" --apply 2>&1)"; r=$?
exec 7>&-
check "ほかの片付けが動いていれば、何もせずに終わる" '[[ $r == 0 && ! -e "$T/docker.log" ]] && grep -q "ほかの片付けが動いている" <<<"$out"'

if (( fails > 0 )); then
  echo "test-cleanup-leftovers: ${fails} 件失敗" >&2
  exit 1
fi
echo "test-cleanup-leftovers: すべて通過"
