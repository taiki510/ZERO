# shellcheck shell=bash
# 無人の実行で使う環境を整える。scripts/pm-loop.sh、scripts/pm-cycle.sh、scripts/usage-check.sh が読み込む。
#   - PATH の末尾に ~/.local/bin（claude）と ~/.dotnet を足す。末尾に足すのは、試験で偽の claude を
#     PATH の先頭に置いたとき、本物が優先されないようにするため
#   - ~/.config/zero/claude.env（Claude のトークン。docs/process/host-setup.md の手順8）があれば読み込む
#   - ~/.config/zero/pm.env（連続運転の上限や待ち時間の設定。手順13）があれば読み込む。ここに書いた値は、
#     起動時の環境変数より優先される
for dir in "$HOME/.local/bin" "$HOME/.dotnet"; do
  if [[ -d "$dir" && ":$PATH:" != *":$dir:"* ]]; then export PATH="$PATH:$dir"; fi
done
for file in "$HOME/.config/zero/claude.env" "$HOME/.config/zero/pm.env"; do
  if [[ -f "$file" ]]; then
    set -a
    # shellcheck disable=SC1090
    . "$file"
    set +a
  fi
done
unset dir file
# 従量課金のAPIキーや別の接続先では動かさない。Claude Code はこれらがあると、サブスクリプション（CLAUDE_CODE_OAUTH_TOKEN）
# より優先して使い、ヘッドレス（-p）では確認なしに従量課金になるため（ADR-0017）。pm.env などに書かれていても消す。
# Claude Code の settings.json の env に書かれたものはここでは消せないので、監視役が毎回確かめる
unset ANTHROPIC_API_KEY ANTHROPIC_AUTH_TOKEN ANTHROPIC_BASE_URL CLAUDE_CODE_USE_BEDROCK CLAUDE_CODE_USE_VERTEX CLAUDE_CODE_USE_FOUNDRY CLAUDE_CODE_EFFORT_LEVEL

# Claude のトークンは、環境変数としてはどのプロセスにも渡さない（#149）。プロセスの起動時の環境は、同じ利用者の
# ほかのプロセスから /proc/<番号>/environ で読めるため（Claude が動かす Bash から、親の Claude 本体や、
# このスクリプトを動かしたシェルの環境を読める）。シェルの変数（zero_claude_token）にだけ持ち、Claude を起動する
# ときに zero_claude でパイプ（ファイル記述子3）から渡す（CLAUDE_CODE_OAUTH_TOKEN_FILE_DESCRIPTOR）。
# パイプは Claude が起動時に読み切るので、後から /proc/<番号>/fd/3 を開いても中身は残っていない。
# 子のスクリプト（pm-cycle.sh など）は、自分でこのファイルを読み込み直して、トークンを claude.env から読む。
if [[ -n "${CLAUDE_CODE_OAUTH_TOKEN:-}" ]]; then
  zero_claude_token="$CLAUDE_CODE_OAUTH_TOKEN"
fi
unset CLAUDE_CODE_OAUTH_TOKEN CLAUDE_CODE_OAUTH_TOKEN_FILE_DESCRIPTOR
# オーナーへの通知（ntfy）のトピック名（#176）も、同じ理由で環境変数からは消し、シェルの変数（zero_ntfy_topic）にだけ持つ。
# トピック名を知る人は誰でも通知を読み、偽の通知を送れるため、Claude などの子のプロセスに渡さない。
# 使うのは scripts/host/owner-notify.sh だけ（pm.env に書くこと。起動し直すと、pm.env から読み直す）
if [[ -n "${ZERO_NTFY_TOPIC:-}" ]]; then
  zero_ntfy_topic="$ZERO_NTFY_TOPIC"
fi
unset ZERO_NTFY_TOPIC
# shellcheck source=scripts/host/claude-runtimes.sh
. "$(dirname "${BASH_SOURCE[0]}")/claude-runtimes.sh"

# zero_claude <コマンド…>：実行先を設定した VM では専用の SSH 接続で起動する。
# 単体の実行環境では、従来どおりトークンをファイル記述子3から渡す。
zero_claude() {
  if [[ -e "$zero_runtime_config" ]]; then
    local runtime="${ZERO_CLAUDE_RUNTIME:-}" duration
    if ! zero_runtime_enabled "$runtime"; then
      echo "稼働中の Claude Code 実行先を確かめられません（${runtime:-指定なし}）。" >&2
      return 125
    fi
    [[ "${1:-}" == timeout ]] || return 125
    shift
    [[ "${1:-}" != --kill-after=* ]] || shift
    duration="${1:-}"
    [[ "${2:-}" == claude ]] || return 125
    shift 2
    timeout --kill-after=5s "$duration" python3 "$zero_transport" launch "$runtime" "$duration" "$@"
    return $?
  fi
  [[ -z "${ZERO_CLAUDE_RUNTIME:-}" ]] || return 125
  if [[ -n "${zero_claude_token:-}" ]]; then
    CLAUDE_CODE_OAUTH_TOKEN_FILE_DESCRIPTOR=3 "$@" 3< <(printf '%s' "$zero_claude_token")
  else
    "$@"
  fi
}
