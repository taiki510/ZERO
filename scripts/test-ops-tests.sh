#!/usr/bin/env bash
# scripts/ops-tests.sh（運用の試験をまとめて流す。#1031）の試験。中の試験は偽物に置き換えて確かめる。
#   - 一覧の試験が全部流れること、1つ落ちても残りが流れて全体は落ちること、出力が混ざらないこと、同時に流す数の上限
#   - リポジトリにある試験（test-*）が、一覧から漏れていないこと、ci.yml と verify.sh がこのスクリプトを呼ぶこと
# 使い方（bash・git が要る）：scripts/test-ops-tests.sh。終了コード：すべて通れば 0、1つでも通らなければ 1
set -uo pipefail
src="$(cd "$(dirname "$0")/.." && pwd)"
T="$(mktemp -d)"
trap 'rm -rf "$T"' EXIT
pass=0; fail=0
check() { if eval "$2"; then pass=$((pass + 1)); echo "  通過：$1"; else fail=$((fail + 1)); echo "  失敗：$1"; tail -n 8 "$T/out" 2>/dev/null | sed 's/^/      /'; fi; }

listed() { sed -nE 's/^(ci|both)\|([^|]+)\|.*/\2/p' "$src/scripts/ops-tests.sh"; }
listed_local() { sed -nE 's/^both\|([^|]+)\|.*/\1/p' "$src/scripts/ops-tests.sh"; }
R="$T/repo"; mkdir -p "$R/scripts"; cp "$src/scripts/ops-tests.sh" "$R/scripts/"
# fake <試験>：動いている数を数え、2行出して終わる偽物。名前が $T/bad にあれば落ちる
while IFS= read -r t; do
  mkdir -p "$R/$(dirname "$t")"
  cat >"$R/$t" <<FAKE
#!/usr/bin/env bash
echo "$t" >>"$T/log"
mkdir "$T/on/\$\$"; ls "$T/on" | wc -l >>"$T/count"
echo "始 $t"; sleep 0.05; echo "終 $t"
rmdir "$T/on/\$\$"
! grep -qxF "$t" "$T/bad"
FAKE
  chmod +x "$R/$t"
done < <(listed)
run() { rm -rf "$T/on" "$T/log" "$T/count" "$T/sum"; mkdir "$T/on"; rc=0; env -u GITHUB_ACTIONS GITHUB_STEP_SUMMARY="$T/sum" "$@" >"$T/out" 2>&1 || rc=$?; }

: >"$T/bad"
run "$R/scripts/ops-tests.sh"
check "一覧の試験が、1回ずつ全部流れて通る" '[[ $rc == 0 && "$(sort "$T/log")" == "$(listed | sort)" ]]'
check "同時に流すのは2本まで（2本は同時に動く）" '[[ "$(sort -n "$T/count" | tail -n1 | tr -d " ")" == 2 ]]'
check "出力は試験ごとにまとまる（始まりの行の次が、同じ試験の終わりの行）" \
  '[[ "$(grep -c "^始 " "$T/out")" == "$(listed | wc -l | tr -d " ")" ]] && ! grep -A1 "^始 " "$T/out" | grep -v "^--" | paste -d" " - - | awk "\$2 != \$4 {bad=1} END {exit !bad}"'
check "要約に、試験ごとの結果と秒数を書く" '[[ "$(grep -c "^| 通過 |" "$T/sum")" == "$(listed | wc -l | tr -d " ")" ]]'
run "$R/scripts/ops-tests.sh" --local
check "--local では、手元の分だけが流れる" '[[ $rc == 0 && "$(sort "$T/log")" == "$(listed_local | sort)" ]]'
{ listed | sed -n 1p; listed | tail -n 1; } >"$T/bad"
run "$R/scripts/ops-tests.sh"
check "落ちた試験があれば、残りも流したうえで落ち、名前を出す" \
  '[[ $rc == 1 && "$(sort "$T/log")" == "$(listed | sort)" ]] && [[ "$(grep -c "^  失敗：" "$T/out")" == 2 ]]'
: >"$T/bad"; rm "$R/$(listed | sed -n 3p)"
run "$R/scripts/ops-tests.sh"
check "一覧の試験がなければ、流さずに落ちる" '[[ $rc == 2 && ! -s "$T/log" ]]'
run "$R/scripts/ops-tests.sh" --unknown
check "知らない引数なら、流さずに落ちる" '[[ $rc == 2 && ! -s "$T/log" ]]'

in_repo="$(git -C "$src" ls-files -co --exclude-standard 'scripts/test-*' 'scripts/host/test-*' 'scripts/cloud/test-*' '.claude/hooks/test-*' | sort)"
check "リポジトリにある運用の試験が、すべて一覧にある（足したら scripts/ops-tests.sh にも足す）" '[[ "$in_repo" == "$(listed | sort)" ]]'
[[ "$in_repo" == "$(listed | sort)" ]] || diff <(echo "$in_repo") <(listed | sort) | sed 's/^/      /'
notx="$(listed | while IFS= read -r t; do [[ -x "$src/$t" ]] || echo "$t"; done)"
check "一覧の試験が、すべてそのまま実行できる（実行の印がある）" '[[ -z "$notx" ]]'
check "ci.yml の ops-scripts が、全部を流す" 'grep -qxF "        run: scripts/ops-tests.sh" "$src/.github/workflows/ci.yml"'
check "verify.sh が、手元の分を流す" 'grep -qxE " *scripts/ops-tests\.sh --local" "$src/scripts/verify.sh"'

echo; echo "通過 $pass 件、失敗 $fail 件"
(( fail == 0 ))
