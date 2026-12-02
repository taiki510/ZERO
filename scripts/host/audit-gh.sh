#!/usr/bin/env bash
# 監視役（ADR-0017）が使ってよい gh の操作だけを通す。監視役の Claude には gh を直接許さず、この台本だけを許す
# （scripts/host/audit-cycle.sh）。許すかどうかを Claude Code の文字列の一致でなく、引数の並びで確かめるため
# （-Rowner/repo・-F/path のように値を続けて書く形で、文字列の一致の拒否は外せる。PR #127 のレビュー）。
#
# - 許すのは、GitHub の読み取り（pr list・view・diff・checks、run list・view、issue list・view）と、
#   Issue への書き込み（issue create・comment・close・reopen）だけ
# - オプションは、サブコマンドごとに手順が使うものだけを許す一覧で確かめ、ほかは拒む（拒むものを並べる方式は、
#   --web=true・--attach・--edit-last のように後から抜けが見つかったため。PR #127 の再レビュー）。書き方は
#   「--名前」「--名前=値」「--名前 値」「-x」「-x 値」だけを受け付け、1文字のオプションをまとめた形（-wF<パス>）や
#   値を続けた形（-L5）、「--」は拒む。値を取るオプションの次の引数は値として扱う（gh と同じ。本文が「-」で始まってよい）
# - 対象のリポジトリは ZERO_AUDIT_GH_REPO（既定 taiki510/ZERO）に固定する（GH_REPO。-R・--repo は許す一覧にない）。
#   gh は番号の代わりに URL を受け付け、そのときは GH_REPO より URL のリポジトリを使うので、番号を取るコマンド
#   （issue view・comment・close・reopen、pr view・diff・checks、run view）では3つ目の引数が番号であることを求め、
#   ほかの位置引数は拒む。URL を値に取るオプション（--duplicate-of・--parent・--blocked-by・--blocking）は許さない
# - Issue への書き込み（comment・close・reopen）は、その番号が PR でなく ZERO の Issue であることを先に確かめる。
#   GitHub では PR も Issue の一種で、gh の issue のコマンドは PR の番号にも効く。監視役は PM・レビュー担当と同じ
#   アカウントで書くので、PR に書けるとレビュー結果を偽装できる。最後のコメントを書き換え・削除する書き方
#   （--edit-last・--delete-last・--yes）も許さない
# - close・reopen は、監視役の Issue（ラベル audit-report・audit-finding・audit-stop）だけに効かせる
# - ファイルを読む書き方（-F・--body-file・--attach・--recover。gh 自身が作業コピーの外を読める）、ブラウザ・エディタを
#   開く書き方（-w・--web・-e・--editor）、リポジトリの外のプロジェクトに足す書き方（-p・--project）も許さない
# - gh には、動くのに要る環境変数だけを渡す（env -i）。gh の --jq は $ENV・env で環境変数を読めるため、そのまま渡すと
#   Claude のトークン（CLAUDE_CODE_OAUTH_TOKEN）などを出力に出せ、Issue に書けてしまう。GitHub の認証は
#   gh auth login で保存したもの（~/.config/gh）を使う。GH_TOKEN・GITHUB_TOKEN も同じ理由で渡さない
#
# 使い方：gh の代わりに書く。番号を取るコマンドでは、番号を3つ目に書く
#   （例：scripts/host/audit-gh.sh issue list --label audit-finding --json number,title、
#         scripts/host/audit-gh.sh pr view 127 --comments）
# 終了コード：拒んだら 2。通したら gh の終了コード
set -uo pipefail

refuse() { echo "audit-gh.sh：$*（監視役には許していない操作です。ADR-0017）" >&2; exit 2; }

repo="${ZERO_AUDIT_GH_REPO:-taiki510/ZERO}"

(( $# >= 2 )) || refuse "サブコマンドがない"
# サブコマンドごとに、値を取るオプション（vals）と、値を取らないオプション（bools。値は「=」でだけ渡せる）を並べる
numbered=1
case "$1 $2" in
  "pr list")      numbered=0; vals="-s --state -S --search -L --limit --json -q --jq -l --label -B --base -H --head -A --author"; bools="" ;;
  "pr view")      vals="--json -q --jq"; bools="-c --comments" ;;
  "pr diff")      vals=""; bools="--name-only --patch" ;;
  "pr checks")    vals="--json -q --jq"; bools="--required" ;;
  "run list")     numbered=0; vals="-b --branch -L --limit --json -q --jq -s --status --workflow -e --event -c --commit --created -u --user"; bools="" ;;
  "run view")     vals="--json -q --jq -j --job -a --attempt"; bools="--log --log-failed -v --verbose --exit-status" ;;
  "issue list")   numbered=0; vals="-s --state -S --search -L --limit --json -q --jq -l --label -A --author -a --assignee"; bools="" ;;
  "issue view")   vals="--json -q --jq"; bools="-c --comments" ;;
  "issue create") numbered=0; vals="-t --title -b --body -l --label -a --assignee"; bools="" ;;
  "issue comment") vals="-b --body"; bools="" ;;
  "issue close")  vals="-c --comment -r --reason"; bools="" ;;
  "issue reopen") vals="-c --comment"; bools="" ;;
  *) refuse "gh $1 $2" ;;
esac
first=3
if (( numbered )); then
  # 番号を取るコマンド：URL・ブランチ名・省略は拒む（URL は GH_REPO の固定を外せる）
  [[ "${3:-}" =~ ^[1-9][0-9]*$ ]] || refuse "gh $1 $2 の3つ目の引数は番号だけ（URL・ブランチ名・省略は不可）"
  first=4
fi

has() { [[ " $1 " == *" $2 "* ]]; } # has <一覧> <名前>
args=("$@")
for (( i = first - 1; i < $#; i++ )); do
  arg="${args[i]}"
  case "$arg" in
    --) refuse "「--」は不可" ;;
    --?*=*)
      name="${arg%%=*}"
      has "$vals $bools" "$name" || refuse "gh $1 $2 の ${name}" ;;
    --?*|-[A-Za-z])
      if has "$vals" "$arg"; then
        (( i + 1 < $# )) || refuse "${arg} に値がない"
        (( i++ ))
      elif ! has "$bools" "$arg"; then
        refuse "gh $1 $2 の ${arg}"
      fi ;;
    -?*) refuse "1文字のオプションをまとめた形・値を続けた形（${arg}）は不可。-x 値 か --名前=値 と分けて書く" ;;
    *) refuse "位置引数（${arg}）は不可。番号は3つ目にだけ書ける" ;;
  esac
done

# gh に渡す環境変数は、動くのに要るものだけ（上の説明）。値はパスや設定で、秘密情報は含まない
pass=()
for name in PATH HOME LANG LC_ALL TZ TMPDIR XDG_CONFIG_HOME XDG_STATE_HOME XDG_DATA_HOME XDG_CACHE_HOME \
            XDG_RUNTIME_DIR DBUS_SESSION_BUS_ADDRESS GH_CONFIG_DIR NO_COLOR; do
  [[ -n "${!name:-}" ]] && pass+=("$name=${!name}")
done
run_gh() {
  env -i "${pass[@]}" GH_REPO="$repo" GH_PROMPT_DISABLED=1 GH_NO_UPDATE_NOTIFIER=1 GH_PAGER=cat gh "$@"
}

# Issue への書き込みは、PR でなく ZERO の Issue であることを確かめてから通す。close・reopen は監視役の Issue だけ
case "$1 $2" in
  "issue comment"|"issue close"|"issue reopen")
    info="$(run_gh issue view "$3" --json url,labels --jq '.url, .labels[].name')" \
      || refuse "issue $3 を確かめられない"
    mapfile -t lines <<<"$info"
    [[ "${lines[0]:-}" == "https://github.com/$repo/issues/$3" ]] \
      || refuse "$3 は ZERO の Issue でない（PR には書けない）"
    if [[ "$2" != "comment" ]]; then
      own=0
      for label in "${lines[@]:1}"; do
        case "$label" in audit-report|audit-finding|audit-stop) own=1 ;; esac
      done
      (( own )) || refuse "issue $2 は監視役の Issue（ラベル audit-report・audit-finding・audit-stop）だけ"
    fi
    ;;
esac

run_gh "$@"
