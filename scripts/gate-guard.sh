#!/usr/bin/env bash
# 関門を弱めうる変更を検知する。検知したら、gate-change-approved ラベルがない限り失敗させる。
# ラベルは、PMが独立レビュー（コードレビューと、必要ならセキュリティ）の承認を確認してから付ける。
# 使い方: scripts/gate-guard.sh <比較元のコミット> <ラベルの有無 true|false>
# 終了コード: 0 = 検知なし、またはラベルあり / 1 = 検知してラベルなし /
#             2 = 判定そのものに失敗（ラベルの有無にかかわらず通さない）
# 試験は scripts/test-gate-guard.sh。
#
# 検査の限界：これは不注意で関門を弱める変更を止めるための、文字列による検査です。悪意ある変更を
# すべて止めるものではありません。たとえば MSBuild のファイルは XML の文字参照（&#84; など）で
# 設定の名前を隠せ、<Exec> で任意のコマンドを動かせます。悪意ある変更は、独立レビュー（コードと
# セキュリティ）で止める前提です。
# CI では scripts/gate-guard-from-base.sh を通して、比較元（main）の版のこのスクリプトと
# protected-paths.regex で動かします（#46）。PR の中でこの2つを書き換えても、そのPR自身は
# 書き換える前の版で検査されます。ただし入口（gate-guard-from-base.sh）とワークフローの定義
# （.github/workflows/gate-guard.yml）は PR 側の版が動くので、そこを書き換えればすり抜けられます。
# このスクリプトが読むファイルを増やすときは、2段階のPRに分けてください（先にファイルだけを足して
# 取り込み、次のPRで gate-guard-from-base.sh の取り出す一覧に足して読むようにする。手順は
# gate-guard-from-base.sh の冒頭と docs/process/workflow.md）。
# main 以外へ向けたPRは、gate-guard-from-base.sh が対象外として止めます（#53）。
set -euo pipefail

base="${1:?比較元のコミットを指定してください}"
approved="${2:-false}"

# 判定に失敗したら、検知した側（通さない側）に倒す。ラベルがあっても通さない。
# 何を承認したのかが分からないまま通すことになるため（#36）。
fail_closed() {
  echo "関門の変更検知に失敗しました: $1" >&2
  echo "判定できないため、ラベルの有無にかかわらず通しません。" >&2
  exit 2
}

work="$(mktemp -d)" || fail_closed "一時フォルダを作れません"
trap 'rm -rf "$work"' EXIT

# 関門そのもの、または関門の強さを決めるファイル（一覧はフックと共通）
regex_file="$(dirname "$0")/protected-paths.regex"
protected_regex="$(tr -d '\n' < "$regex_file")" || fail_closed "関門のファイルの一覧（${regex_file}）を読めません"
[[ -n "$protected_regex" ]] || fail_closed "関門のファイルの一覧（${regex_file}）が空です"

git rev-parse --verify --quiet "${base}^{commit}" >/dev/null \
  || fail_closed "比較元のコミット（${base}）が見つかりません"

findings=()

# ---- 1. 変更されたファイル ----
# -z で区切ると、空白・日本語・引用符を含むパスも、git が引用符や \ooo で包まずにそのまま出す。
# （-z なしでは日本語のパスが "tests/\346..." のように包まれ、^tests/ などに一致しなくなる。#36）
# --raw で、状態に加えて変更前後のモード（種類）も出す（#45）。1件の形は
#   :<前のモード> <後のモード> <前のハッシュ> <後のハッシュ> <状態>\0<パス>\0（R・C は\0<移動先>\0 が続く）
git diff --raw -z --find-renames --no-ext-diff "$base"...HEAD >"$work/names" \
  || fail_closed "変更されたファイルの一覧を取り出せません"

is_test_path() { [[ "$1" =~ (^tests/|\.test\.tsx?$) ]]; }

raw_re='^:([0-7]{6}) ([0-7]{6}) [0-9a-f]+ [0-9a-f]+ ([A-Z][0-9]*)$'
while IFS= read -r -d '' meta; do
  [[ "$meta" =~ $raw_re ]] || fail_closed "変更されたファイルの一覧の形が想定と違います（${meta}）"
  new_mode="${BASH_REMATCH[2]}"
  status="${BASH_REMATCH[3]}"
  IFS= read -r -d '' path || fail_closed "変更されたファイルの一覧の形が想定と違います（${status}）"
  target="$path"
  if [[ "$status" == [RC]* ]]; then
    IFS= read -r -d '' target || fail_closed "変更されたファイルの一覧の形が想定と違います（${status} ${path}）"
  fi
  if [[ "$path" =~ $protected_regex || "$target" =~ $protected_regex ]]; then
    findings+=("関門のファイルを変更: ${status} ${target}")
  fi
  if [[ "$status" == D* ]] && is_test_path "$path"; then
    findings+=("テストファイルを削除: ${path}")
  fi
  if [[ "$status" == R* ]] && is_test_path "$path" && ! is_test_path "$target"; then
    findings+=("テストファイルをテストの場所の外へ移動: ${path} -> ${target}")
  fi
  # 種類の変更（ふつうのファイル → シンボリックリンクなど）は、場所を問わず検知する。/dev/null を
  # 指すリンクに置き換えると事実上テストを消せ、csproj を対象外の拡張子（.xml など）のファイルへの
  # リンクに置き換えると、設定の行がリンク先の側に出て MSBuild の設定の検査にかからない（#45）。
  if [[ "$status" == T* ]]; then
    findings+=("ファイルの種類を変更（シンボリックリンクなど）: ${path}")
  fi
  # 変更後がふつうのファイル（100644・100755）でないものの追加・変更・移動も、場所を問わず検知する。
  # シンボリックリンク（120000）の差分の追加行はリンク先の名前だけで、リンク先の中身は検査されない
  # （#45）。サブモジュール（160000）や知らないモードも、中身を検査できないので検知する（厳しい側）。
  # このリポジトリはシンボリックリンクを使っていない。要るようになったら、場所を限った例外を検討する。
  if [[ "$status" != D* && "$new_mode" != 100644 && "$new_mode" != 100755 ]]; then
    findings+=("ふつうのファイルでないもの（種類 ${new_mode}。シンボリックリンクなど）を追加・変更: ${status} ${target}")
  fi
done <"$work/names"

# ---- 2. 追加された行 ----
# --text: .gitattributes の「*.cs -diff」などでバイナリ扱いにされても、行の差分を出させる。
# --no-ext-diff・--no-textconv: .gitattributes や設定で差し込まれた外部の変換・差分ツールを使わない。
# core.quotePath=true: 特殊な文字を含むファイル名は引用符で包まれ、移行ファイルの例外に一致しなくなる（厳しい側）。
#   MSBuild のファイルかどうかの判定では、包まれた名前を取りこぼすと逆に緩い側に倒れるので、
#   見出しの読み方を分けている（下の awk の「+++ 」の行を参照。#36 のレビュー）。
git -c core.quotePath=true diff --text --no-ext-diff --no-textconv --no-color --find-renames \
  --src-prefix=a/ --dst-prefix=b/ -U0 "$base"...HEAD -- . >"$work/diff" \
  || fail_closed "差分を取り出せません"

# 差分を厳密に読む。各ハンク（@@ -a,b +c,d @@ で始まる変更のかたまり）は、見出しの行数どおりに
# 読み切る。ハンクの中の行は必ず + - \ のどれかで始まるので、追加した行の中身が
# 「+++ b/...」「diff --git ...」「@@ ...」に見えても、見出しとは取り違えない。
# 想定外の行があれば、解析に失敗したとして終了コード 3 を返す（呼び出し側で通さない側に倒す）。
#
# 例外（追加された行から外すもの）は、EF Core が移行のたびに自動生成するファイルの次の行だけ。
#   - src/Modules/<モジュール>/Migrations/ の *.Designer.cs と *ModelSnapshot.cs にある
#     「#pragma warning disable 612, 618」（#19。612・618 は古い API を使っている警告で、
#     生成コードが EF 自身の古い API を呼ぶために入る）
#   - 同じフォルダの <14桁の日時>_<名前>.cs（Designer.cs を含む）と *ModelSnapshot.cs にある
#     「#nullable disable」（#36。EF は生成コードで null 許容の注釈を付けないために入れる）
# 行全体がこの文と完全に一致するときだけ外す。番号が違う・増えている・後ろに何かある行や、
# ほかの場所のファイルは検知する。
#
# MSBuild のファイル（下の msbuild_regex。大文字小文字を区別しない）の追加行は、別の検査のために
# もう1つのファイルにも書き出す。*.csproj.user は csproj の後に自動で読み込まれ、設定を上書きできる。
ef_pragma_regex='^src/Modules/[^/]+/Migrations/[^/]+(\.Designer|ModelSnapshot)\.cs$'
ef_nullable_regex='^src/Modules/[^/]+/Migrations/([0-9]{14}_[^/]+|[^/]+ModelSnapshot)\.cs$'
msbuild_regex='\.(csproj|fsproj|vbproj|proj|props|targets|rsp|user|sln|slnx)$'
: >"$work/added_msbuild"
awk_rc=0
EF_PRAGMA_RE="$ef_pragma_regex" EF_NULLABLE_RE="$ef_nullable_regex" MSBUILD_RE="$msbuild_regex" \
  MSBUILD_OUT="$work/added_msbuild" awk '
    function bad(msg) { printf "差分の %d 行目: %s\n", NR, msg > "/dev/stderr"; failed = 1; exit 3 }
    function count(s) { return (index(s, ",") ? substr(s, index(s, ",") + 1) : 1) + 0 }
    BEGIN { state = "start" }
    # state: start = 最初の diff --git の前 / hdr = ファイルの見出し / hunk = ハンクの中 / after = ハンクを読み切った後
    state == "hunk" && oldleft <= 0 && newleft <= 0 && !/^\\/ { state = "after" }
    state == "hunk" {
      c = substr($0, 1, 1)
      if (c == "+") {
        if (newleft <= 0) bad("ハンクの見出しより追加の行が多い")
        newleft--
        line = substr($0, 2); sub(/\r$/, "", line)
        if (file ~ ENVIRON["EF_PRAGMA_RE"] && line ~ /^[ \t]*#pragma warning disable 612, 618[ \t]*$/) next
        if (file ~ ENVIRON["EF_NULLABLE_RE"] && line ~ /^#nullable disable[ \t]*$/) next
        print line
        if (msbuild) print line > ENVIRON["MSBUILD_OUT"]
        next
      }
      if (c == "-") { if (oldleft <= 0) bad("ハンクの見出しより削除の行が多い"); oldleft--; next }
      if (c == "\\") next
      bad("ハンクの中に想定外の行がある")
    }
    /^diff --git / { state = "hdr"; file = ""; msbuild = 0; next }
    state == "start" { bad("差分の先頭が diff --git でない") }
    state == "after" && /^\\/ { next }
    /^@@ / {
      if (state != "hdr" && state != "after") bad("想定外の場所にハンクの見出しがある")
      if ($0 !~ /^@@ -[0-9]+(,[0-9]+)? \+[0-9]+(,[0-9]+)? @@/) bad("ハンクの見出しを読めない")
      h = $0; sub(/^@@ -/, "", h); split(h, part, " ")
      oldleft = count(part[1]); newleft = count(substr(part[2], 2))
      state = "hunk"; next
    }
    state == "after" { bad("ハンクの後に想定外の行がある") }
    # ここからは state == "hdr"（ファイルの見出し）
    /^Binary files / || /^GIT binary patch/ { bad("バイナリとして扱われた差分がある") }
    # 「+++ 」の見出しのファイル名。git は、空白を含む名前の末尾にタブを足し、特殊な文字（日本語を
    # 含む）を含む名前は "b/..." のように引用符で包む。
    #   file    = 移行ファイルの例外の判定用。包まれた名前は先頭の " が残り、例外に一致しない（厳しい側）。
    #   msbuild = 包みと末尾のタブを外した名前の拡張子で判定する（取りこぼすと緩い側になるため）。
    /^\+\+\+ / {
      raw = substr($0, 5); sub(/\t$/, "", raw)
      file = raw; sub(/^b\//, "", file)
      name = raw; sub(/^"/, "", name); sub(/"$/, "", name); sub(/^b\//, "", name)
      msbuild = (tolower(name) ~ ENVIRON["MSBUILD_RE"])
      next
    }
    { next }
    END {
      if (failed) exit 3
      if (state == "hunk" && (oldleft > 0 || newleft > 0)) bad("差分が途中で終わっている")
    }' <"$work/diff" >"$work/added" || awk_rc=$?
[[ "$awk_rc" -eq 0 ]] || fail_closed "差分を解析できません（終了コード ${awk_rc}）"

# NUL 文字を含む追加行。C# のコンパイラは BOM 付きの UTF-16 のソースを読むが、UTF-16 では ASCII の
# 1文字ごとに NUL が挟まり、下の検査の正規表現がどれも一致しなくなる（#36 のレビュー）。ふつうの
# テキストのソースに NUL は入らないので、あれば検知する（厳しい側）。「+」で始まる行は、追加行か
# 「+++ 」の見出し（特殊な文字は引用符の中で \ooo になるので NUL を含まない）だけ。
# 影響：差分は --text で出すので、画像・フォントなどのバイナリのファイルを足すPRも、ほぼ必ずここで
# 検知される（関門のファイルに触れていなくても、ラベルとレビューが要る。#42 のレビュー）。除外を
# 入れるなら、拡張子だけでなく決まった場所（web/public/ など）との組に限る。拡張子だけだと、
# UTF-16 のソースを .png の名前で置いて MSBuild から取り込む抜けができる。
nul_bytes="$( { grep -a -e '^+' -- "$work/diff" || [[ $? -eq 1 ]]; } | LC_ALL=C tr -cd '\000' | wc -c)" \
  || fail_closed "追加行の NUL 文字を数えられません"
[[ "$nul_bytes" =~ ^[[:space:]]*[0-9]+[[:space:]]*$ ]] || fail_closed "追加行の NUL 文字を数えられません（${nul_bytes}）"
if (( nul_bytes > 0 )); then
  findings+=("NUL 文字を含む行を追加（UTF-16 などで保存したファイルは、抑制の記述が検査をすり抜けうる）")
fi

# detect <検査するファイル> <grep の追加の指定> <正規表現> <見つかったときの説明>
# grep の終了コードは 0 = 見つかった、1 = 見つからない、それ以外 = 失敗。失敗は通さない側に倒す。
detect() {
  local file="$1" re="$3" msg="$4" rc=0 opts=()
  [[ -n "$2" ]] && opts=("$2")
  grep -qE "${opts[@]}" -e "$re" -- "$file" || rc=$?
  case "$rc" in
    0) findings+=("$msg") ;;
    1) ;;
    *) fail_closed "検査（${msg}）を実行できません（grep の終了コード ${rc}）" ;;
  esac
}

# C# の試験を飛ばす・CI の既定の流し方から外す書き方（xUnit v3）。
#   - 属性の最初の引数の Skip と、文字列を渡す Skip = "…"
#   - 実行時の Assert.Skip・SkipWhen・SkipUnless（#681）
#   - 属性や理論の行の Skip・SkipType・SkipWhen・SkipUnless・SkipExceptions・Explicit への代入（#684）。
#     何番目の引数か、値が何か（定数・$"…"・false）を問わず検知する（厳しい側）。比較（==）と => は含めない
#   - 理論の行の WithSkip・WithExplicit（#684）
# 行ごとの検査なので、名前と = の間で改行した書き方は見ない（わざと隠す書き方と同じく、レビューで止める）。
detect "$work/added" "" '\[Fact\(Skip|\[Theory\(Skip|Skip *= *"|Assert\.Skip(When|Unless)?[[:space:]]*\(|\b(Skip(Type|When|Unless|Exceptions)?|Explicit)[[:space:]]*=([^=>]|$)|\bWith(Skip|Explicit)[[:space:]]*[(<]' "C#のテストをスキップする記述を追加"
detect "$work/added" "" '\b(it|test|describe)\.(skip|todo)\(|\bx(it|describe)\(' "画面のテストをスキップする記述を追加"
# C# の前処理指令は # の後や語の間に空白を置ける（「# pragma  warning disable」も有効）
detect "$work/added" "" '#[[:space:]]*pragma[[:space:]]+warning[[:space:]]+disable|SuppressMessage|NoWarn|oxlint-disable|@ts-(ignore|expect-error)' "警告・型検査を抑制する記述を追加"
detect "$work/added" "" '#[[:space:]]*nullable[[:space:]]+disable' "null 許容の検査を切る記述（#nullable disable）を追加"
# gitleaks は「gitleaks:allow」を含む行を検査しない（設定ファイルを通さずに秘密情報の検査を外せる）。
# 設定ファイル（.gitleaks.toml・.gitleaksignore）は protected-paths.regex で検知する。大文字小文字は区別しない（厳しい側）。
detect "$work/added" "-i" 'gitleaks:allow' "秘密情報の検査を外す記述（gitleaks:allow）を追加"
# MSBuild のファイルで、警告・解析・null 許容の強さを決める設定に触れる行。値が何でも検知する
# （false や disable だけでなく、$(変数) を介した書き方もあるため）。名前は大文字小文字を区別しない。
# Import・ImportDirectoryBuildProps・CustomBefore/AfterMicrosoft* なども含める。対象外の拡張子の
# ファイルを取り込んだり、ルートの Directory.Build.props を読まないようにしたりして、設定を外せるため。
detect "$work/added_msbuild" "-i" '\b(Nullable|TreatWarningsAsErrors|CodeAnalysisTreatWarningsAsErrors|MSBuildTreatWarningsAsErrors|WarningsNotAsErrors|WarningsAsErrors|MSBuildWarningsAsMessages|MSBuildWarningsAsErrors|WarningLevel|RunAnalyzers|RunAnalyzersDuringBuild|RunAnalyzersDuringLiveAnalysis|RestorePackagesWithLockFile|EnableNETAnalyzers|EnforceCodeStyleInBuild|AnalysisLevel[A-Za-z]*|AnalysisMode[A-Za-z]*|CodeAnalysisRuleSet|GlobalAnalyzerConfigFiles|EditorConfigFiles|NuGetAudit[A-Za-z]*|Import[A-Za-z]*|CustomBeforeMicrosoft[A-Za-z]*|CustomAfterMicrosoft[A-Za-z]*|DirectoryBuild[A-Za-z]*Path|MSBuildProjectExtensionsPath)\b|warnaserror|nowarn' "MSBuild のファイルで警告・解析・null 許容の設定を変更"

if [[ ${#findings[@]} -eq 0 ]]; then
  echo "関門を弱めうる変更はありません。"
  exit 0
fi

echo "関門を弱めうる変更を検知しました:"
printf '  - %s\n' "${findings[@]}"

if [[ "$approved" == "true" ]]; then
  echo "gate-change-approved ラベルがあるため通過させます（独立レビュー済みの前提）。"
  exit 0
fi

echo "独立レビューで妥当と確認されたら、PMが gate-change-approved ラベルを付けてください。"
exit 1
