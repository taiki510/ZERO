#!/usr/bin/env bash
# クラウドの PM の周の始めに実行する（.claude/skills/pm-cycle/cloud.md の手順0の1。#677）。
# このセッションが PM の周であることの印を残す。.claude/hooks/guard-pm-agent.sh は、印のあるクラウドのセッションでは
# Agent ツールで担当を起こさせない（クラウドの担当は create_session で、別のセッションとして起こす。PM の周の
# セッションが終わっても担当が止まらないように）。クラウドのセッションは周ごとに新しいので、印は周をまたがない。
set -euo pipefail
d="$HOME/.local/state/zero/cloud"
mkdir -p "$d"
date -u +%FT%TZ >"$d/pm-cycle"
echo "PM の周の印を付けました（このセッションでは、担当を Agent ツールでなく create_session で起こします）"
