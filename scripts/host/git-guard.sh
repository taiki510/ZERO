# shellcheck shell=bash
# 連続運転のスクリプト（scripts/pm-loop.sh・scripts/pm-cycle.sh）が読み込む、git の操作の見張り（ADR-0011、#38・#94）。
# 読み込む前に、repo（作業コピーの絶対パス）と state_dir（状態の置き場）を決めておく。
#
#   g                     作業コピーを読み書きする git の操作。下の外部コマンドを動かさない
#   git_config_ok         git の設定と origin の宛先が、記録した基準から変わっていないか
#   fetch_trusted_origin  origin の main のハッシュを、手元の記録（refs/remotes/origin/main）に頼らずに決める
#   guard_local_commits   手元の main の、origin の main にない変更が、PMの書きかけの場所の下だけか
#
# 結果の説明は guard_reason（理由の文）と guard_items（関係するファイルや項目の一覧）に入れる。
# 外に出す前に、呼ぶ側で無害にする（scripts/pm-loop.sh の safe_name）。

# 作業コピーを読み書きする git の操作。git のフック（.git/hooks や core.hooksPath の先）と、.git/config に
# 置かれた core.fsmonitor のコマンドは動かさない。-c の設定は、git が中から呼ぶ git にも引き継がれる。
# git diff には、呼ぶ側で --no-ext-diff --no-textconv を付ける（diff.external・textconv のコマンドを動かさない）。
# 署名も止める（commit.gpgsign=false と push.gpgSign=false。gpg.program を動かさない）。
# .git/config か利用者の設定に書けるほかの外部コマンド（filter、core.sshCommand、credential.helper、
# remote.*.uploadpack・receivepack、url.*.insteadOf、include.path の先など）は、1項目ずつは止めず、
# git_config_ok で設定の変化を見て止める（ADR-0011）。
g() {
  git -C "$repo" -c core.hooksPath=/dev/null -c core.fsmonitor=false -c commit.gpgsign=false -c push.gpgSign=false "$@"
}
# 通信する git の操作（ls-remote・fetch）。応答を待ち続けないよう、時間の上限をかける
g_net() {
  timeout 120 git -C "$repo" -c core.hooksPath=/dev/null -c core.fsmonitor=false -c commit.gpgsign=false \
    -c push.gpgSign=false "$@"
}

# 基準の置き場（人が設定の変化を確かめて受け入れるときは、guard_config_file を消す）
guard_config_file="$state_dir/pm-loop-git-config"
guard_origin_file="$state_dir/pm-loop-origin-main"
guard_reason=""; guard_note=""
guard_items=()
trusted_origin=""
# fetch_trusted_origin が、今 origin に尋ねたハッシュを使ったなら 1、前に確かめたハッシュで代えたなら 0（#169）
trusted_origin_fresh=0
guard_hash_re='^([0-9a-f]{40}|[0-9a-f]{64})$'

# 設定ファイル1つの指紋。項目を読み、ほかのブランチ（main 以外）の branch.<名前>.* を除いてから計る
#   （gh pr create や git push -u が書く追跡の設定で、毎周止まらないため。スクリプトは main しか扱わない）。
#   ファイルがなければ missing、git が読めなければ、ファイルの中身そのものの指紋
_guard_file_hash() {
  local f=$1 e key tmp
  local -a entries=() kept=()
  if [[ ! -e "$f" ]]; then echo "missing"; return 0; fi
  tmp="$(mktemp)" || return 1
  if ! git config --file "$f" --list -z >"$tmp" 2>/dev/null; then
    rm -f "$tmp"
    echo "unreadable-$(sha256sum <"$f" 2>/dev/null | cut -c1-64)"; return 0
  fi
  mapfile -d '' -t entries <"$tmp"
  rm -f "$tmp"
  for e in "${entries[@]}"; do
    key="${e%%$'\n'*}"
    if [[ "$key" == branch.* && ! "$key" =~ ^branch\.main\.[^.]+$ ]]; then continue; fi
    kept+=("$e")
  done
  if (( ${#kept[@]} == 0 )); then echo "empty"; return 0; fi
  printf '%s\0' "${kept[@]}" | sha256sum | cut -c1-64
}

# 設定ファイル $1 の include.path・includeIf.*.path の先（条件は問わず、すべて）を、NUL 区切りで出す。
#   先の場所を求められない書き方（~user/… や %(prefix)/…）があれば 1
_guard_includes() {
  local f=$1 e v dir
  local -a entries=()
  [[ -f "$f" ]] || return 0
  mapfile -d '' -t entries < <(git config --file "$f" -z --get-regexp '^include(if\..*)?\.path$' 2>/dev/null)
  dir="$(dirname "$f")"
  for e in "${entries[@]}"; do
    [[ "$e" == *$'\n'* ]] || continue
    v="${e#*$'\n'}"
    case "$v" in
      "~/"*) v="$HOME/${v#\~/}" ;;
      /*) ;;
      # ~user/… や %(prefix)/… などは、git の解釈と同じ場所を求められないので、確かめられないとする
      "~"* | "%("* | "") return 1 ;;
      *) v="$dir/$v" ;;
    esac
    printf '%s\0' "$v"
  done
}

# git の設定と origin の宛先の指紋（1行に「指紋 項目」）。読み込み先は、さらにその先まで辿る
git_config_fingerprint() {
  local common git_dir f h url inc
  local -a queue=() seen=()
  common="$(git -C "$repo" rev-parse --path-format=absolute --git-common-dir 2>/dev/null)" || return 1
  git_dir="$(git -C "$repo" rev-parse --absolute-git-dir 2>/dev/null)" || return 1
  queue=("$common/config" "$common/config.worktree")
  [[ "$git_dir" != "$common" ]] && queue+=("$git_dir/config.worktree")
  queue+=("$HOME/.gitconfig" "${XDG_CONFIG_HOME:-$HOME/.config}/git/config")
  [[ -n "${GIT_CONFIG_GLOBAL:-}" ]] && queue+=("$GIT_CONFIG_GLOBAL")
  while (( ${#queue[@]} > 0 )); do
    f="${queue[0]}"; queue=("${queue[@]:1}")
    if [[ " ${seen[*]:-} " == *" $(printf '%q' "$f") "* ]]; then continue; fi
    seen+=("$(printf '%q' "$f")")
    # 読み込みが多すぎる（輪になっている、など）なら、確かめられないとする
    if (( ${#seen[@]} > 50 )); then return 1; fi
    h="$(_guard_file_hash "$f")" || return 1
    printf '%s %q\n' "$h" "$f"
    inc="$(mktemp)" || return 1
    if ! _guard_includes "$f" >"$inc"; then rm -f "$inc"; return 1; fi
    mapfile -d '' -t -O "${#queue[@]}" queue <"$inc"
    rm -f "$inc"
  done
  # 実際に使われる origin の宛先（読み込み先や url.*.insteadOf を経た値も、git が解決した形で見る）
  for f in remote.origin.url remote.origin.pushurl; do
    url="$(git -C "$repo" config --get-all "$f" 2>/dev/null; echo x)"
    printf '%s %s\n' "$(printf '%s' "$url" | sha256sum | cut -c1-64)" "$f"
  done
  url="$(git -C "$repo" ls-remote --get-url origin 2>/dev/null; echo x)"
  printf '%s %s\n' "$(printf '%s' "$url" | sha256sum | cut -c1-64)" "origin の解決した宛先"
}

# git の設定と origin の宛先が、記録した基準から変わっていないか（#94）。
#   基準がなければ今の値を基準として記録して 0。同じなら 0。変わっていた・読めないなら 1
#   （理由を guard_reason、変わった項目を guard_items に入れる。基準は書き換えない）
git_config_ok() {
  local now base
  guard_reason=""; guard_note=""; guard_items=()
  if ! now="$(git_config_fingerprint)" || [[ -z "$now" ]]; then
    guard_reason="git の設定を読めない（.git/config か、その読み込み先が読めないか、読み込みが多すぎるか、読み込み先の書き方を確かめられない）"
    return 1
  fi
  if [[ ! -s "$guard_config_file" ]]; then
    if ! printf '%s\n' "$now" >"$guard_config_file"; then
      guard_reason="git の設定の基準を記録できない（${guard_config_file}）"
      return 1
    fi
    guard_note="git の設定と origin の宛先の基準を記録しました（${guard_config_file}）。"
    return 0
  fi
  base="$(cat "$guard_config_file")"
  [[ "$now" == "$base" ]] && return 0
  mapfile -t guard_items < <(diff <(printf '%s\n' "$base") <(printf '%s\n' "$now") \
    | sed -n 's/^[<>] [^ ]* //p' | sort -u)
  guard_reason="git の設定（.git/config とその読み込み先、利用者の設定）か origin の宛先が、連続運転の記録した基準から変わった。人が git -C ~/ZERO config --list --show-origin で確かめ、問題なければ ${guard_config_file} を消す（次の周で今の設定を基準として記録し直す）"
  return 1
}

# origin の main のハッシュを trusted_origin に入れる（#94）。手元の refs/remotes/origin/main は、
# セッションから書き換えられるので使わない。git_config_ok が通った後に呼ぶ（宛先が基準どおりのときだけ通信する）。
#   1. git ls-remote で origin に尋ねる。手元にそのコミットがなければ取り込む
#   2. 尋ねられなければ、連続運転が前に自分で確かめたハッシュ（guard_origin_file）を使う
#   1で決めたら trusted_origin_fresh を 1、2で代えたら 0 にする
#   どちらもできなければ 1（理由を guard_reason に入れる）
fetch_trusted_origin() {
  local out="" h=""
  trusted_origin=""; trusted_origin_fresh=0; guard_reason=""; guard_note=""
  local line name n=0
  # ls-remote のパターンは ref の名前の末尾との一致なので、refs/heads/a/refs/heads/main のような
  # ほかの枝も返る。名前が refs/heads/main と完全に一致する行だけを使い、ちょうど1行でなければ使わない
  if out="$(g_net ls-remote --exit-code origin refs/heads/main 2>/dev/null)"; then
    while IFS= read -r line; do
      [[ "$line" == *$'\t'* ]] || continue
      name="${line#*$'\t'}"
      [[ "$name" == "refs/heads/main" ]] || continue
      n=$(( n + 1 ))
      h="${line%%$'\t'*}"
    done <<<"$out"
    (( n == 1 )) || h=""
  fi
  if [[ "$h" =~ $guard_hash_re ]]; then
    if ! g cat-file -e "${h}^{commit}" 2>/dev/null; then
      # 取り込む枝も完全な名前で指す（main だけだと、origin の refs/tags/main なども候補になる）
      g_net fetch -q origin refs/heads/main >/dev/null 2>&1
    fi
    if g cat-file -e "${h}^{commit}" 2>/dev/null; then
      trusted_origin="$h"; trusted_origin_fresh=1
      printf '%s\n' "$h" >"$guard_origin_file"
      return 0
    fi
  fi
  h="$(head -n 1 "$guard_origin_file" 2>/dev/null)"
  if [[ "$h" =~ $guard_hash_re ]] && g cat-file -e "${h}^{commit}" 2>/dev/null; then
    trusted_origin="$h"
    guard_note="origin の main を尋ねられなかったため、連続運転が前に確かめたハッシュ（${h:0:12}）と比べます。"
    return 0
  fi
  guard_reason="origin の main を確かめられない（git ls-remote が失敗し、連続運転が前に確かめたハッシュもない）"
  return 1
}

# 手元の HEAD の、$1（fetch_trusted_origin で決めたハッシュ）にない変更（共通の祖先からの差分）が、
# PMの書きかけの場所（pm_wip_re）の下だけか（#38）。そうなら 0。場所の外を変えている、確かめられないなら 1
#   名前は -z で読み、1件ずつ判定する（改行を含むファイル名を、2つの名前に分けて見誤らないため）
guard_local_commits() {
  local base=${1:-} list p
  local -a names=()
  guard_reason=""; guard_items=()
  if ! [[ "$base" =~ $guard_hash_re ]]; then
    guard_reason="origin の main のハッシュが決まっていないため、手元のコミットを確かめられない"
    return 1
  fi
  list="$(mktemp)" || { guard_reason="一時ファイルを作れない"; return 1; }
  if ! g diff --no-ext-diff --no-textconv --no-renames --name-only -z "${base}...HEAD" >"$list"; then
    rm -f "$list"; guard_reason="手元の main と origin の main の差分を読めない"; return 1
  fi
  mapfile -d '' -t names <"$list"
  rm -f "$list"
  for p in "${names[@]}"; do
    [[ "$p" =~ $pm_wip_re ]] || guard_items+=("$p")
  done
  if (( ${#guard_items[@]} > 0 )); then
    guard_reason="手元の main に、origin/main にない、PMの書きかけの場所（docs/status/、docs/process/lessons.md）の外を変えるコミットがある"
    return 1
  fi
  return 0
}
