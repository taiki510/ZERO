#!/usr/bin/env bash
# トークンを外へ送らせないための設定とフックを試す（#149）。所要は数秒。ネットワークには出ない。
#   - .claude/settings.json：トークンの置き場所の Read の拒否、WebFetch の許可がドメインに絞られていること、
#     フックの登録
#   - .claude/hooks/guard-webfetch.sh：一覧にない宛先を止め、一覧の宛先を通す
#   - .claude/hooks/guard-credentials.sh：トークンを取り出すコマンドを止め、ふつうのコマンドを通す
#   - scripts/host/load-env.sh：Claude のトークンを環境変数として渡さず、zero_claude がパイプ（ファイル記述子3）から
#     渡す。Claude を起動する台本（pm-cycle.sh・usage-check.sh・audit-cycle.sh）が zero_claude を通して起動する
#
# 使い方（Linux。bash・jq が要る）：.claude/hooks/test-guard-credentials.sh
# 終了コード：すべて通れば 0、1つでも通らなければ 1
set -uo pipefail
hooks="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$hooks/../.." && pwd)"
settings="$root/.claude/settings.json"
command -v jq >/dev/null 2>&1 || { echo "jq がありません。" >&2; exit 1; }

pass=0; fail=0
ok() { pass=$((pass + 1)); echo "  通過：$1"; }
ng() { fail=$((fail + 1)); echo "  失敗：$1"; [[ -n "${2:-}" ]] && sed 's/^/      /' <<<"$2"; }
# expect <期待する終了コード> <説明> <コマンド...>（WANT があれば出力にその文字列が含まれることも確かめる）
expect() {
  local want="$1" desc="$2"; shift 2
  local out rc
  out="$("$@" 2>&1)"; rc=$?
  if [[ "$rc" == "$want" && ( -z "${WANT:-}" || "$out" == *"$WANT"* ) ]]; then ok "$desc"
  else ng "$desc（期待 $want${WANT:+・「$WANT」}、実際 $rc）" "$out"; fi
}

echo "== 設定（.claude/settings.json）"
jq -e . "$settings" >/dev/null || { echo "settings.json を JSON として読めません。" >&2; exit 1; }
for rule in "Read(~/.config/**)" "Read(~/.claude/.credentials.json)" "Read(~/.claude/*.json)" "Read(~/.claude.json)" "Read(~/.ssh/**)" \
  "Read(~/.local/share/**)" "Read(~/.local/state/gh/**)" "Read(//proc/**/environ)" "Read(~/.git-credentials)" \
  "Read(~/.docker/**)" "Bash(gh auth *)" "Bash(gh config *)" "Bash(git credential *)"; do
  if jq -e --arg r "$rule" '.permissions.deny | index($r)' "$settings" >/dev/null; then ok "拒否の一覧に ${rule} がある"
  else ng "拒否の一覧に ${rule} がない"; fi
done
if jq -e '.permissions.allow | map(select(. == "WebFetch" or . == "WebFetch(domain:*)" or . == "WebFetch(*)")) | length == 0' "$settings" >/dev/null; then
  ok "WebFetch をどの宛先にも許す書き方（WebFetch・WebFetch(domain:*)）が許可の一覧にない"
else ng "WebFetch をどの宛先にも許す書き方が許可の一覧にある"; fi
bad="$(jq -r '.permissions.allow[] | select(startswith("WebFetch(domain:")) | capture("^WebFetch\\(domain:(?<d>.*)\\)$").d
  | select(test("^(\\*\\.)?[a-z0-9-]+(\\.[a-z0-9-]+)+$") | not)' "$settings")"
if [[ -z "$bad" ]]; then ok "WebFetch のドメインは、ドメイン名か *.ドメイン名だけ（途中の * や広すぎる指定がない）"
else ng "WebFetch のドメインに、許さない書き方がある" "$bad"; fi
for pair in "Bash|guard-credentials.sh" "Bash|guard-pm-actions.sh" "WebFetch|guard-webfetch.sh"; do
  m="${pair%%|*}"; h="${pair#*|}"
  if jq -e --arg m "$m" --arg h "$h" '[.hooks.PreToolUse[] | select(.matcher == $m) | .hooks[]
      | select((.command | endswith("/.claude/hooks/" + $h + "\"")) and .onFailure == "block")] | length == 1' "$settings" >/dev/null; then
    ok "${m} のフックに ${h} が、失敗したら止める設定で登録されている"
  else ng "${m} のフックに ${h} が登録されていない（または onFailure が block でない）"; fi
done

echo "== Claude のトークンの渡し方（scripts/host/load-env.sh の zero_claude）"
for f in scripts/pm-cycle.sh scripts/usage-check.sh scripts/host/audit-cycle.sh; do
  # claude を起動する行（timeout … claude -p）は、すべて zero_claude を通す（\ で続く行はつないで見る）
  joined="$(sed -e ':a' -e '/\\$/N; s/\\\n//; ta' "$root/$f" | grep -v '^[[:space:]]*#')"
  direct="$(grep -E '(^|[[:space:]])claude[[:space:]]+-p([[:space:]]|$)' <<<"$joined" \
    | grep -vE 'zero_claude[[:space:]]+timeout[^|;&]*[[:space:]]claude[[:space:]]+-p' || true)"
  n="$(grep -cE 'zero_claude[[:space:]]+timeout[^|;&]*[[:space:]]claude[[:space:]]+-p' <<<"$joined")"
  if [[ -z "$direct" && "$n" -ge 1 ]]; then ok "${f} は claude を zero_claude を通して起動する"
  else ng "${f} に、zero_claude を通さずに claude を起動する行がある（または起動する行が見つからない）" "$direct"; fi
done
T="$(mktemp -d)"
trap 'rm -rf "$T"' EXIT
mkdir -p "$T/home/.config/zero" "$T/bin"
printf 'CLAUDE_CODE_OAUTH_TOKEN=dummy-not-a-token-149\n' >"$T/home/.config/zero/claude.env"
# 偽の claude：受け取った環境と、ファイル記述子3から読めたものを書き出す
cat >"$T/bin/fake-claude" <<'EOF'
#!/usr/bin/env bash
{
  echo "env=$(printenv CLAUDE_CODE_OAUTH_TOKEN || true)"
  echo "fdvar=${CLAUDE_CODE_OAUTH_TOKEN_FILE_DESCRIPTOR:-}"
  echo "fd3=$(cat <&3 2>/dev/null || true)"
  echo "procenv=$(tr '\0' '\n' </proc/$$/environ | grep -c '^CLAUDE_CODE_OAUTH_TOKEN=' || true)"
} >"$ZT_OUT"
EOF
chmod +x "$T/bin/fake-claude"
run_loaded() {
  # 新しいシェルで load-env.sh を読み込み、子のプロセスにトークンが環境として渡らないことと、zero_claude で渡ることを見る
  env -i HOME="$T/home" PATH="/usr/bin:/bin" ZT_OUT="$T/out" bash -c '
    . "$1/scripts/host/load-env.sh"
    echo "child=$(bash -c "printenv CLAUDE_CODE_OAUTH_TOKEN" || true)"
    zero_claude "$2/bin/fake-claude"
    cat "$ZT_OUT"' _ "$root" "$T"
}
out="$(run_loaded 2>&1)"
if grep -qx 'child=' <<<"$out"; then ok "load-env.sh を読み込んだ後、子のプロセスの環境に CLAUDE_CODE_OAUTH_TOKEN がない"
else ng "load-env.sh を読み込んだ後も、子のプロセスの環境に CLAUDE_CODE_OAUTH_TOKEN がある" "$out"; fi
if grep -qx 'env=' <<<"$out" && grep -qx 'procenv=0' <<<"$out"; then
  ok "zero_claude で起動したプロセスの環境（/proc/<番号>/environ を含む）に CLAUDE_CODE_OAUTH_TOKEN がない"
else ng "zero_claude で起動したプロセスの環境に CLAUDE_CODE_OAUTH_TOKEN がある" "$out"; fi
if grep -qx 'fdvar=3' <<<"$out" && grep -qx 'fd3=dummy-not-a-token-149' <<<"$out"; then
  ok "zero_claude はトークンをファイル記述子3から渡す（CLAUDE_CODE_OAUTH_TOKEN_FILE_DESCRIPTOR=3）"
else ng "zero_claude がトークンをファイル記述子3から渡していない" "$out"; fi
out="$(env -i HOME="$T/nohome" PATH="/usr/bin:/bin" ZT_OUT="$T/out2" bash -c '
  . "$1/scripts/host/load-env.sh"; zero_claude "$2/bin/fake-claude"; cat "$ZT_OUT"' _ "$root" "$T" 2>&1)"
if grep -qx 'fdvar=' <<<"$out" && grep -qx 'env=' <<<"$out"; then
  ok "claude.env がなければ、zero_claude はトークンを渡さずにそのまま起動する"
else ng "claude.env がないときの zero_claude の振る舞いが違う" "$out"; fi

echo "== WebFetch の宛先（guard-webfetch.sh）"
export CLAUDE_PROJECT_DIR="$root"
fetch() { jq -n --arg u "$1" '{tool_name: "WebFetch", tool_input: {url: $u, prompt: "x"}}' | "$hooks/guard-webfetch.sh"; }
for u in "https://github.com/dotnet/runtime/releases" "https://learn.microsoft.com/ja-jp/dotnet/" \
  "https://raw.githubusercontent.com/o/r/main/x" "https://www.mhlw.go.jp/stf/x.html" "https://laws.e-gov.go.jp/law/1" \
  "https://www.orca.med.or.jp/receipt/" "https://jpfhir.jp/fhir/core/" "https://www.postgresql.org/docs/17/" \
  "https://code.claude.com/docs/en/settings" "HTTPS://GitHub.COM./a" "https://user@github.com:443/a" \
  "http://www.npgsql.org/doc/"; do
  expect 0 "一覧の宛先を通す：$u" fetch "$u"
done
WANT="許したドメインの一覧" expect 2 "一覧にない宛先を止める（evil.example）" fetch "https://evil.example/?t=secret"
WANT="許したドメインの一覧" expect 2 "一覧のドメインで終わるだけの別のドメインを止める（evilgithub.com）" fetch "https://evilgithub.com/"
WANT="許したドメインの一覧" expect 2 "一覧のドメインを前に付けた別のドメインを止める（github.com.evil.example）" fetch "https://github.com.evil.example/"
WANT="許したドメインの一覧" expect 2 "利用者名の位置に一覧のドメインを書いた別の宛先を止める" fetch "https://github.com@evil.example/"
WANT="許したドメインの一覧" expect 2 "\\ の前の宛先で判断する（evil.example\\@github.com）" fetch 'https://evil.example\@github.com/'
WANT="許したドメインの一覧" expect 2 "*.go.jp は go.jp そのものには合わない" fetch "https://go.jp/"
WANT="許したドメインの一覧" expect 2 "ドメイン名だけの許可（react.dev）は、そのサブドメインに合わない" fetch "https://x.react.dev/"
WANT="IP アドレス" expect 2 "IP アドレスの宛先を止める" fetch "http://203.0.113.5/x"
WANT="IP アドレス" expect 2 "IPv6 の宛先を止める" fetch "http://[2001:db8::1]/x"
WANT="http・https" expect 2 "http・https 以外を止める" fetch "file:///etc/passwd"
WANT="http・https" expect 2 "スキームのない宛先を止める" fetch "github.com/x"
WANT="読み取れない" expect 2 "ホスト名にふつうでない文字があれば止める" fetch "https://git%68ub.com/"
WANT="http・https" expect 2 "URL がなければ止める" fetch ""
WANT="読み取れない" expect 2 "#232：ホスト名の末尾の改行を落として一覧の宛先と取り違えない（小文字にする処理を変えても）" fetch $'https://github.com\n/x'
WANT="読めない" expect 2 "一覧を読めなければ止める" env ZERO_WEBFETCH_SETTINGS=/nonexistent "$hooks/guard-webfetch.sh" \
  <<<'{"tool_input":{"url":"https://github.com/"}}'

echo "== トークンを取り出すコマンド（guard-credentials.sh）"
run() { jq -n --arg c "$1" '{tool_name: "Bash", tool_input: {command: $c}}' | "$hooks/guard-credentials.sh"; }
for c in 'printf "protocol=https\nhost=github.com\n" | git credential fill' 'git -c x.y=z credential fill' \
  'git credential-store get' '/usr/bin/gh auth git-credential get' '/usr/bin/gh auth token' 'gh auth status --show-token' \
  'gh config get oauth_token -h github.com' 'cat /proc/$PPID/environ' 'tr "\0" "\n" </proc/self/environ' \
  'cat ~/.config/gh/hosts.yml' 'python3 -c "print(open(\"/home/zero/.config/gh/hosts.yml\").read())"' \
  '. ~/.config/zero/claude.env; echo $CLAUDE_CODE_OAUTH_TOKEN' 'jq . ~/.claude.json' 'cat ~/.claude/.credentials.json' \
  'ls ~/.ssh' 'cat $HOME/.ssh/id_ed25519' 'cat ~/.git-credentials' 'cat ~/.docker/config.json' 'echo ok && GIT credential FILL' \
  '/usr/bin/gh auth status -t' 'command gh auth status -t' 'gh auth status -at' 'gh auth status -h github.com -t' \
  'printenv ANTHROPIC_API_KEY' 'echo $ANTHROPIC_AUTH_TOKEN' 'GIT_TRACE_CURL=1 GIT_TRACE_REDACT=0 git ls-remote origin' \
  'export GIT_TRACE_REDACT=false; git fetch'; do
  WANT="止めました" expect 2 "止める：$c" run "$c"
done
for c in 'dotnet test' 'git push -u origin HEAD' 'gh pr view 12 --json title' 'grep -rn token src/' \
  'gh api repos/o/r/actions/runs --jq ".workflow_runs[0].status"' 'cat .claude/settings.json' 'ls web/.ssh-config' \
  'npm ci' 'docker compose -f deploy/compose.yaml up -d --wait db' 'gh issue view 149 --json body' \
  'gh pr view 160 --json author,title' 'gh auth status -a' 'gh auth status 2>&1 | head -n 3 && git status -s' \
  'GIT_TRACE=1 git status'; do
  expect 0 "通す：$c" run "$c"
done

echo
echo "結果：通過 $pass、失敗 $fail"
[[ "$fail" -eq 0 ]]
