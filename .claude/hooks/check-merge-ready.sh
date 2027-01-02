#!/usr/bin/env bash
# PRを取り込んでよいかを、完了の定義（docs/process/definition-of-done.md）のうち機械で確かめられる部分について確かめる。
# PMは取り込む前にこれを実行する。取り込みのコマンド（gh pr merge）も、フック guard-pm-actions.sh がこれを通してから実行させる。
#
# 確かめること
#   1. CI：最後のコミットで動いたワークフローが、すべて通っている（結果待ち・失敗・取り消しが残っていない）
#      エージェントのトークンでは検査（check run）を読めないので、ワークフローの実行（gh run list）で見る
#      数えるのは、最後のコミットの実行のうち、PRのブランチ（head のブランチ名）で動いたものだけ。CI はブランチ名（test/）で
#      流すジョブを変えるので、同じコミットを別のブランチで動かした実行（名前を変える前の test/ のブランチの成功など）を
#      このPRのCIとして数えない（#620。#626 のレビュー）
#      Gate guard と Secrets はすべてのPRで、CI は docs/ と .md 以外に触るPRで、必ず動いていること
#      CI がPRの変更に合わせて飛ばしたジョブ（#620）は、ワークフローの実行の結論（success）に含まれるので、ここでは区別しない。
#      ただし、受入テストのブランチ（test/）で試験と文書だけを変えたPRは、CI が試験を流していないので止める（#620。
#      見分け方は CI と同じ scripts/ci-select-jobs.sh で、PRの触ったファイルとブランチ名から決める）
#   2. レビュー：PRのコメントの、行の頭（# の見出しや空白は可）にある【レビュー結果】<役割>：承認／要修正 のうち、
#      役割ごとの最新のもの（数えるのは、リポジトリの持ち主と共同作業者の書き込みだけ。公開リポジトリでは誰でも書き込める
#      ようになりうるため（ADR-0061）。役割はコード・セキュリティ・臨床安全・設計・保守・動作確認・画面。英語の担当名も可）
#      動作確認（qa）と画面（ux-designer）は、どのPRに要るかが判断なので、必要な役割にも、文書のPRの「どれか1つ」にも
#      数えない（要るPRではPMが確かめる。ADR-0019）。最新が「要修正」なら止める点はほかの役割と同じ
#      - 最新が「要修正」の役割が残っていない
#      - 必要な役割の最新がすべて「承認」で、その本文に、このPRのコミットのハッシュ（7桁以上）が書かれている
#        （強制プッシュで消えたコミットへの承認は数えない。要修正を書いた役割の承認は、その要修正と同じコミットだけを
#        書いたものでは数えない（直しを見ていない））
#      - 必要な役割のうち少なくとも1つの承認に、最後の中身のあるコミットのハッシュが書かれている（#745）
#        （承認の後の差分を、どの役割も先端で見ていないPRは取り込まない。承認済みのほかの役割を起こし直すかは、
#        差分がその役割の観点に触れるかでPMが決める（.claude/skills/pm-cycle/SKILL.md の手順5）。
#        関門のファイルに触るPRでは、今までどおりコードとセキュリティの両方に、最後の中身のあるコミットのハッシュを求める。
#        main を衝突なく自動で取り込んだだけのマージコミットと、main との衝突を手で解いたマージコミットのうち、手で直した
#        ところが衝突したファイルの中だけにあり、そのファイルがすべて文書（docs/ と .md。関門のファイルと構想の写しを除く）
#        のものは数えないので、その後のハッシュを書いてもよい。
#        取り込みの前は、コミットの並び順ではなく取り込みの1つ目の親をたどって決める）
#      必要な役割：
#        リスクA（PRか、PRが閉じるIssueか、PRの本文で Refs #N と書いたIssueのラベル。ただし Refs #N は、
#          文書（docs/ と .md）だけに触るPRでは数えない（#745。受入テストのPRは試験のコードに触るので数える）
#          … コード・セキュリティ・臨床安全
#        関門のファイル（scripts/protected-paths.regex）に触る … コード・セキュリティ、と PR の gate-change-approved ラベル
#          （完了の定義 docs/process/definition-of-done.md も関門のファイルに入る。オーナーの承認は要らない。#173）
#        別のリポジトリ（フォーク）からのPR … コード・セキュリティ（触ったファイルやリスクによらない。どちらにも、最後の中身の
#          あるコミットのハッシュを求め、文書だけの衝突の解消も中身のあるコミットに数える。どのリポジトリからか
#          分からないPRも同じに扱う。#1060）
#        Dependabot のPR ……………………………………………………… 保守
#        リスクC 以外で、コード（src/ web/ tests/ deploy/ scripts/ など）に触る … コード
#        リスクC 以外で、それ以外の文書に触る ………………………… コード・セキュリティ・臨床安全・設計・保守のどれか1つ
#        構想の写し（docs/vision/。Notion の写しで、方針の文書ではない。#280）に触る … 設計かコードのどちらか（リスクCでも）
#   3. 方針の文書（.claude/hooks/policy-paths.regex：docs/process/authority.md、policy-paths.regex 自身）に
#      触るPRには、owner-approved ラベル（オーナーだけが付ける）がある
#      ラベルがあるだけでなく、PR のイベントで、そのラベルを最後に付けた（labeled）のが
#      オーナーのアカウント（taiki510）で、エージェントが taiki510-agent に切り替えた後（2026-12-02T02:10Z 以降）で
#      あることを確かめる。それ以外が付けたものは「ない」として扱う（#141）。イベントを読めなければ「確かめられない」
#   4. 承認のラベル（gate-change-approved・owner-approved）は、PR そのものに付いたものだけを数える。PRが閉じるIssue
#      （閉じたIssue、別の変更のためのIssueもありうる）に付いたものは数えない（#145）
#      付けた時点の後の変化は、リポジトリの活動の記録（GitHub の activity API。プッシュの時刻はGitHubの側で記録される）で
#      付けた時点の先端を決めて確かめる（#47・#145）。コミットの日時は書いた人が自由に決められるので使わない。
#      記録を読めなければ「確かめられない」
#      - gate-change-approved：付けた後に、PRの先端が中身のあるコミットへ動いていないこと。付けた後に許すのは、main を
#        衝突なく取り込んだだけのマージコミットへの通常のプッシュだけ。強制プッシュや中身のあるコミットのプッシュがあれば、
#        「付けた後に先端が動いた」として数えない（付け直す）
#      - owner-approved：付けた後に、方針の文書が変わっていないこと（#173）。付けた時点の先端といまの先端とで、方針の
#        文書の中身を手元の git で比べる。方針の文書以外のコミット（衝突の解消、レビューの指摘の直し）は数えない。
#        main の取り込みで方針の文書が変わったときと、手元で中身を読めないときは「変わった」とみなす（厳しい側）
#
# 使い方: .claude/hooks/check-merge-ready.sh <PR番号>
# 終了コード: 0＝取り込んでよい、1＝まだ取り込めない、3＝確かめられない（GitHubに問い合わせられない、時間切れなど）
# 問い合わせ1回ごとの時間の上限は ZERO_CHECK_TIMEOUT 秒（既定 25）。
set -uo pipefail

pr="${1:?PR番号を指定してください}"
here="$(cd "$(dirname "$0")" && pwd)"
root="$(cd "$here/../.." && pwd)"

cannot() { echo "確かめられません：$1" >&2; exit 3; }
# 連想配列（declare -A）と mapfile を使うので bash 4.4 以降が要る。macOS 標準の bash 3.2 では declare -A が失敗したまま
# 先へ進み、「取り込んでよい」と答えうる（#232 で確かめた）。古い bash では、何も確かめずに「確かめられない」で止める。
# Mac で取り込むときは Homebrew の bash を PATH の先頭に置く（docs/process/host-setup.md の「オーナーの端末」）
if (( BASH_VERSINFO[0] < 4 || (BASH_VERSINFO[0] == 4 && BASH_VERSINFO[1] < 4) )); then
  cannot "bash 4.4 以降が要ります（いまは ${BASH_VERSION}）。Mac では Homebrew の bash を PATH の先頭に置いてください（docs/process/host-setup.md）"
fi
command -v jq >/dev/null 2>&1 || cannot "jq がありません"
# クラウドのセッション（CLAUDE_CODE_REMOTE=true）では GitHub への中継が GraphQL を断り、gh pr・gh issue が動かない。
# 同じ働きを REST で行う gh（scripts/cloud/gh-path/gh。関門のファイル）を先に使う（#675）
[[ "${CLAUDE_CODE_REMOTE:-}" == true ]] && PATH="$root/scripts/cloud/gh-path:$PATH"
command -v gh >/dev/null 2>&1 || cannot "gh がありません"
# 問い合わせに時間の上限をかける（フックが打ち切られると止める側に倒れる保証がないため、先に自分で終える）
tmo() { if command -v timeout >/dev/null 2>&1; then timeout "${ZERO_CHECK_TIMEOUT:-25}" "$@"; else "$@"; fi; }

protected_regex="$(tr -d '\r\n' < "$root/scripts/protected-paths.regex" 2>/dev/null)" || cannot "scripts/protected-paths.regex を読めません"
policy_regex="$(tr -d '\r\n' < "$here/policy-paths.regex" 2>/dev/null)" || cannot ".claude/hooks/policy-paths.regex を読めません"
[[ -n "$protected_regex" && -n "$policy_regex" ]] || cannot "関門・方針のファイルの一覧が空です"
# owner-approved を付けてよいアカウントと、それがオーナー本人だと言える時刻（それより前は、エージェントも
# 同じアカウントで書いていた）。変えると関門が緩みうるので、環境変数では変えさせない
owner_login="taiki510"
owner_since="2026-12-02T02:10:00Z"
code_regex='^(src/|tests/|web/|deploy/|scripts/|[^/]+\.(props|slnx|json)$)'
record_regex='^(docs/status/|docs/process/lessons\.md$)'
# 構想の写し（Notion の写し）。方針の文書から外した代わりに、設計かコードの承認を求める（#280）
vision_regex='^docs/vision/'

info="$(tmo gh pr view "$pr" --json headRefOid,headRefName,isCrossRepository,url,author,labels,files,changedFiles,commits,comments,reviews,closingIssuesReferences,body 2>/dev/null)" \
  || cannot "PR #$pr の情報を読めません（gh pr view）"
jq -e '.commits | length > 0' >/dev/null 2>&1 <<<"$info" || cannot "PR #$pr のコミットを読めません"
repo="$(jq -r '.url // ""' <<<"$info" | sed -nE 's#^https://[^/]+/([^/]+/[^/]+)/pull/[0-9]+$#\1#p')"
# gh pr view はファイルを途中まで（100件）しか返さない。取りこぼしたまま判定すると緩い側に倒れるので、件数が changedFiles と
# 合わなければ REST（pulls/<番号>/files）で全ページを読み直し、info の files を入れ替える（#1694）。どちらで読んでも、名前を
# 変えたファイルは新しい名前の1件で、判定は同じ。次のどれかなら、全部は読めていないとして今までどおり止める
#   - changedFiles が数でない、3000件以上（GitHub がこの API で返すのは3000件まで。ちょうど3000件も、切れたものと見分けられない）
#   - 問い合わせの失敗、形の違い、読めた名前の数（重なりを除く。読む間にページがずれると、重なりと抜けが同時に起きる）の食い違い
#   - 読み終えた後のPRの先端かファイルの数が、読み始めと違う（別の中身の一覧を、この先端のものとして判定しないため）
read_all_files() {
  local want all now
  want="$(jq -r '.changedFiles | numbers' <<<"$info" 2>/dev/null)"
  files_why="$(jq -r '"\(.files | length) / \(.changedFiles)"' <<<"$info" 2>/dev/null)件"
  [[ "$want" =~ ^[0-9]+$ ]] || return 1
  (( want < 3000 )) || { files_why+="。GitHub の API で読めるのは3000件まで"; return 1; }
  [[ "$repo" =~ ^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$ ]] || { files_why+="。リポジトリを読めない（url）"; return 1; }
  all="$(tmo gh api --paginate "repos/$repo/pulls/$pr/files?per_page=100" 2>/dev/null)" \
    || { files_why+="。ファイルの一覧（REST）の問い合わせに失敗"; return 1; }
  all="$(jq -cs 'if length > 0 and all(.[]; type == "array") then add else error("形が違う") end
                 | if all(.[]; .filename | type == "string" and . != "") then map({path: .filename}) | unique else error("形が違う") end' <<<"$all" 2>/dev/null)" \
    || { files_why+="。ファイルの一覧（REST）の形が想定と違う"; return 1; }
  files_why="$(jq length <<<"$all") / ${want}件"
  [[ "$(jq length <<<"$all")" == "$want" ]] || return 1
  now="$(tmo gh api "repos/$repo/pulls/$pr" 2>/dev/null)" || { files_why+="。読んだ後のPRの先端を確かめられない"; return 1; }
  jq -es '.[0].headRefOid == .[1].head.sha and .[0].changedFiles == .[1].changed_files' >/dev/null 2>&1 <<<"$info"$'\n'"$now" \
    || { files_why+="。読んでいる間にPRが更新された"; return 1; }
  # 一覧は長いので、コマンドの引数（1つ128KBまで）でなく標準入力で渡す
  info="$(jq -cs '.[0] + {files: .[1]}' <<<"$info"$'\n'"$all" 2>/dev/null)" || return 1
}
files_why=""
jq -e '(.files | length) == .changedFiles' >/dev/null 2>&1 <<<"$info" || read_all_files \
  || cannot "PR #$pr の触ったファイルを全部は読めません（$files_why）。もう一度流しても同じなら、PRを分けてください"
jq -e '.commits[-1].oid == .headRefOid' >/dev/null 2>&1 <<<"$info" \
  || cannot "PR #$pr のコミットを最後まで読めません（コミットが多すぎるか、読んでいる間に更新された）"

ng=()
ok=()
# 別のリポジトリ（フォーク）からのPRか。同じリポジトリだと確かめられたときだけ false にする（分からなければ厳しい側）
cross=true
jq -e '.isCrossRepository == false' >/dev/null 2>&1 <<<"$info" && cross=false

# ---- ラベル（PR と、PRが閉じるIssue と、PRの本文で Refs #N と書いたIssue） ----
# リスクの区分は、PRが閉じるIssueのラベルも見る（厳しい側に倒すため）。承認のラベル（gate-change-approved・
# owner-approved）は、PR そのものに付いたものだけを見る（#145。閉じたIssueや別件のIssueの承認を流用させない）
pr_labels="$(jq -r '.labels[].name' <<<"$info")"
labels="$pr_labels"
for issue in $(jq -r '.closingIssuesReferences[]?.number' <<<"$info"); do
  il="$(tmo gh issue view "$issue" --json labels --jq '.labels[].name' 2>/dev/null)" || cannot "Issue #$issue のラベルを読めません"
  # 別のリポジトリからのPRでは、閉じるIssueの risk:C を数えない（外の人が Closes #N と書くだけで区分を緩められないように。ADR-0061）
  [[ "$cross" == false ]] || il="$(grep -vxF risk:C <<<"$il" || true)"
  labels+=$'\n'"$il"
done
# 設計メモ・実装前の受入テストのPRは、実装のチケットを閉じないよう「Refs #N」で参照する（#170）。閉じるIssueに
# 入らないので、参照先のリスクAだけを厳しい側として足す（リスクCは足さない。Refs で区分を緩められないようにする）。
# 承認のラベルも足さない（#145 と同じく、PR そのものに付いたものだけを数える）
# 文書（docs/ と .md）だけに触るPR（設計メモなど）では足さない。要る役割は文書の決まり（どれか1つ）にし、リスクAの
# チケットの設計メモなら、PMが臨床安全を選んで起こす（#745）。試験のコードに触る受入テストのPRには今までどおり足す（#170）
docs_regex='^docs/|\.md$'
refs_body="$(jq -r '.body // ""' <<<"$info")"
jq -e --arg d "$docs_regex" '(.files | length) > 0 and all(.files[]; .path | test($d))' >/dev/null 2>&1 <<<"$info" && refs_body=""
for issue in $(printf '%s\n' "$refs_body" | LC_ALL=C grep -oiE '(^|[^[:alnum:]_])refs?:?[[:space:]]+#[0-9]+' | grep -oE '[0-9]+$' | sort -un); do
  il="$(tmo gh issue view "$issue" --json labels --jq '.labels[].name' 2>/dev/null)" || cannot "PR の本文の Refs #$issue のIssueのラベルを読めません"
  grep -qxF risk:A <<<"$il" && labels+=$'\n'"risk:A"
done
has_label() { grep -qxF "$1" <<<"$labels"; }
has_pr_label() { grep -qxF "$1" <<<"$pr_labels"; }

risk=B
if has_label risk:A; then risk=A
elif has_label risk:C && ! has_label risk:B; then risk=C
fi

# ---- 触ったファイル ----
files="$(jq -r '.files[].path' <<<"$info")"
touches() { grep -qE "$1" <<<"$files"; }

# ---- 必要な役割 ----
required=()
need_any=false
[[ "$risk" == A ]] && required+=(コード セキュリティ 臨床安全)
touches_gate=false
if touches "$protected_regex"; then
  touches_gate=true
  required+=(コード セキュリティ)
fi
# 別のリポジトリからのPRは、書いた人がこのリポジトリの決まりの外にいるので、触ったファイルやリスクによらず両方に見てもらう（#1060）
[[ "$cross" == true ]] && required+=(コード セキュリティ)
if jq -e '(.author.is_bot // false) or (.author.login | test("dependabot"))' >/dev/null <<<"$info"; then
  required+=(保守)
fi
if [[ "$risk" != C ]]; then
  if touches "$code_regex"; then required+=(コード)
  # grep -q につながない。-q は1行目で読むのをやめるので、一覧が長いと前の grep が書き込みに失敗し、pipefail で「ない」になる（#1694）
  elif [[ -n "$(grep -vE "$record_regex" <<<"$files")" ]]; then need_any=true
  fi
fi
# ---- 承認してよいコミット ----
# 最後の「中身のある」コミットと、その後の、main を衝突なく自動で取り込んだだけのマージコミット（gh pr update-branch など）。
# 後者はレビューした中身を変えないので、承認がそのどれかのハッシュを書いていればよい。
# 衝突を手で直したマージコミットは、直し方を見てもらうために中身のあるコミットとして数える。ただし、手で直したところが
# 衝突した文書（docs/ と .md。関門のファイルと構想の写しを除く）の中だけのものは、承認の照合では数えない（#745。
# 文書の衝突の解消で再確認を起こさない）。
# gate-change-approved の後の確かめでは、今までどおり中身のあるコミットとして数える（label_ok）。
# 手元の git で確かめられないときは、すべて中身のあるコミットとして数える（厳しい側）。
git_dir="${ZERO_GIT_DIR:-$root}"
tmo git -C "$git_dir" fetch -q origin main "+refs/pull/$pr/head" >/dev/null 2>&1 || true
clean_main_merge() { # clean_main_merge <コミット>：main を衝突なく取り込んだだけのマージなら 0
  local m="$1" parents tree
  git -C "$git_dir" cat-file -e "$m^{commit}" 2>/dev/null || return 1
  read -ra parents <<<"$(git -C "$git_dir" rev-list --parents -n1 "$m" 2>/dev/null)"
  (( ${#parents[@]} == 3 )) || return 1
  git -C "$git_dir" merge-base --is-ancestor "${parents[2]}" origin/main 2>/dev/null || return 1
  tree="$(git -C "$git_dir" merge-tree --write-tree "${parents[1]}" "${parents[2]}" 2>/dev/null)" || return 1
  [[ "$tree" == "$(git -C "$git_dir" rev-parse "$m^{tree}" 2>/dev/null)" ]]
}
# docs_only_main_merge <コミット>：main との衝突を手で解いたマージで、手で直したところが衝突したファイルの中だけにあり、
# そのファイルがすべて文書（docs/ と .md）で、関門のファイルにも構想の写し（docs/vision/）にも当たらないなら 0（#745）。
# 手で直したところは、git が自動で取り込んだ結果（衝突の印を含む）と実際のコミットとで中身が違うファイル（git show
# --remerge-diff に出るもの）で見る。次のどれかなら、今までどおり中身のあるコミットとして数える（PR #750 のセキュリティの
# レビュー）：衝突が1つもない取り込み（その中で文書を書き換えたもの）、衝突していないファイルも書き換えたもの、
# 衝突したファイルに文書でないものがあるもの
docs_only_main_merge() {
  local m="$1" out f tree first=true ok=false parents
  local -A conflicted=()
  git -C "$git_dir" cat-file -e "$m^{commit}" 2>/dev/null || return 1
  read -ra parents <<<"$(git -C "$git_dir" rev-list --parents -n1 "$m" 2>/dev/null)"
  (( ${#parents[@]} == 3 )) || return 1
  git -C "$git_dir" merge-base --is-ancestor "${parents[2]}" origin/main 2>/dev/null || return 1
  out="$(mktemp)" || return 1
  # 衝突があると merge-tree は 1 で終わるので終了コードでは見ず、先頭が手元にある木（tree）のハッシュであることで確かめる。
  # 先頭の後ろは衝突したファイルの名前。名前は NUL 区切り・引用符なしで取り出す（日本語名などを取り違えないため。#177 のレビュー）
  git -C "$git_dir" merge-tree --write-tree --name-only --no-messages -z "${parents[1]}" "${parents[2]}" >"$out" 2>/dev/null
  tree=""
  while IFS= read -r -d '' f; do
    if [[ "$first" == true ]]; then tree="$f"; first=false; continue; fi
    conflicted[$f]=1
  done <"$out"
  if [[ "$tree" =~ ^[0-9a-f]{40}$ ]] && git -C "$git_dir" cat-file -e "$tree^{tree}" 2>/dev/null && (( ${#conflicted[@]} > 0 )) \
     && git -C "$git_dir" -c core.quotePath=false diff --no-renames --no-relative --name-only -z "$tree" "$m^{tree}" >"$out" 2>/dev/null; then
    ok=true
    for f in "${!conflicted[@]}"; do
      [[ "$f" =~ $docs_regex && ! "$f" =~ $protected_regex && ! "$f" =~ $vision_regex ]] || { ok=false; break; }
    done
    if [[ "$ok" == true ]]; then
      while IFS= read -r -d '' f; do
        [[ -n "${conflicted[$f]:-}" ]] || { ok=false; break; }   # 衝突していないファイルの書き換え
      done <"$out"
    fi
  fi
  rm -f "$out"
  [[ "$ok" == true ]]
}
# 先端から、衝突なしの取り込みの1つ目の親（取り込む前のPRのブランチ）をたどる。gh の返すコミットの並び順は
# コミットの日時（書く人が自由に決められる）で変わりうるので使わない。並び順の次のものを数えると、日時を過去にした
# 中身のあるコミットの上で main を取り込み、1回でプッシュしたとき、その中身のあるコミットを飛ばしてしまう（#157）
declare -A pr_commit=()   # PR のコミット（完全な形のハッシュ）
while read -r oid; do
  [[ "$oid" =~ ^[0-9a-f]{40}$ ]] || cannot "PR #$pr のコミットのハッシュを読めません"
  pr_commit[$oid]=1
done < <(jq -r '.commits[].oid // ""' <<<"$info")
reviewable=()   # 承認に書かれていてよいハッシュ（完全な形）。先端から古い順
label_ok=()     # gate-change-approved を付けた時点の先端として許すハッシュ。文書だけの衝突の解消も中身のあるコミットに数える
strict=true
oid="$(jq -r '.headRefOid // ""' <<<"$info")"
[[ -n "${pr_commit[$oid]:-}" ]] || cannot "PR #$pr の先端のハッシュを読めません"
while :; do
  reviewable+=("$oid")
  [[ "$strict" == true ]] && label_ok+=("$oid")
  if clean_main_merge "$oid"; then :
  # 別のリポジトリからのPRでは、文書だけの衝突の解消も外の人が書いた中身なので、読み飛ばさない（#1060）
  elif [[ "$cross" == false ]] && docs_only_main_merge "$oid"; then strict=false
  else break; fi
  oid="$(git -C "$git_dir" rev-parse --verify -q "$oid^1" 2>/dev/null)" || break
  # 1つ目の親がPRのコミットでなければ（main のコミットなど）、取り込みそのものを中身のあるコミットとして数える（厳しい側）
  [[ -n "${pr_commit[$oid]:-}" ]] || break
done
content_oid="${reviewable[-1]}"

# ---- 承認のラベル（gate-change-approved・owner-approved） ----
pr_events=""   # PR のイベント（全ページをまとめた配列）
load_pr_events() {
  [[ -n "$pr_events" ]] && return 0
  local ev
  [[ "$repo" =~ ^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$ ]] || cannot "PR #$pr のリポジトリを読めません（url）"
  ev="$(tmo gh api --paginate "repos/$repo/issues/$pr/events?per_page=100" 2>/dev/null)" \
    || cannot "#$pr のイベントを読めません（承認のラベルを付けた人と時刻を確かめられない）"
  pr_events="$(jq -cs 'if length > 0 and all(.[]; type == "array") then add else error("形が違う") end' <<<"$ev" 2>/dev/null)" \
    || cannot "#$pr のイベントの形が想定と違います（承認のラベルを付けた人と時刻を確かめられない）"
}
# last_labeled <ラベル>：PR でそのラベルを最後に付けた（labeled）アカウントと時刻を lab_who・lab_at に入れる。記録がなければ空
last_labeled() {
  local r
  load_pr_events
  r="$(jq -r --arg l "$1" 'map(select(.event == "labeled" and .label.name? == $l))
        | sort_by(.created_at) | last
        | if . == null then "" else "\(.actor.login // "")\t\(.created_at // "")" end' <<<"$pr_events" 2>/dev/null)" \
    || cannot "#$pr のイベントの形が想定と違います（$1 を付けた記録を読めない）"
  lab_who="${r%%$'\t'*}"; lab_at="${r#*$'\t'}"
}
time_regex='^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}Z$'
# PR のブランチへのプッシュの記録（GitHub の activity API）。時刻はGitHubがプッシュを受けた時刻で、コミットの日時ではない
pr_activity=""
load_activity() {
  [[ -n "$pr_activity" ]] && return 0
  local branch head ev
  [[ "$cross" == false ]] \
    || cannot "PR #$pr は別のリポジトリからのPRなので、ブランチへのプッシュの記録を読めない（承認のラベルの後に先端が動いていないかを確かめられない）"
  branch="$(jq -r '.headRefName // ""' <<<"$info")"
  [[ "$branch" =~ ^[A-Za-z0-9._/-]+$ && "$branch" != *..* ]] || cannot "PR #$pr のブランチ名を読めません（$branch）"
  [[ "$repo" =~ ^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$ ]] || cannot "PR #$pr のリポジトリを読めません（url）"
  ev="$(tmo gh api --paginate "repos/$repo/activity?ref=refs/heads/$branch&per_page=100" 2>/dev/null)" \
    || cannot "ブランチ $branch へのプッシュの記録を読めません（activity）"
  pr_activity="$(jq -cs --arg ref "refs/heads/$branch" --arg tr "$time_regex" '
      if length > 0 and all(.[]; type == "array") then add else error("形が違う") end
      | map(select(.ref == $ref))
      | if length > 0 and all(.[]; (.timestamp | type == "string" and test($tr))
                                  and (.after | type == "string" and test("^[0-9a-f]{40}$"))
                                  and (.activity_type | type == "string"))
        then sort_by(.timestamp) else error("形が違う") end' <<<"$ev" 2>/dev/null)" \
    || cannot "ブランチ $branch へのプッシュの記録の形が想定と違うか、空です（activity）"
  head="$(jq -r '.headRefOid' <<<"$info")"
  # 記録の最後（同じ時刻のものが並べば、どれか）が、いまの先端でなければ、記録が追いついていないか、読み違えている
  jq -e --arg h "$head" '(last.timestamp) as $t | any(.[]; .timestamp == $t and .after == $h)' >/dev/null 2>&1 <<<"$pr_activity" \
    || cannot "ブランチ $branch へのプッシュの記録の最後が、PRの先端 ${head:0:7} と合いません（activity）"
}
# moved_since <時刻>：その時刻（ラベルを付けた時刻）の後に、PRの先端が中身のあるコミットへ動いていれば、その説明を moved に入れる。
# 動いていなければ空。次の2つがそろえば、動いていないとみなす。
#   - 付けた時点の先端（その時刻より前の、最後のプッシュの行き先）が、承認してよいコミット（最後の中身のあるコミットと、
#     その後の main の衝突なしの取り込み）のどれか
#   - 付けた時刻以降（同じ秒も含む。前後を決められないので厳しい側）のプッシュが、どれも通常のプッシュ（強制プッシュ
#     でない）で、行き先が main の衝突なしの取り込みのマージコミット
moved_since() {
  local ok_json merge_json
  load_activity
  ok_json="$(printf '%s\n' "${label_ok[@]}" | jq -Rcs 'split("\n") | map(select(. != ""))')"
  merge_json="$(printf '%s\n' "${label_ok[@]:0:${#label_ok[@]}-1}" | jq -Rcs 'split("\n") | map(select(. != ""))')"
  moved="$(jq -r --arg at "$1" --argjson ok "$ok_json" --argjson merges "$merge_json" '
      def member($set): . as $v | any($set[]; . == $v);
      (map(select(.timestamp < $at)) | last) as $b
      | (map(select(.timestamp >= $at)
             | select(.activity_type != "push" or (.after | member($merges) | not)))
         | first) as $x
      | if $x != null then "付けた後に先端が \($x.after[0:7]) に動いた（\($x.timestamp)、\($x.activity_type)）"
        elif $b == null then "付けた時点より前のプッシュの記録がない（付けた時点の先端が分からない）"
        # 同じ秒のプッシュが並べば、どれが最後か決められないので、どれも承認してよいコミットであることを求める
        elif any(.[]; .timestamp == $b.timestamp and (.after | member($ok) | not)) then
          "付けた時点の先端 \($b.after[0:7])（\($b.timestamp) のプッシュ）が、いまの中身のあるコミットではない"
        else "" end' <<<"$pr_activity" 2>/dev/null)" \
    || cannot "プッシュの記録を照らし合わせられません（activity）"
}
# policy_changed_since <時刻>：その時刻（owner-approved を付けた時刻）の後に、方針の文書が変わっていれば、その説明を moved に入れる。
# 変わっていなければ空。付けた時点の先端（その時刻より前の、最後のプッシュの行き先。同じ秒に並べばそのすべて）と、いまの先端とで、
# 方針の文書（policy-paths.regex に合うパス）の中身を手元の git で比べる。方針の文書以外のコミット（衝突の解消、レビューの
# 指摘の直し、強制プッシュでの並べ直し）は数えない（#173）。main を取り込んで main 側の方針の文書の変更が入ったときも
# 「変わった」とみなす（どちらの変更かを見分けないので厳しい側）。手元で中身を読めないときも「変わった」とみなす。
# have_commit <ハッシュ>：手元の git にそのコミットがあるか、origin から取ってこられれば 0
have_commit() {
  [[ "$1" =~ ^[0-9a-f]{40}$ ]] || return 1
  git -C "$git_dir" cat-file -e "$1^{commit}" 2>/dev/null && return 0
  tmo git -C "$git_dir" fetch -q origin "$1" >/dev/null 2>&1 || return 1
  git -C "$git_dir" cat-file -e "$1^{commit}" 2>/dev/null
}
policy_changed_since() {
  local head c f names changed
  local -a b
  load_activity
  head="$(jq -r '.headRefOid' <<<"$info")"
  mapfile -t b < <(jq -r --arg at "$1" '
      (map(select(.timestamp < $at)) | last) as $l
      | if $l == null then empty else .[] | select(.timestamp == $l.timestamp) | .after end' <<<"$pr_activity" 2>/dev/null)
  if (( ${#b[@]} == 0 )); then moved="付けた時点より前のプッシュの記録がない（付けた時点の先端が分からない）"; return; fi
  if ! have_commit "$head"; then moved="いまの先端 ${head:0:7} を手元の git で読めない（方針の文書が変わっていないことを確かめられない）"; return; fi
  moved=""
  for c in "${b[@]}"; do
    if ! have_commit "$c"; then moved="付けた時点の先端 ${c:0:7} を手元の git で読めない（方針の文書が変わっていないことを確かめられない）"; return; fi
    # 名前は NUL 区切り・引用符なしで取り出し、1件ずつ照らす。ASCII 以外の文字（日本語名）・タブ・改行を含む名前を、
    # git が "…\346…" のように引用符で囲んで書き換えたり、行で区切って取り違えたりして、見落とさないため（#177 のレビュー）。
    # --no-relative：設定（diff.relative）で、git_dir の下の一部だけの差分にされないため
    names="$(mktemp)" || { moved="比べるための一時ファイルを作れない"; return; }
    if ! git -C "$git_dir" -c core.quotePath=false diff --no-renames --no-relative --name-only -z "$c" "$head" >"$names" 2>/dev/null; then
      rm -f "$names"; moved="付けた時点の先端 ${c:0:7} といまの先端 ${head:0:7} を比べられない"; return
    fi
    changed=""
    while IFS= read -r -d '' f; do
      [[ "$f" =~ $policy_regex ]] && changed+="${changed:+ }$f"
    done <"$names"
    rm -f "$names"
    if [[ -n "$changed" ]]; then
      moved="付けた時点の先端 ${c:0:7} から、いまの先端 ${head:0:7} までに方針の文書が変わった（$changed）"; return
    fi
  done
}

if [[ "$touches_gate" == true ]]; then
  if ! has_pr_label gate-change-approved; then
    if has_label gate-change-approved; then
      ng+=("関門のファイルに触っているのに、PR に gate-change-approved ラベルがない（PRが閉じるIssueに付いたラベルは数えない）")
    else
      ng+=("関門のファイルに触っているのに gate-change-approved ラベルがない")
    fi
  else
    last_labeled gate-change-approved
    if [[ -z "$lab_at" ]]; then ng+=("gate-change-approved を付けた記録がPRのイベントにない。付け直す")
    elif [[ ! "$lab_at" =~ $time_regex ]]; then ng+=("gate-change-approved を付けた時刻を読めない（$lab_at）")
    else
      moved_since "$lab_at"
      if [[ -z "$moved" ]]; then ok+=("関門のファイルの変更：gate-change-approved あり（$lab_at、その後に中身は変わっていない）")
      else ng+=("gate-change-approved（$lab_at に $lab_who が付けた）の後にPRの中身が変わった：$moved。コード・セキュリティの承認を確かめ直してから、ラベルを外して付け直す"); fi
    fi
  fi
fi

if touches "$policy_regex"; then
  policy_files="$(grep -E "$policy_regex" <<<"$files" | paste -sd' ' -)"
  if ! has_pr_label owner-approved; then
    if has_label owner-approved; then
      ng+=("方針の文書（$policy_files）に触っているのに、PR に owner-approved ラベルがない（PRが閉じるIssueに付いたラベルは、別の変更の承認でありうるので数えない）。オーナーがPRに付けるのを待つ（PMは付けない）")
    else
      ng+=("方針の文書（$policy_files）に触っているのに owner-approved ラベルがない。オーナーの承認を待つ（PMは付けない）")
    fi
  else
    last_labeled owner-approved
    why=""
    if [[ -z "$lab_at$lab_who" ]]; then why="#$pr：付けた記録がイベントにない"
    elif [[ "$lab_who" != "$owner_login" ]]; then why="#$pr：付けたのが $lab_who（$lab_at）"
    elif [[ ! "$lab_at" =~ $time_regex ]]; then why="#$pr：付けた時刻を読めない（$lab_at）"
    elif [[ "$lab_at" < "$owner_since" ]]; then why="#$pr：$owner_login が付けたが、エージェントも同じアカウントで書いていた時期（$lab_at）"
    fi
    if [[ -n "$why" ]]; then
      ng+=("方針の文書（$policy_files）に触っているが、owner-approved をオーナー（$owner_login）が付けていない（$why）。オーナーの承認にならないので、オーナーが付け直すまで待つ（PMは付けない）")
    else
      policy_changed_since "$lab_at"
      if [[ -z "$moved" ]]; then ok+=("方針の文書の変更：owner-approved あり（#$pr に $owner_login が付けた（$lab_at）、その後に方針の文書は変わっていない）")
      else ng+=("方針の文書（$policy_files）に触っているが、owner-approved（$lab_at に $owner_login が付けた）の後に方針の文書が変わった：$moved。オーナーが見た中身ではないので、オーナーが確かめて付け直すまで待つ（PMは外したり付けたりしない）"); fi
    fi
  fi
fi

# 1行1件：時刻<TAB>役割<TAB>結論<TAB>本文の中のハッシュ（空白区切り）。時刻の古い順
# 【レビュー結果】は行の頭（# の見出しや空白は可）にあるものだけを数える。本文の途中で触れたものは数えない
# 書いた人がリポジトリの持ち主（OWNER）か共同作業者（COLLABORATOR）のものだけを数える。関係の分からないものも数えない（ADR-0061）
verdicts="$(jq -r '
  [ (.comments[]? | {t: .createdAt, b: .body, a: .authorAssociation}), (.reviews[]? | {t: .submittedAt, b: .body, a: .authorAssociation}) ]
  | map(select(.b != null and (.a == "OWNER" or .a == "COLLABORATOR")) | . as $c
        | ([$c.b | match("(?:^|\n)[ \t#]*【レビュー結果】[ \t]*([^：:\n]+?)[ \t]*[：:][ \t]*(承認|要修正)")][0]) as $m
        | select($m != null)
        | [$c.t, $m.captures[0].string, $m.captures[1].string,
           ([$c.b | match("(?<![0-9a-zA-Z])[0-9a-f]{7,40}(?![0-9a-zA-Z])"; "g").string] | join(" "))])
  | sort_by(.[0]) | .[] | @tsv' <<<"$info")" || cannot "レビュー結果を読めません"

normalize_role() { # 決まった7つの役割の名前にそろえる。それ以外は空
  case "$1" in
    コード|code|code-reviewer) echo コード ;;
    セキュリティ|security|security-reviewer) echo セキュリティ ;;
    臨床安全|clinical-safety|clinical-safety-reviewer) echo 臨床安全 ;;
    設計|architect) echo 設計 ;;
    保守|devops|maintenance) echo 保守 ;;
    動作確認|qa) echo 動作確認 ;;
    画面|ux-designer) echo 画面 ;;
    *) echo "" ;;
  esac
}
# 承認を、必要な役割にも文書のPRの「どれか1つ」にも数えない役割（最新の要修正だけを止める側に数える。ADR-0019）
not_counted_role() { [[ "$1" == 動作確認 || "$1" == 画面 ]]; }
declare -A latest_verdict=() latest_time=() latest_hashes=() last_fix_hashes=()
while IFS=$'\t' read -r t role verdict hashes; do
  [[ -z "${t:-}" ]] && continue
  known="$(normalize_role "$role")"
  # 役割の名前が分からないもの（PMなど）は、要修正なら止める側に数え、承認には数えない
  if [[ -z "$known" ]]; then
    [[ "$verdict" == 要修正 ]] && ng+=("役割の名前が分からないレビュー結果（$role）が「要修正」（$t）")
    continue
  fi
  latest_verdict[$known]="$verdict"
  latest_time[$known]="$t"
  latest_hashes[$known]="$hashes"
  [[ "$verdict" == 要修正 ]] && last_fix_hashes[$known]="$hashes"   # その役割の最後の要修正が名指したコミット
done <<<"$verdicts"

for role in "${!latest_verdict[@]}"; do
  [[ "${latest_verdict[$role]}" == 要修正 ]] && ng+=("$role の最新のレビュー結果が「要修正」（${latest_time[$role]}）")
done

fresh_approval() { # 役割の最新が承認で、本文に承認してよいコミットのハッシュがある
  local h o
  [[ "${latest_verdict[$1]:-}" == 承認 ]] || return 1
  for h in ${latest_hashes[$1]:-}; do
    for o in "${reviewable[@]}"; do [[ "$o" == "$h"* ]] && return 0; done
  done
  return 1
}
# pr_commits_in <ハッシュ（空白区切り）>：そのうちPRのコミットに当たるものを、完全な形のハッシュで1行ずつ出す
pr_commits_in() {
  local h o
  for h in $1; do
    for o in "${!pr_commit[@]}"; do [[ "$o" == "$h"* ]] && echo "$o"; done
  done | sort -u
}
short="${content_oid:0:7}"
declare -A seen=()
req_roles=()   # 必要な役割（重なりを除いた順）
fresh_roles=() # そのうち、最後の中身のあるコミットのハッシュを書いて承認した役割
for role in "${required[@]}"; do
  [[ -n "${seen[$role]:-}" ]] && continue
  seen[$role]=1
  req_roles+=("$role")
  if fresh_approval "$role"; then ok+=("$role：承認（${latest_time[$role]}、先端を見た）"); fresh_roles+=("$role")
  elif [[ ( "$touches_gate" == true || "$cross" == true ) && ( "$role" == コード || "$role" == セキュリティ ) && "${latest_verdict[$role]:-}" == 承認 ]]; then
    # 関門のファイルに触るPRは、今までどおりコードとセキュリティの両方に先端の承認を求める（PR #750 のセキュリティのレビュー）
    # 別のリポジトリからのPRも同じ（承認の後に外の人が足したコミットを、見ないまま取り込まない。#1060）
    if [[ "$cross" == true ]]; then strict_why="別のリポジトリからのPR"; else strict_why="関門のファイルに触るPR"; fi
    ng+=("${strict_why}なので、$role の承認（${latest_time[$role]}）に、最後の中身のあるコミット $short のハッシュが要る。足したコミットを $role に見てもらい、ハッシュを書いた承認をもらう")
  elif [[ "${latest_verdict[$role]:-}" == 承認 ]]; then
    # 承認の後に中身のあるコミットが足された。差分がこの役割の観点に触れないとPMが決めたなら、承認はそのまま有効（#745）。
    # ただし、承認がこのPRのコミット（強制プッシュで消えていないもの）を名指していて、要修正を書いた役割なら、
    # その要修正と違うコミット（直しの後のコミット）も名指していることを求める
    named="$(pr_commits_in "${latest_hashes[$role]:-}")"
    fixed="$(pr_commits_in "${last_fix_hashes[$role]:-}")"
    if [[ -z "$named" ]]; then
      ng+=("$role の承認（${latest_time[$role]}）に、このPRのコミットのハッシュが書かれていない（書き忘れか、強制プッシュで消えたコミットへの承認）。最後の中身のあるコミット $short を見てもらい、ハッシュを書いた承認をもらう")
    elif [[ -n "$fixed" && -z "$(comm -23 <(printf '%s\n' "$named") <(printf '%s\n' "$fixed"))" ]]; then
      ng+=("$role の承認（${latest_time[$role]}）が、その前の要修正と同じコミットしか名指していない（直しを見た承認になっていない）。直しの後のコミットを見てもらい、ハッシュを書いた承認をもらう")
    else
      ok+=("$role：承認（${latest_time[$role]}、その後に足した差分はこの役割の観点に触れないとPMが判断した前提）")
    fi
  elif [[ -z "${latest_verdict[$role]:-}" ]]; then
    ng+=("$role のレビュー結果がない")
  fi
done
# 承認の後の差分を、どの役割も先端で見ていないPRは取り込まない（#745）
if (( ${#req_roles[@]} > 0 && ${#fresh_roles[@]} == 0 )); then
  ng+=("必要な役割（${req_roles[*]}）のどの承認にも、最後の中身のあるコミット $short のハッシュが書かれていない。承認の後の差分を、少なくとも1つの役割に先端で見てもらい、ハッシュを書いた承認をもらう")
fi
if [[ "$need_any" == true && ${#required[@]} -eq 0 ]]; then
  any=""
  for role in "${!latest_verdict[@]}"; do not_counted_role "$role" && continue; fresh_approval "$role" && any="$role"; done
  if [[ -n "$any" ]]; then ok+=("文書のレビュー：$any が承認")
  else ng+=("最後の中身のあるコミット $short のハッシュを書いた、どの役割の承認もない"); fi
fi
# 構想の写し（docs/vision/）は、オーナーの承認の代わりに、設計かコードの承認を求める（#280）。リスクCでも求める
if touches "$vision_regex"; then
  if fresh_approval 設計; then ok+=("構想の写しの変更：設計が承認")
  elif fresh_approval コード; then ok+=("構想の写しの変更：コードが承認")
  else ng+=("構想の写し（docs/vision/）に触っているのに、最後の中身のあるコミット $short のハッシュを書いた設計かコードの承認がない（#280）"); fi
fi

# ---- 受入テストのブランチ（#620） ----
# CI は、受入テストのブランチ（test/）で試験と文書だけを変えたPRでは、実装がないと落ちるジョブ（バックエンド・画面・
# 通し試験・コンテナ）を流さない。そうしたPRは試験を一度も流していないので取り込まない（試験の直しや、単独で取り込む
# 試験の追加を test/ の名前で出したPRも含む）。決め方は CI と同じ scripts/ci-select-jobs.sh（この検査と同じ作業コピーの版）
head_branch="$(jq -r '.headRefName // ""' <<<"$info")"
selected="$(printf '%s\n' "$files" | "$root/scripts/ci-select-jobs.sh" pull_request "$head_branch" --files 2>/dev/null)" \
  || cannot "流すジョブの選び方（scripts/ci-select-jobs.sh）を動かせません"
grep -qxE 'acceptance=(true|false)' <<<"$selected" || cannot "流すジョブの選び方（scripts/ci-select-jobs.sh）の答えを読めません"
if grep -qx 'acceptance=true' <<<"$selected"; then
  ng+=("受入テストのブランチ（$head_branch）で試験と文書だけを変えたPRなので、CI が試験を流していない（実装がないと落ちるジョブを飛ばした。#620）。受入テストのPRは単独で取り込まず、実装のPRで試験ごと取り込む。試験の直し・追加を単独で取り込むなら、test/ 以外の名前のブランチで出し直す")
fi

# ---- CI ----
head_sha="$(jq -r '.headRefOid' <<<"$info")"
# PRのブランチで動いた実行だけを数える（上の「確かめること」1）。--branch で絞った上で、返った実行のブランチも照らす
# （gh が絞り込みを当てなかったときも、別のブランチの実行を数えない）。見つからなければ「動いていない」として止まる
runs="$(tmo gh run list --commit "$head_sha" --branch "$head_branch" --limit 100 --json workflowName,status,conclusion,createdAt,headBranch 2>/dev/null)" \
  || cannot "CIの結果を読めません（gh run list）"
jq -e 'type == "array"' >/dev/null 2>&1 <<<"$runs" || cannot "CIの結果を読めません（gh run list の出力）"
runs="$(jq -c --arg b "$head_branch" 'map(select(.headBranch == $b))' <<<"$runs" 2>/dev/null)" \
  || cannot "CIの結果を読めません（実行のブランチを照らせない）"
# 必ず動くはずのワークフロー（.github/workflows/ の on: の条件に合わせる）
expected=("Gate guard" "Secrets")
[[ -n "$(grep -vE '^docs/|\.md$' <<<"$files")" ]] && expected+=(CI)   # grep -q につながない（上の need_any と同じ。#1694）
for w in "${expected[@]}"; do
  jq -e --arg w "$w" 'any(.[]; .workflowName == $w)' >/dev/null <<<"$runs" \
    || ng+=("最後のコミットで、PRのブランチ（$head_branch）での $w のワークフローが動いていない（ブランチの名前を変えた後なら、PRを閉じて開き直すなどして動かし直す）")
done
if [[ "$(jq 'length' <<<"$runs")" != 0 ]]; then
  # 同じワークフローが何度も動いた（ラベルでの動かし直しなど）ときは、取り消された回を除いた最後の回だけを見る
  bad="$(jq -r 'group_by(.workflowName) | map(
                  (map(select(.conclusion != "cancelled"))) as $live
                  | if ($live | length) == 0 then {w: .[0].workflowName, s: "取り消された回だけ"}
                    else ($live | max_by(.createdAt)) as $r
                      | {w: $r.workflowName,
                         s: (if $r.status != "completed" then "結果待ち"
                             elif ($r.conclusion == "success" or $r.conclusion == "skipped") then "ok"
                             else $r.conclusion end)}
                    end)
                | map(select(.s != "ok")) | .[] | "\(.w)：\(.s)"' <<<"$runs")"
  if [[ -z "$bad" ]]; then ok+=("CI：動いたものはすべて通過（$(jq -r 'map(.workflowName) | unique | join("・")' <<<"$runs")）")
  else while IFS= read -r line; do ng+=("CIが通っていない：$line"); done <<<"$bad"; fi
fi

# ---- 結果 ----
echo "PR #$pr（リスク$risk、最後の中身のあるコミット $short）"
for line in "${ok[@]}"; do echo "  OK  $line"; done
for line in "${ng[@]}"; do echo "  NG  $line"; done
if [[ ${#ng[@]} -eq 0 ]]; then
  echo "判定：取り込んでよい"
  exit 0
fi
echo "判定：まだ取り込めない"
exit 1
