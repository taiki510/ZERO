#!/usr/bin/env bash
# PreToolUse（Agent）：連続運転のPMの周（scripts/pm-cycle.sh が ZERO_PM_CYCLE=1 を付けて起動したセッション）では、
# Agent ツールで担当を起動させない。担当は scripts/agents.sh start で、周から切り離した別のプロセスとして起動する
# （ADR-0025）。Agent ツールの担当は、PMのセッションが終わると一緒に止まり、書きかけが残るため。
# 対話で動かすPM（オーナーの端末など）や、担当の中のサブエージェントは止めない。
# クラウドの PM の周（scripts/cloud/pm-cycle-start.sh が印を付けたセッション）でも止める。クラウドの担当は
# create_session で別のセッションとして起こす（.claude/skills/pm-cycle/cloud.md。#677）。
set -uo pipefail
cat >/dev/null
if [[ "${ZERO_PM_CYCLE:-}" == "1" ]]; then
  echo "連続運転のPMの周では、Agent ツールで担当を起動できません。scripts/agents.sh start <役割> <チケット番号> <指示のファイル> で起動し、次の周に scripts/agents.sh list・show で結果を読んでください（.claude/skills/pm-cycle/SKILL.md の手順4、ADR-0025）。" >&2
  exit 2
fi
if [[ "${CLAUDE_CODE_REMOTE:-}" == true && -f "$HOME/.local/state/zero/cloud/pm-cycle" ]]; then
  echo "クラウドのPMの周では、Agent ツールで担当を起動できません。Claude_Code_Remote の create_session で、担当のセッションとして起こしてください（.claude/skills/pm-cycle/cloud.md の手順4）。" >&2
  exit 2
fi
exit 0
