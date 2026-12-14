#!/usr/bin/env bash
# フックを古い bash（macOS 標準の bash 3.2）で試す（#232）。オーナーの Mac の端末では、フックが /bin/bash の 3.2 で動く。
# bash 4.4 より前は、set -u のもとで空の配列を "${a[@]}" と展開すると落ち、mapfile・declare -A・${x,,} がなく、
# case の模様に裸の esac を書くと構文の誤りになる。仮想マシンと CI の bash 5 の試験では、これらに気づけない。
#
# deploy/compose.yaml の oldbash の参照（bash 3.2.57 の公式イメージ。ダイジェストで固定）を docker run し、中で：
#   1. Mac と同じく /bin/bash を 3.2 にし、PATH の先頭の bash が 4 より前であることを確かめる（新しい bash で試して通った気にならない）
#   2. .claude/hooks/*.sh を bash 3.2 で構文だけ読む（bash -n）
#   3. オーナーの端末で動くフックのうち、担当・PMの周でないセッションでは何もしないもの（agent-role・agent-inbox・
#      guard-pm-agent）が、0 で終わる
#   4. test-guard-pm-actions.sh・test-guard-credentials.sh・test-agent-role.sh を bash 3.2 で回す（check-merge-ready.sh は古い bash では
#      「確かめられない」で止まることを確かめる）
# 中で git と jq を Alpine の公式のリポジトリから入れる（署名つき。版は固定しない）ので、通信が要る。
# 作業コピーは読み取り専用で渡す。
#
# 使い方（docker が要る）：.claude/hooks/test-old-bash.sh
# 終了コード：すべて通れば 0、1つでも通らなければ 1
set -euo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd)"
command -v docker >/dev/null 2>&1 || { echo "docker がありません。" >&2; exit 1; }
command -v jq >/dev/null 2>&1 || { echo "jq がありません。" >&2; exit 1; }
img="$(docker compose -f "$root/deploy/compose.yaml" --profile tools config --format json | jq -r '.services.oldbash.image // empty')"
[[ "$img" =~ ^bash:3\.2\.[0-9]+@sha256:[0-9a-f]{64}$ ]] \
  || { echo "deploy/compose.yaml の oldbash の参照（${img:-なし}）が、ダイジェストで固定した bash 3.2 ではありません。" >&2; exit 1; }

echo "古い bash のイメージ：$img"
# 中で動かす手順は一重引用符で渡す（ホストのシェルで展開しない）
docker run --rm -v "$root:/repo:ro" -w /repo "$img" sh -euc '
  apk add --no-cache -q git jq >/dev/null
  ln -sf /usr/local/bin/bash /bin/bash
  v="$(bash -c "echo \${BASH_VERSINFO[0]}")"
  [ "$v" -lt 4 ] || { echo "PATH の先頭の bash が古い版ではありません（$(bash --version | head -n 1)）。" >&2; exit 1; }
  echo "== bash $(bash -c "echo \$BASH_VERSION") で、フックを構文だけ読む"
  bad=0
  for f in .claude/hooks/*.sh; do
    if bash -n "$f"; then echo "  通過：$f"; else echo "  失敗：$f"; bad=1; fi
  done
  echo "== 担当・PMの周でないセッションでは何もしないフックが、0 で終わる"
  in="{\"tool_name\":\"Bash\",\"tool_input\":{\"command\":\"ls\"},\"cwd\":\"/repo\"}"
  for c in "agent-role.sh pre" "agent-role.sh stop" "agent-role.sh subagent-stop" "agent-inbox.sh PreToolUse" "agent-inbox.sh PostToolUse" "agent-inbox.sh Stop" "guard-pm-agent.sh"; do
    set -- $c
    if out="$(printf "%s" "$in" | env -u ZERO_AGENT_ROLE -u ZERO_AGENT_ID -u ZERO_PM_CYCLE ".claude/hooks/$1" ${2:-} 2>&1)" && [ -z "$out" ]; then
      echo "  通過：$c"
    else echo "  失敗：$c（$out）"; bad=1; fi
  done
  echo "== test-guard-pm-actions.sh（bash 3.2）"
  bash .claude/hooks/test-guard-pm-actions.sh || bad=1
  echo "== test-guard-credentials.sh（bash 3.2）"
  bash .claude/hooks/test-guard-credentials.sh || bad=1
  echo "== test-agent-role.sh（bash 3.2）"
  bash .claude/hooks/test-agent-role.sh || bad=1
  exit "$bad"
'
