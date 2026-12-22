#!/usr/bin/env bash
# 完了前の確認をまとめて行う。変更に関係する検査を手元で通す。開発担当は作業の終わりに必ずこれを通す。
# 何を流すかは、main との差（未コミットを含む）から scripts/verify-scope.sh が選ぶ（#1031）。バックエンドの全件は、取り込みの前に
# PRのCIが必ず流す。関係する試験を決められない変更と、main との差がないときは、手元でも全部を流す。
# 使い方: scripts/verify.sh [--all | --full]
#   --all   選ばずに、全部の検査を流す
#   --full  --all に加えて、コンテナイメージのビルドと、ブラウザの通し試験（scripts/dev-app.sh up・e2e）も行う
# テスト用DB: 環境変数 ZERO_TEST_DB があればそれを使い、なければ deploy/compose.yaml の開発用DBを起動して使う。
# 重い区間（バックエンドのビルド・試験、--full のコンテナのビルドと通し試験）は、仮想マシンの中で同時に流す数に上限がある
# （既定1。#812。ZERO_HEAVY_SLOTS で変えられる。上限に達していれば空くまで待つ。待ちの上限は ZERO_HEAVY_WAIT_MAX 秒、既定900。
# 担当の終わりのフックからは ZERO_HEAVY_WAIT_UNTIL で締め切りも渡る。待ちで止まったら終了コード75。scripts/heavy-slot.sh。#638）。流す試験は変わらない。枠を持っている間のコマンドには 9>&- を付ける（理由は heavy-slot.sh）。
set -euo pipefail
cd "$(dirname "$0")/.."

if ! command -v dotnet >/dev/null 2>&1 && [[ -x "$HOME/.dotnet/dotnet" ]]; then
  export PATH="$HOME/.dotnet:$PATH"
fi
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
# 中の試験は、CI と同じくクラウドの印なしで流す。印で振る舞いを変えるフック（require-verify.sh など）を呼ぶ試験が、
# クラウドのセッションでだけ落ちるため（#679・#685 のレビュー）。クラウドの振る舞いの試験は、印を自分で付けて呼ぶ。
# 消す前の印は覚えておき、クラウドの環境に合わせる必要のある3か所にだけ渡す（#747）：バックエンドの試験（IPv6 の自分宛ての接続が
# できないとき・FHIR パッケージを通信の理由で取れないときに飛ばす条件）、--full のコンテナのビルドと dev-app.sh up（セッションの
# プロキシをイメージのビルドに渡す。#717）。この3か所はフックを呼ばない（バックエンドの試験が呼ぶシェルは fetch-fhir-packages.sh と
# dev-app.sh code だけで、どちらも印で振る舞いを変えない。scripts/cloud/test-cloud-verify.sh が確かめる）
# shellcheck source=scripts/cloud/remote-flag.sh
source scripts/cloud/remote-flag.sh
remote_flag_save
unset CLAUDE_CODE_REMOTE

step() { printf '\n== %s ==\n' "$1"; }
# shellcheck source=scripts/heavy-slot.sh
source scripts/heavy-slot.sh
# 通ったら、流し始めの作業コピーの状態を記録する（#685）。担当の終わりのフック（.claude/hooks/require-verify.sh）は、
# 今の状態が記録と同じなら流し直さない。クラウドのセッションでは、終わりのフックは verify を流さず、この記録だけを確かめる
# shellcheck source=.claude/hooks/verify-state.sh
source .claude/hooks/verify-state.sh
verify_root="$(git rev-parse --show-toplevel 2>/dev/null || true)"
verify_start_state="$(verify_worktree_state || true)"

# 実装前の受入テストのブランチか（#881。workflow.md の「1件の作業の流れ」2）。ブランチ名が test/ で始まり、main との差（未コミットを含む）が
# 試験と文書だけのとき。判定は CI と同じ scripts/ci-select-jobs.sh の規則（acceptance=true）を使う。判定できないときは false（ふつうに全部流す）。
# 外すのは、バックエンドの Status=Pending の試験と、画面の試験（vitest）だけ。ビルド・lint・型検査・スクリプトの試験は流す
verify_acceptance=false
verify_branch="$(git symbolic-ref --quiet --short HEAD 2>/dev/null || true)"
verify_base="$(git merge-base origin/main HEAD 2>/dev/null || true)"
verify_changed=""
if [[ -n "$verify_base" ]]; then
  verify_changed="$({ git -c core.quotePath=false diff --no-renames --name-only "$verify_base"; git ls-files --others --exclude-standard; } 2>/dev/null)"
fi
if [[ "$verify_branch" == test/* && -n "$verify_changed" ]]; then
  if printf '%s\n' "$verify_changed" | scripts/ci-select-jobs.sh pull_request "$verify_branch" --files 2>/dev/null | grep -qx 'acceptance=true'; then
    verify_acceptance=true
    echo "verify: 実装前の受入テストのブランチ（$verify_branch）。Status=Pending のバックエンド試験と画面の試験（vitest）は流しません（#881）"
  fi
fi

# 流す検査を選ぶ（#1031）。答えが読めなければ全部を流す（各段の条件は「流さないと答えたときだけ飛ばす」の形にする）
verify_scope=""
if [[ "${1:-}" != --all && "${1:-}" != --full ]]; then
  verify_scope="$(printf '%s\n' "$verify_changed" | scripts/verify-scope.sh "${verify_branch:-detached}" || true)"
fi
scope_of() { sed -nE "s/^$1=(.*)\$/\1/p" <<<"$verify_scope"; }
verify_backend="$(scope_of backend)"
verify_filter=()
if [[ "$verify_backend" == some ]]; then
  # --filter-namespace は下の名前空間を含まないので、.* も書く。直下の名前空間（モジュールの構造の試験など）はいつも流す
  verify_filter=(--filter-namespace Zero.Api.Tests)
  for ns in $(scope_of namespaces); do verify_filter+=("Zero.Api.Tests.$ns" "Zero.Api.Tests.$ns.*"); done
fi

if [[ "$(scope_of ops)" != false ]]; then
  step "コンテナイメージの固定（ワークフローと compose.yaml の一致。検査そのものの試験も含む）"
  scripts/test-check-image-pins.sh
fi

heavy_start=$SECONDS
heavy_backend=0
if [[ "$verify_backend" != none ]]; then
  if [[ -z "${ZERO_TEST_DB:-}" ]]; then
    step "テスト用DBの起動"
    docker compose -f deploy/compose.yaml up -d --wait db
  fi

  step "バックエンド: 復元（ロックファイル固定・脆弱性検査）"
  dotnet restore --locked-mode
  step "重い試験の枠を取る（バックエンドのビルドと試験。同時に流す数の上限）"
  heavy_slot_acquire "バックエンドのビルドと試験"
  heavy_start=$SECONDS
  step "バックエンド: ビルド（警告はエラー）"
  # 出力はファイルに受けてから表示する（パイプにすると、dotnet が裏に残す MSBuild のノードが出力の口を持ったままで、終わりを待ち続けうる）
  build_log="$(mktemp)"
  build_rc=0
  dotnet build --no-restore -c Release >"$build_log" 2>&1 9>&- || build_rc=$?
  cat "$build_log"
  # MSBuild の子プロセスが異常終了した（MSB4166。資源の不足とみられる。#881）ときだけ、ビルドサーバーを止め、並列度を下げて1回だけ流し直す。
  # コンパイルの誤り・警告（エラー扱い）では流し直さない。流し直しても落ちれば、そのまま失敗にする
  if (( build_rc != 0 )) && grep -q 'MSB4166' "$build_log"; then
    echo "verify: MSBuild の子プロセスが異常終了しました（MSB4166）。ビルドサーバーを止め、並列度を2に下げて1回だけ流し直します。"
    dotnet build-server shutdown 9>&- || true
    dotnet build --no-restore -c Release -maxcpucount:2 9>&-
  elif (( build_rc != 0 )); then
    rm -f "$build_log"
    exit "$build_rc"
  fi
  rm -f "$build_log"
  step "バックエンド: テスト"
  if [[ "$verify_acceptance" == true ]]; then
    # 実装前の受入テストのブランチ（#881）：実装がないと落ちる前提の試験（Status=Pending）だけを外す。ビルド・ほかの試験は流す
    with_remote_flag dotnet test --no-build -c Release "${verify_filter[@]}" --filter-not-trait "Status=Pending" 9>&-
  else
    with_remote_flag dotnet test --no-build -c Release "${verify_filter[@]}" 9>&-
  fi
  heavy_slot_release
  echo "verify: 枠を取ってから返すまで $((SECONDS - heavy_start)) 秒（バックエンドのビルドと試験）"
  heavy_backend=$((SECONDS - heavy_start))
fi

if [[ "$verify_backend" != none || "$(scope_of ops)" != false ]]; then
  step "CIで流すジョブと、手元で流す検査の選び方の試験（種類ごとの例、使い捨てのリポジトリの試しの取り込み、試験が読むファイルとの突き合わせ）"
  scripts/test-ci-select-jobs.sh
  scripts/test-verify-scope.sh
fi

if [[ "$(scope_of ops)" != false ]]; then
  step "重い試験の同時実行の上限の試験（使い捨ての枠の置き場で、待つ・待ちの上限・止められた担当の枠が外れる）"
  scripts/test-heavy-slot.sh

  step "CIのバックエンドの試験を2つの組に分けて流すスクリプトの試験（偽の dotnet で、全件が流れることと ci.yml のつなぎ目。#947）"
  scripts/test-ci-backend-tests.sh

  step "作業 VM の残りものの片付けの試験（偽の docker で、既定では消さないこと・触れてはいけないものを候補にしないこと。#812）"
  scripts/host/test-cleanup-leftovers.sh

  step "関門の変更検知の試験"
  scripts/test-gate-guard.sh

  step "撮影集を置き場に置く手順の試験（使い捨ての送り先。#665）"
  scripts/test-album-publish.sh

  step "クラウドの PM の周と担当のフックの試験（持ち時間・使用量の知らせと止め、Agent ツールの止め）"
  scripts/cloud/test-cloud-hooks.sh

  step "クラウドのセッションで verify を環境の理由で落とさない仕組みの試験（印を渡す先、FHIR パッケージの取得の終了コード。#747）"
  scripts/cloud/test-cloud-verify.sh

  step "PM の周の使用量の数え方の試験（架空のセッションの記録。#746）"
  scripts/cloud/test-session-usage.sh

  step "クラウドのセッションの作業コピーを最新の origin の main にそろえる試験（使い捨ての origin と浅い作業コピー。#791）"
  scripts/cloud/test-sync-main.sh

  step "作業コピーごとのアプリの起動の試験（偽の docker と、重ね合わせた compose の構成）"
  scripts/test-dev-app.sh

  step "チケットごとの総量の記録の試験（偽の gh と偽の担当の記録）"
  scripts/test-ticket-metrics.sh

  step "PMの周の初めの状況確認の試験（偽の gh と偽の担当）"
  scripts/test-pm-status.sh

  step "クラウドのセッションで使う gh の代わりの試験（偽の gh api）"
  scripts/cloud/test-gh-rest.sh

  step "取り込み前の検査とフックの試験"
  .claude/hooks/test-guard-pm-actions.sh

  step "トークンを外へ送らせない設定とフックの試験"
  .claude/hooks/test-guard-credentials.sh

  step "役割ごとの関門のフックの試験（Agent ツールで動かした担当を含む）"
  .claude/hooks/test-agent-role.sh
fi

if [[ "$(scope_of frontend)" != false ]]; then
  step "画面: lint・型検査・テスト・ビルド"
  if [[ "$verify_acceptance" == true ]]; then
    (cd web && npm ci --no-audit --no-fund && npm run lint && npm run typecheck && npm run build)
  else
    (cd web && npm ci --no-audit --no-fund && npm run check)
  fi
fi

if [[ "${1:-}" == "--full" ]]; then
  step "重い試験の枠を取る（コンテナのビルドとブラウザの通し試験。同時に流す数の上限）"
  heavy_slot_acquire "コンテナのビルドと通し試験"
  step "コンテナイメージのビルド"
  cloud_build_args # クラウドのセッションだけ、プロキシを渡す引数（#717）。ほかでは空
  docker build "${CLOUD_BUILD_ARGS[@]}" -f deploy/Dockerfile -t zero:verify . 9>&-
  # CI の e2e と同じ。作業コピーのアプリを起動（または作り直し）し、起動したままにする（止めるのは scripts/dev-app.sh stop・destroy）。
  step "ブラウザの通し試験（作業コピーのアプリを架空データで起動して、ブラウザのコンテナから開く）"
  with_remote_flag scripts/dev-app.sh up 9>&-
  scripts/dev-app.sh e2e 9>&-
  heavy_slot_release
fi

verify_record_pass "$verify_root" "$verify_start_state"
# 手元の実測（#947）：担当の終わりのフックの見込み（require-verify.sh の heavy_reserve）を決め直す根拠。フックは通った
# ときの出力を捨てるので、ファイルにも残す。書けなくても verify の結果は変えない
heavy_total=$((SECONDS - heavy_start))
echo "verify: 枠を取ってから verify の終わりまで ${heavy_total} 秒"
{ mkdir -p "$HOME/.local/state/zero" && printf '%s backend=%s total=%s full=%s acceptance=%s scope=%s\n' "$(date -u +%FT%TZ)" \
  "$heavy_backend" "$heavy_total" "$([[ "${1:-}" == --full ]] && echo yes || echo no)" "$verify_acceptance" "${verify_backend:-all}" \
  >>"$HOME/.local/state/zero/verify-durations.log"; } 2>/dev/null || true
if [[ -z "$verify_scope" || "$verify_backend" == all ]]; then
  printf '\nverify: すべて通過\n'
else
  printf '\nverify: 変更に関係する検査はすべて通過（バックエンドの全件は、PRのCIが流す）\n'
fi
