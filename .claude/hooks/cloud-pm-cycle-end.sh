#!/usr/bin/env bash
# Stop：クラウドの PM の周が、PM の周の印（scripts/cloud/pm-cycle-mark.sh。#701）を外し忘れて終えたときに外す。
# 印が残ると、仮想マシンの起こし役は、印が古くなる（90分）まで PM の周を起こさない。PM の周は終わりに自分で
# 外す（.claude/skills/pm-cycle/cloud.md の「7. 記録の読み替え」）ので、外してあれば何もしない。印がほかの周に
# 引き継がれていれば、pm-cycle-mark.sh が触らない。Stop は応答を終えるたびに動き、PM の周は背景のコマンドの
# 終わりで起き直して続くことがあるので、この周のサイクルの記録が書かれた後だけ外す（end-if-logged。#702 のレビュー）。
# 終わりを止めることはしない（いつも0で終わる）。
set -uo pipefail
cat >/dev/null
[[ "${CLAUDE_CODE_REMOTE:-}" == true ]] || exit 0
[[ -f "$HOME/.local/state/zero/cloud/pm-mark" ]] || exit 0
root="$(cd "$(dirname "$0")/../.." && pwd -P)"
"$root/scripts/cloud/pm-cycle-mark.sh" end-if-logged >&2 || true
exit 0
