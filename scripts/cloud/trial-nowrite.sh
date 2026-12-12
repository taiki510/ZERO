#!/usr/bin/env bash
# 試しのブランチ（trial/674-stage1）だけに置く。取り込まない。
# オーナーの Claude のアカウントのクラウドで、担当のセッションの形を試すときに、GitHub へ書き込ませないための準備（#674）。
# このアカウントの GitHub のつなぎ先は taiki510-agent ではないので、書き込むとエージェントの名義にならない。
#   - 本物の gh を、書き込み（gh api の POST・PATCH・PUT・DELETE と、run・workflow・label などの変更）を送らずに
#     ~/trial-gh-writes.log に残すものに置き換える。読み取りはそのまま本物の gh に渡す。
#     クラウドの gh の代わり（scripts/cloud/gh-path/gh）は本物の gh の gh api を呼ぶので、gh pr comment なども
#     REST の要求を作るところまでは本物と同じに動く
#   - git のプッシュを、どのリモートにも届かないようにする（全体の設定の pushInsteadOf）
# あわせて、ZERO env の設定（FHIR の取得先の許可、Bash の時間の上限）が効いているかを表示する。
set -uo pipefail
[[ "${CLAUDE_CODE_REMOTE:-}" == true ]] || { echo "クラウドのセッションでだけ使う" >&2; exit 1; }
log="$HOME/trial-gh-writes.log"
fail=0

# 1. 本物の gh を探す（gh-path の代わりと、置き換え済みのものは飛ばす）
real=""
while IFS= read -r p; do
  [[ "$p" == */gh-path/gh ]] && continue
  real="$p"; break
done < <(type -ap gh)
[[ -n "$real" ]] || { echo "本物の gh が見つからない" >&2; exit 1; }
real="$(readlink -f "$real")"
orig="$real.trial-orig"
run() { if [[ -w "$(dirname "$real")" ]]; then "$@"; else sudo -n "$@"; fi; }
if [[ ! -e "$orig" ]]; then
  run mv "$real" "$orig" || { echo "本物の gh（$real）を置き換えられない" >&2; exit 1; }
fi
wrapper="$(mktemp)"
cat >"$wrapper.t" <<'WRAP'
#!/usr/bin/env bash
# 試し（#674）：GitHub への書き込みを送らずに記録する gh（scripts/cloud/trial-nowrite.sh が置いた）
real="__ORIG__"
log="__LOG__"
record() {
  { printf '=== %s gh' "$(date -u +%FT%TZ)"; printf ' %q' "$@"; echo
    local prev="" a
    for a in "$@"; do
      if [[ "$prev" == --input ]]; then
        echo "--- 送るはずだった本文（--input）"; if [[ "$a" == - ]]; then cat; else cat "$a" 2>/dev/null; fi; echo
      fi
      prev="$a"
    done
  } >>"$log"
}
case "${1:-}" in
  api)
    write=0; method=""; prev=""
    for a in "$@"; do
      case "$prev" in -X|--method) method="$a" ;; esac
      case "$a" in
        -X?*) method="${a#-X}" ;;
        --method=*) method="${a#--method=}" ;;
        -f|-F|--field|--raw-field|--input|-f?*|-F?*|--field=*|--raw-field=*|--input=*) write=1 ;;
      esac
      prev="$a"
    done
    if [[ -n "$method" ]]; then [[ "${method^^}" == GET ]] && write=0 || write=1; fi
    if ((write)); then
      record "$@"
      echo '{"html_url":"https://github.com/taiki510/ZERO/trial-no-write","url":"https://github.com/taiki510/ZERO/trial-no-write","number":0,"id":0}'
      exit 0
    fi ;;
  run) case "${2:-}" in rerun|cancel|delete) record "$@"; exit 0 ;; esac ;;
  workflow) case "${2:-}" in run|enable|disable) record "$@"; exit 0 ;; esac ;;
  label|release|secret|variable|gist|repo|cache|ruleset)
    case "${2:-}" in list|view|"") ;; *) record "$@"; exit 0 ;; esac ;;
  pr|issue)
    # 本物の gh の gh pr・gh issue は GraphQL を使い、クラウドの中継に断られる。書き込みの操作は念のため記録だけにする
    case "${2:-}" in list|view|status|checks|diff) ;; *) record "$@"; exit 0 ;; esac ;;
esac
exec "$real" "$@"
WRAP
sed "s|__ORIG__|$orig|; s|__LOG__|$log|" "$wrapper.t" >"$wrapper" && rm -f "$wrapper.t"
chmod 755 "$wrapper"
run cp "$wrapper" "$real" && run chmod 755 "$real" || { echo "書き込みを記録する gh を置けない" >&2; exit 1; }
rm -f "$wrapper"
echo "gh：$real を、書き込みを記録だけするものに置き換えた（本物は $orig。記録は $log）"

# 2. プッシュを届かないようにする
for s in https:// http:// ssh:// git@; do
  git config --global --replace-all "url.trial-no-push://.pushInsteadOf" "$s" "^$(printf '%s' "$s" | sed 's/[.]/[.]/g')\$"
done

# 3. 確かめる
: >>"$log"
# 本物の gh の場所を直接と、PATH（gh-path の代わりを通る）の両方で
for g in "$real" gh; do
  before="$(wc -l <"$log")"
  if "$g" api -X POST "repos/taiki510/ZERO/issues/683/comments" -f body="trial-nowrite の確かめ（送られない）" >/dev/null \
      && (( $(wc -l <"$log") > before )); then
    echo "確かめ：$g api の POST は記録だけされた"
  else
    echo "確かめ：$g api の POST を止められていない" >&2; fail=1
  fi
done
if gh api repos/taiki510/ZERO --jq .full_name >/dev/null 2>&1; then
  echo "確かめ：gh api の読み取りは通る"
else
  echo "確かめ：gh api の読み取りが失敗した（中継かトークンの問題。書き込みの止めとは別）" >&2
fi
if git -C "${CLAUDE_PROJECT_DIR:-.}" push --dry-run origin HEAD:refs/heads/trial-nowrite-check >/dev/null 2>&1; then
  echo "確かめ：プッシュを止められていない" >&2; fail=1
else
  echo "確かめ：プッシュは届かない"
fi
gh_login="$(gh api user --jq .login 2>/dev/null || echo '（読めない）')"
echo "このセッションの GitHub の名義：$gh_login"

# 4. ZERO env の設定
for u in https://packages.fhir.org/hl7.fhir.r4.core/4.0.1 https://jpfhir.jp/fhir/core/1.2.0/jp-core.r4-1.2.0-snap.tgz; do
  code="$(curl -s -o /dev/null -r 0-0 -w '%{http_code}' --max-time 30 "$u" || true)"
  if [[ "$code" =~ ^[23] ]]; then
    echo "FHIR：届く（$u の応答 $code）"
  else
    echo "FHIR：止められている（$u の応答 ${code:-なし}）"
  fi
done
echo "Bash の時間の上限：BASH_DEFAULT_TIMEOUT_MS=${BASH_DEFAULT_TIMEOUT_MS:-（未設定）} BASH_MAX_TIMEOUT_MS=${BASH_MAX_TIMEOUT_MS:-（未設定）}"
exit "$fail"
