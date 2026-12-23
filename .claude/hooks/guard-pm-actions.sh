#!/usr/bin/env bash
# PreToolUse（Bash。全セッション・全担当にかかる）：PRの取り込みと main への直接プッシュを、機械で確かめてから通す。
#   - gh pr merge <番号>：check-merge-ready.sh が「取り込んでよい」と判定しなければ止める。
#     1回のコマンドで取り込めるのは1件だけ（2件以上は「1件ずつ」で止める）。番号を1つに決められない書き方も止める
#   - main へのプッシュ：送ろうとしている main のコミットに、docs/status/ と docs/process/lessons.md 以外の
#     ファイルが含まれていれば止める（それ以外はPRを通す決まり。.claude/skills/pm-cycle/SKILL.md の手順7）
#     送り先は main・+main・refs/heads/main・<何か>:main などを main とみなす。git -C <パス> と、
#     コマンドの中の cd <パス> は、そのフォルダで確かめる。行き先を決められない（cd の先が変数など）ときは止める。
#     main への強制プッシュ（+・--force*・-f）と、origin/main が送るものの祖先でないプッシュも止める
#   - if・then・do・{・! などシェルの予約語の後ろも同じに見る。判定できない形（xargs gh pr merge など）で
#     gh … pr … merge や git … push の語の並びがあれば、止める側に倒す
#   - コマンド置換（$( … ) と ` … `。二重引用符の中のもの、区切りを引用符で囲まないヒアドキュメント <<EOF の
#     本文のものも）の中身も、別のコマンドとして同じに見る。<<'EOF' の本文と一重引用符の中は動かないので見ない
#   - 見落としうる形（引用符や注釈の中の <<EOF で後ろの行を読み飛ばしたもの、区切りの行がないヒアドキュメント、
#     case を含むコマンド置換、閉じていない引用符）は、止める側に倒す
# オーナーの Mac の端末では macOS 標準の bash 3.2 で動くので、bash 3.2 でも動く書き方にする（空の配列は
# ${a[@]+"${a[@]}"} で展開する、mapfile・連想配列・${x,,} を使わない、case の模様の esac は引用符で囲む）。
# CI が bash 3.2 のコンテナで試す（.claude/hooks/test-old-bash.sh。#232）
# GitHub の側では main の削除と強制プッシュだけを止めている（ADR-0061）。取り込みの条件は、エージェントの側のこのフックで確かめる。
# うっかりの取り込みを防ぐためのもので、わざと回り道をする操作（gh api での取り込み、eval、ヒアドキュメントを
# 渡したシェル、サブシェルを抜けた後の cd の巻き戻りなど）までは見ない（docs/process/workflow.md）。
set -uo pipefail

input="$(cat)"
# 該当しないコマンドはすぐ通す（ほとんどの Bash の呼び出しはここで終わる）
case "$input" in
  *merge*|*push*) ;;
  *) exit 0 ;;
esac
# jq がない環境（jq を入れていないオーナーの端末など）では確かめずに通す。仮想マシンには必ずある（他のフックも使う）
command -v jq >/dev/null 2>&1 || exit 0

block() { printf '%s\n' "$@" >&2; exit 2; }

cmd="$(jq -r '.tool_input.command // empty' <<<"$input")"
cwd="$(jq -r '.cwd // empty' <<<"$input")"
# gh …merge も git …push も含まないコマンドは、語に分けずに通す（長いコマンドで遅くならないように）
re_maybe='gh.*merge|git.*push'
[[ "$cmd" =~ $re_maybe ]] || exit 0
[[ -n "$cwd" && -d "$cwd" ]] || cwd="$PWD"
here="$(cd "$(dirname "$0")" && pwd)"

# ---- コマンドを語に分ける（引用符を外す。; & | ( ) 改行は区切り、リダイレクトは印に置き換える） ----
# 語ごとに「変数・コマンド置換を含む（中身を決められない）」かを TDYN に持つ。
SEP=$'\x1e'        # 区切り
REDIR_T=$'\x1fR'   # 後ろに行き先の語が続くリダイレクト（> file、2>file、<<EOF）
REDIR_N=$'\x1fr'   # 行き先の語が続かないリダイレクト（2>&1）
NL=$'\n'
TAB=$'\t'
re_space="^[ $TAB]+"
re_sep="^[;&|()$NL]"
re_redir_n="^[0-9]*[<>]+&[0-9-]+"
re_redir_t="^[0-9]*[<>]+"
re_comment="^#[^$NL]*"
re_squote="^'([^']*)'"
re_escape='^\\(.)'
# 語の中身。$ とバッククオートは別に見る（コマンド置換 $( … ) と ` … ` の中身を取り出すため）
re_word="^[^ $TAB$NL;&|()<>'\"\\\\\$\`]+"
re_dq_plain='^[^"\\$`]+'        # 二重引用符の中で、特別な意味のない文字の並び
re_sub_plain="^[^()'\"\\\\\`]+"  # $( … ) の中で、括弧・引用符・\・バッククオート以外の並び
re_bq_plain='^[^`\\]+'          # ` … ` の中で、バッククオートと \ 以外の並び
re_hd_plain='^[^$`\\]+'         # 引用符なしのヒアドキュメントの本文で、特別な意味のない文字の並び
re_case='(^|[^[:alnum:]_])case([^[:alnum:]_]|$)'

# ---- コマンド置換の中身を取り出す ----
# 見つけた中身は SUBS に、それを含む語の位置（SUB_AT）は SUBIDX に入れる（呼び出し側で local にする）。
# 中身は analyze で同じに見るので、入れ子の内側（SUB_NEST が 2 以上）は記録しない（二重に数えないため）。
SUB_NEST=0
# 置換の中に case があれば SUB_CASE=true にする（case の枝の ) を置換の終わりと取り違えうるため。analyze で受け皿にかける）
record_sub() {
  if (( SUB_NEST == 1 )); then
    SUBS+=("$1"); SUBIDX+=("$SUB_AT")
    [[ "$1" =~ $re_case ]] && SUB_CASE=true
  fi
  return 0
}

scan_sub() { # scan_sub <$( の後ろの文字列> → SUB_LEN（対応する ) までの長さ）。閉じていなければ残りすべて
  local t="$1" depth=1 n=0 step
  ((++SUB_NEST))
  while [[ -n "$t" ]]; do
    if [[ "$t" =~ $re_sub_plain ]]; then step=${#BASH_REMATCH[0]}
    else
      case "${t:0:1}" in
        '(') ((++depth)); step=1 ;;
        ')') ((--depth)); step=1
             if (( depth == 0 )); then record_sub "${1:0:n}"; ((--SUB_NEST)); SUB_LEN=$((n + 1)); return 0; fi ;;
        "'") if [[ "$t" =~ $re_squote ]]; then step=${#BASH_REMATCH[0]}; else step=${#t}; fi ;;
        '"') scan_dquote "$t"; step=$DQ_LEN ;;
        '`') scan_bq "${t:1}"; step=$((1 + BQ_LEN)) ;;
        *) step=2 ;;   # \ と次の1文字
      esac
    fi
    ((n += step)); t="${t:step}"
  done
  record_sub "$1"; ((--SUB_NEST)); SUB_LEN=${#1}
}

scan_bq() { # scan_bq <` の後ろの文字列> → BQ_LEN（閉じる ` までの長さ）。閉じていなければ残りすべて
  local t="$1" n=0 step body
  ((++SUB_NEST))
  while [[ -n "$t" ]]; do
    if [[ "$t" =~ $re_bq_plain ]]; then step=${#BASH_REMATCH[0]}
    elif [[ "$t" == '`'* ]]; then
      body="${1:0:n}"; record_sub "${body//\\\`/\`}"; ((--SUB_NEST)); BQ_LEN=$((n + 1)); return 0
    else step=2; fi   # \ と次の1文字
    ((n += step)); t="${t:step}"
  done
  record_sub "$1"; ((--SUB_NEST)); BQ_LEN=${#1}
}

scan_dquote() { # scan_dquote <" で始まる文字列> → DQ_TEXT（中身）・DQ_LEN（閉じる " までの長さ）。閉じていなければ失敗
  local t="${1:1}" text="" n=1 step
  while [[ -n "$t" ]]; do
    if [[ "$t" =~ $re_dq_plain ]]; then step=${#BASH_REMATCH[0]}
    elif [[ "$t" == '"'* ]]; then DQ_TEXT="$text"; DQ_LEN=$((n + 1)); return 0
    elif [[ "$t" == '$('* ]]; then scan_sub "${t:2}"; step=$((2 + SUB_LEN))
    elif [[ "$t" == '`'* ]]; then scan_bq "${t:1}"; step=$((1 + BQ_LEN))
    elif [[ "$t" == '\'* ]]; then
      # bash と同じく、$ ` " \ の前の \ は外し、\ と改行（行の継続）は除く。それ以外の \ は残す
      step=2
      case "${t:1:1}" in
        '$'|'`'|'"'|'\') text+="${t:1:1}"; ((n += step)); t="${t:step}"; continue ;;
        "$NL") ((n += step)); t="${t:step}"; continue ;;
      esac
    else step=1; fi   # $ だけ（$x、${x} など）
    text+="${t:0:step}"; ((n += step)); t="${t:step}"
  done
  DQ_TEXT="$text"; DQ_LEN=$n; return 1
}

scan_hd_body() { # scan_hd_body <本文>：区切りを引用符で囲まないヒアドキュメントの本文から、コマンド置換の中身を取り出す
  # 本文の ' と " は引用符ではない。\ は $ ` \ の前でだけ効く（\$( と \` は置換にならない）
  local t="$1" step
  while [[ -n "$t" ]]; do
    if [[ "$t" =~ $re_hd_plain ]]; then step=${#BASH_REMATCH[0]}
    elif [[ "$t" == '$('* ]]; then scan_sub "${t:2}"; step=$((2 + SUB_LEN))
    elif [[ "$t" == '`'* ]]; then scan_bq "${t:1}"; step=$((1 + BQ_LEN))
    elif [[ "$t" == '\'* ]]; then step=2
    else step=1; fi   # $ だけ
    t="${t:step}"
  done
}

# ヒアドキュメント（<<EOF の次の行から EOF の行まで）の本文は、コマンドとしては読まない（長い文章で遅くならないように）。
# strip_heredocs は本文を除き、<<EOF を「<< 印 番号」に置き換える。本文は HD_BODY、区切りに引用符（' " \）が
# あったかは HD_KIND（q・u）、本文として読み飛ばした行があったかは HD_SKIP、tokenize が実際にリダイレクトの
# 行き先として読んだかは HD_USED に、番号ごとに持つ（入れ子の置換の中で読むこともあるので、全体で1つ）。
HDMARK=$'\x1c'
HDSEP=$'\x1d'
HD_BODY=(); HD_KIND=(); HD_SKIP=(); HD_USED=()
strip_heredocs() { # strip_heredocs <番号の始まり>（標準入力から読む）→ 除いた文字列、続けて HDSEP＋種類＋読み飛ばし＋本文 の並び
  awk -v base="$1" -v mark="$HDMARK" -v sep="$HDSEP" '
    BEGIN { n = 0 }   # 配列の添字に使うので数として始める（未設定のままだと "" になる）
    skip { line = $0; if (strip) sub(/^\t+/, "", line)
           if (line == delim) { skip = 0; skipped[n - 1] = 1; next }
           skipped[n - 1] = 2; body[n - 1] = body[n - 1] (started ? "\n" : "") $0; started = 1; next }
    { t = $0; gsub(/<<</, "\001\001\001", t)   # <<< はヒアドキュメントではない（位置がずれないよう同じ長さで置き換える）
      if (match(t, /<<-?[ \t]*[A-Za-z_\047"\\][A-Za-z0-9_\047"\\]*/)) {
        d = substr(t, RSTART, RLENGTH); strip = (d ~ /^<<-/)
        sub(/^<<-?[ \t]*/, "", d)
        kind[n] = (d ~ /[\047"\\]/) ? "q" : "u"
        gsub(/[\047"\\]/, "", d); delim = d; skip = 1; started = 0; body[n] = ""; skipped[n] = 0
        $0 = substr($0, 1, RSTART - 1) "<<" mark (base + n) substr($0, RSTART + RLENGTH)
        n++ }
      print }
    END { for (i = 0; i < n; i++) printf "%s%s%d%s", sep, kind[i], skipped[i], body[i] }'
}

hd_split() { # hd_split <strip_heredocs の出力> → HD_TEXT（除いた文字列）。本文などを HD_* に足す
  local rest b
  HD_TEXT="${1%%"$HDSEP"*}"
  rest="${1:${#HD_TEXT}}"
  while [[ "$rest" == "$HDSEP"* ]]; do
    rest="${rest:1}"; b="${rest%%"$HDSEP"*}"; rest="${rest:${#b}}"
    HD_KIND+=("${b:0:1}"); HD_SKIP+=("${b:1:1}"); HD_BODY+=("${b:2}"); HD_USED+=(false)
  done
}

tokenize() { # tokenize <文字列> → TOK・TDYN（呼び出し側で local にする）
  local LC_ALL=C   # 1バイトずつ数えて速くする（日本語の長い本文で遅くならないように）
  local s cur="" have=false dyn=false m
  # awk が失敗した、または中身のある入力なのに出力が空のときは、何も確かめずに通さず止める（#497。BSD 系の awk など）
  local hd_out
  hd_out="$(strip_heredocs "${#HD_BODY[@]}" <<<"$1")" \
    || block "ヒアドキュメントの処理（awk）が失敗したため、コマンドを確かめられません。止めます。"
  if [[ -z "$hd_out" && "$1" == *[![:space:]]* ]]; then
    block "ヒアドキュメントの処理（awk）の出力が空のため、コマンドを確かめられません。止めます。"
  fi
  hd_split "$hd_out"
  s="$HD_TEXT"
  flush() { if [[ "$have" == true ]]; then TOK+=("$cur"); TDYN+=("$dyn"); fi; cur=""; have=false; dyn=false; }
  while [[ -n "$s" ]]; do
    if [[ "$s" =~ $re_space ]]; then flush
    elif [[ "$s" =~ $re_sep ]]; then flush; TOK+=("$SEP"); TDYN+=(false)
    elif [[ "$have" == false && "$s" =~ $re_comment ]]; then : # 語の頭の # から行末までは注釈
    elif [[ "$s" =~ $re_redir_n || "$s" =~ $re_redir_t ]]; then
      m="${BASH_REMATCH[0]}"
      # 2>&1 の 2 のように、直前の数字はリダイレクトの一部
      if [[ "$have" == true && "$cur" =~ ^[0-9]+$ ]]; then cur=""; have=false; dyn=false; else flush; fi
      if [[ "$m" == *"&"* ]]; then TOK+=("$REDIR_N"); else TOK+=("$REDIR_T"); fi
      TDYN+=(false)
    elif [[ "$s" =~ $re_squote ]]; then cur+="${BASH_REMATCH[1]}"; have=true
    elif [[ "$s" == '"'* ]]; then
      # 二重引用符：中の $( … ) と ` … ` は中身を取り出して、別のコマンドとして見る
      SUB_AT=${#TOK[@]}
      if ! scan_dquote "$s"; then cur+="$s"; have=true; dyn=true; TOK_OPEN=true; break; fi
      cur+="$DQ_TEXT"; have=true
      [[ "$DQ_TEXT" == *[\$\`]* ]] && dyn=true
      s="${s:DQ_LEN}"; continue
    elif [[ "$s" == '$('* ]]; then # 引用符なしのコマンド置換
      SUB_AT=${#TOK[@]}; scan_sub "${s:2}"
      cur+="${s:0:2+SUB_LEN}"; have=true; dyn=true
      s="${s:2+SUB_LEN}"; continue
    elif [[ "$s" == '`'* ]]; then  # 引用符なしのバッククオート
      SUB_AT=${#TOK[@]}; scan_bq "${s:1}"
      cur+="${s:0:1+BQ_LEN}"; have=true; dyn=true
      s="${s:1+BQ_LEN}"; continue
    elif [[ "$s" == '$'* ]]; then  # $x、${x} など（中身を決められない）
      cur+='$'; have=true; dyn=true
      s="${s:1}"; continue
    elif [[ "$s" =~ $re_escape ]]; then
      # 行末の \ と改行（行の継続）は、bash と同じく取り除く（語の中身にも区切りにもしない）
      if [[ "${BASH_REMATCH[1]}" != "$NL" ]]; then cur+="${BASH_REMATCH[1]}"; have=true; fi
    elif [[ "$s" =~ $re_word ]]; then
      m="${BASH_REMATCH[0]}"
      if [[ "$m" =~ ^$HDMARK([0-9]+)$ ]]; then
        # ヒアドキュメントの印：区切りを引用符で囲まないものは、本文のコマンド置換を、このコマンドより先に見る
        m="${BASH_REMATCH[1]}"; HD_USED[m]=true
        if [[ "${HD_KIND[m]}" == u ]]; then SUB_AT=${#TOK[@]}; scan_hd_body "${HD_BODY[m]}"; fi
        m="${HDMARK}${m}"
      fi
      cur+="$m"; have=true
      s="${s:${#m}}"; continue
    else # 閉じていない引用符など：残りをまとめて1語にし、中身を決められないものとして扱う（analyze で受け皿にかける）
      cur+="$s"; have=true; dyn=true; TOK_OPEN=true; break
    fi
    s="${s:${#BASH_REMATCH[0]}}"
  done
  flush
}

# ---- 語の並びを、コマンドごとに見る ----
merges=()      # 取り込むPR番号（決められなかったものは "?理由"）
pushes=()      # main へ送るコミットの範囲を確かめる作業（"フォルダ<TAB>送るもの"。決められなければ "?理由"）
dir="$cwd"     # cd を追う。決められなくなったら空

resolve_dir() { # resolve_dir <基準> <パス> → 絶対パス（なければ失敗）
  local base="$1" p="$2"
  [[ -n "$base" ]] || return 1
  case "$p" in
    "~") p="$HOME" ;;
    "~/"*) p="$HOME/${p#\~/}" ;;
    /*) ;;
    *) p="$base/$p" ;;
  esac
  [[ -d "$p" ]] || return 1
  (cd "$p" 2>/dev/null && pwd)
}

merge_target() { # merge_target <語...>（gh pr merge の後ろ）→ PR番号、または ?理由
  local -a w=("$@") d=("${wdyn[@]:3}")
  local i n=${#w[@]} t pos=()
  for ((i = 0; i < n; i++)); do
    t="${w[i]}"
    case "$t" in
      "$REDIR_T") ((++i)); continue ;;
      "$REDIR_N") continue ;;
    esac
    if [[ "${d[i]}" == true ]]; then echo "?変数やコマンド置換を含む引数（$t）"; return; fi
    case "$t" in
      -R|--repo|--repo=*) echo "?別のリポジトリ（-R）の取り込み"; return ;;
      -t|--subject|-b|--body|-F|--body-file|-A|--author-email|--match-head-commit) ((++i)) ;;
      --*=*) ;;
      --admin|--auto|--disable-auto|--delete-branch|--merge|--rebase|--squash) ;;
      -[mrsd]|-[mrsd][mrsd]|-[mrsd][mrsd][mrsd]) ;;
      -*) echo "?知らないオプション（$t）"; return ;;
      *) pos+=("$t") ;;
    esac
  done
  if (( ${#pos[@]} == 0 )); then echo "?PR番号がない"; return; fi
  if (( ${#pos[@]} > 1 )); then echo "?PR番号らしい引数が2つ以上（${pos[*]}）"; return; fi
  t="${pos[0]}"
  if [[ "$t" =~ ^#?([0-9]+)$ || "$t" =~ ^https://github\.com/[^/]+/[^/]+/pull/([0-9]+)/?$ ]]; then
    echo "${BASH_REMATCH[1]}"
  else echo "?PR番号でない引数（$t）"; fi
}

push_targets() { # push_targets <フォルダ> <語...>（git push の後ろ）→ pushes に足す
  local gdir="$1"; shift
  local -a w=("$@") d=(${pdyn[@]+"${pdyn[@]}"})   # 引数のない git push では空（bash 3.2 の set -u でも落ちない書き方。#232）
  local i n=${#w[@]} t all=false del=false force=false pos=() src dst branch pushref
  local forcemsg="?main への強制プッシュ（+ や --force・--force-with-lease・-f）。main のコミットを消しうるため、フックでは通さない"
  if [[ -z "$gdir" ]]; then pushes+=("?プッシュする作業コピーを決められない（cd や -C の先が変数・存在しないフォルダなど）"); return; fi
  for ((i = 0; i < n; i++)); do
    t="${w[i]}"
    case "$t" in
      "$REDIR_T") ((++i)); continue ;;
      "$REDIR_N") continue ;;
    esac
    if [[ "${d[i]}" == true ]]; then pushes+=("?変数やコマンド置換を含む引数（$t）"); return; fi
    case "$t" in
      -o|--push-option|--repo|--receive-pack|--exec) ((++i)) ;;
      --all|--mirror|--branches) all=true ;;
      -d|--delete) del=true ;;
      --force|--force-with-lease|--force-with-lease=*|--force-if-includes) force=true ;;
      --*) ;;
      -*f*) force=true ;;   # -f と、-uf のようにまとめた短いオプション
      -*) ;;
      *) pos+=("$t") ;;
    esac
  done
  branch="$(git -C "$gdir" rev-parse --abbrev-ref HEAD 2>/dev/null || true)"
  if [[ "$all" == true ]]; then
    if [[ "$force" == true ]]; then pushes+=("$forcemsg"); else pushes+=("$gdir"$'\t'"main"); fi
  fi
  if (( ${#pos[@]} <= 1 )); then # 送り先の指定なし：今のブランチ（またはその送り先）
    pushref="$(git -C "$gdir" rev-parse --symbolic-full-name '@{push}' 2>/dev/null || true)"
    if [[ "$branch" == main || "$pushref" =~ ^refs/remotes/[^/]+/main$ ]]; then
      if [[ "$force" == true ]]; then pushes+=("$forcemsg"); else pushes+=("$gdir"$'\t'"HEAD"); fi
    fi
    return
  fi
  local plus
  for t in "${pos[@]:1}"; do
    plus=false
    [[ "$t" == +* ]] && plus=true
    t="${t#+}"
    if [[ "$t" == *:* ]]; then src="${t%%:*}"; dst="${t#*:}"
    else src="$t"; dst="$t"; [[ "$t" == HEAD || "$t" == @ ]] && dst="$branch"
    fi
    case "$dst" in
      main|heads/main|refs/heads/main) ;;
      *) continue ;;
    esac
    if [[ -z "$src" || "$del" == true ]]; then pushes+=("?main を消すプッシュ"); continue; fi
    if [[ "$force" == true || "$plus" == true ]]; then pushes+=("$forcemsg"); continue; fi
    pushes+=("$gdir"$'\t'"$src")
  done
}

segment() { # segment：wseg・wdyn（1つのコマンドの語）を見る
  local -a w=("${wseg[@]}") d=("${wdyn[@]}")
  local i=0 n=${#w[@]} j k m base seen=false
  # 前置き（シェルの予約語 if・then・do・{・! など、環境変数の代入、env・command・time・nohup・sudo・exec、
  # timeout <時間>）を飛ばす。for・case・select の語の並び（for x in …）は区切りの前で終わり、
  # 中のコマンドは do や ) の後ろの別のコマンドとして見る
  while (( i < n )); do
    case "${w[i]}" in
      # esac は引用符で囲む（bash 3.2 は case の模様に裸の esac があると構文の誤りにする。#232）
      if|then|else|elif|do|while|until|'!'|'{'|'}'|done|fi|'esac') ((++i)) ;;
      env|command|time|nohup|sudo|exec) ((++i)) ;;
      timeout) ((++i)); while (( i < n )) && [[ "${w[i]}" == -* ]]; do ((++i)); done; ((++i)) ;;
      *) [[ "${w[i]}" =~ ^[A-Za-z_][A-Za-z0-9_]*= ]] && ((++i)) || break ;;
    esac
  done
  (( i < n )) || return
  w=("${w[@]:i}"); d=("${d[@]:i}"); n=${#w[@]}
  # /usr/bin/gh のようにパスで呼んだものも、同じコマンドとして見る
  case "${w[0]}" in */gh|*/git) w[0]="${w[0]##*/}" ;; esac
  segment_cmd
  # 受け皿：上で gh pr merge・git push と判定できなかったのに、コマンドの語の並びに
  # gh … pr … merge、または git（オプション）push があれば、書き方を確かめられないものとして止める
  # （xargs gh pr merge、find -exec git push、知らない予約語や前置きの後ろなど）
  [[ "$seen" == true ]] && return
  for ((j = 0; j < n; j++)); do
    base="${w[j]##*/}"
    if [[ "$base" == gh ]]; then
      for ((k = j + 1; k + 1 < n; k++)); do
        [[ "${w[k]}" == pr ]] || continue
        for ((m = k + 1; m < n; m++)); do [[ "${w[m]}" == merge ]] && break; done
        if (( m < n )); then
          merges+=("?書き方を確かめられません（gh pr merge の前に、xargs などの別のコマンドや知らない語「${w[0]}」がある）"); return
        fi
      done
    elif [[ "$base" == git ]]; then
      for ((k = j + 1; k < n; k++)); do
        case "${w[k]}" in
          -C|-c|--namespace|--config-env|--git-dir|--work-tree) ((++k)) ;;
          -*) ;;
          push) pushes+=("?書き方を確かめられません（git push の前に、xargs などの別のコマンドや知らない語「${w[0]}」がある）"); return ;;
          *) break ;;
        esac
      done
    fi
  done
}

segment_cmd() { # segment_cmd：segment が前置きを飛ばした後の w・d・n（呼び出し元の local）を見る。判定したら seen=true
  local i target gdir
  case "${w[0]}" in
    cd|pushd)
      if (( n < 2 )); then dir="$(resolve_dir / "$HOME" || true)"
      elif [[ "${d[1]}" == true || "${w[1]}" == - ]]; then dir=""
      else dir="$(resolve_dir "$dir" "${w[1]}" || true)"; fi ;;
    popd) dir="" ;;
    bash|sh|zsh)
      for ((i = 1; i + 1 < n; i++)); do
        if [[ "${w[i]}" == -c || "${w[i]}" == -*c ]]; then
          local saved="$dir"; seen=true; analyze "${w[i + 1]}"; dir="$saved"; break
        fi
      done ;;
    gh)
      if [[ "${w[1]:-}" == pr && "${w[2]:-}" == merge ]]; then
        seen=true
        wdyn=("${d[@]}")
        target="$(merge_target "${w[@]:3}")"
        merges+=("$target")
      fi ;;
    git)
      gdir="$dir"
      for ((i = 1; i < n; i++)); do
        case "${w[i]}" in
          -C)
            ((++i))
            if [[ "${d[i]:-true}" == true ]]; then gdir=""; else gdir="$(resolve_dir "$gdir" "${w[i]}" || true)"; fi ;;
          -c|--namespace|--config-env) ((++i)) ;;
          --git-dir|--work-tree) ((++i)); gdir="" ;;
          --git-dir=*|--work-tree=*) gdir="" ;;
          -*) ;;
          *) break ;;
        esac
      done
      if [[ "${w[i]:-}" == push ]]; then
        seen=true
        local -a pdyn=("${d[@]:i+1}")
        push_targets "$gdir" "${w[@]:i+1}"
      fi ;;
  esac
}

analyze() { # analyze <コマンドの文字列>
  local -a TOK=() TDYN=() wseg=() wdyn=() SUBS=() SUBIDX=()
  local k q start=0 saved SUB_CASE=false TOK_OPEN=false
  tokenize "$1"
  # 閉じていない引用符で残りを1語にまとめたときは、後ろのコマンドを見落としうる（引用符の中の "… <<EOF" の
  # 区切りが閉じる " まで食い、後ろの && gh pr merge 8 が引用符の中に見えるなど。#232 で見つけた）。
  # 元の文字列に gh … pr … merge や git … push の並びがあれば、書き方を確かめられないものとして、その場で止める
  # （取り込みの件数で先に止まって、理由が分からなくならないように）
  if [[ "$TOK_OPEN" == true ]] && [[ "$1" =~ $re_loose_merge || "$1" =~ $re_loose_push ]]; then
    block "書き方を確かめられません（閉じていない引用符がある、または引用符の中に <<EOF\" のような書き方がある）。gh pr merge や git push を含むコマンドとして確かめられないので止めます。" \
      "引用符を閉じてください。<< を含む文章は、一重引用符で区切ったヒアドキュメント（<<'EOF' … EOF）で渡してください。"
  fi
  # 置換の中に case があれば、置換の終わりを取り違えて中身を見落としうる。元の文字列に
  # gh … pr … merge や git … push の並びがあれば、書き方を確かめられないものとして止める
  if [[ "$SUB_CASE" == true ]]; then
    [[ "$1" =~ $re_loose_merge ]] && merges+=("?書き方を確かめられません（コマンド置換の中に case がある。case の枝の ) と置換の終わりを見分けられない）")
    [[ "$1" =~ $re_loose_push ]] && pushes+=("?書き方を確かめられません（コマンド置換の中に case がある。case の枝の ) と置換の終わりを見分けられない）")
  fi
  for ((k = 0; k <= ${#TOK[@]}; k++)); do
    if (( k == ${#TOK[@]} )) || [[ "${TOK[k]}" == "$SEP" ]]; then
      # コマンド置換の中身は、そのコマンドより先に、別のシェル（cd が外に効かない）で動くものとして見る
      for q in "${!SUBS[@]}"; do
        if (( SUBIDX[q] >= start && SUBIDX[q] <= k )); then
          saved="$dir"; analyze "${SUBS[q]}"; dir="$saved"
        fi
      done
      start=$((k + 1))
      (( ${#wseg[@]} > 0 )) && segment
      wseg=(); wdyn=()
    else
      wseg+=("${TOK[k]}"); wdyn+=("${TDYN[k]}")
    fi
  done
}

# 語の区切り（英数字と _ 以外）で挟まれた gh … pr … merge と git … push の並び（広めに取り、止める側に倒す）
re_loose_merge='(^|[^[:alnum:]_])gh[^[:alnum:]_](.*[^[:alnum:]_])?pr[^[:alnum:]_](.*[^[:alnum:]_])?merge([^[:alnum:]_]|$)'
re_loose_push='(^|[^[:alnum:]_])git[^[:alnum:]_](.*[^[:alnum:]_])?push([^[:alnum:]_]|$)'
# ヒアドキュメントの印に使う文字がもとのコマンドにあれば、印と取り違えるので止める
[[ "$cmd" == *[$HDMARK$HDSEP]* ]] && block "コマンドに制御文字（0x1C・0x1D）があるため、取り込みやプッシュかどうかを確かめられません。"
analyze "$cmd"

# <<EOF をヒアドキュメントの区切りと見て後ろの行を本文として読み飛ばしたのに、実際にはリダイレクトでなかった
# （引用符や注釈の中にあった）とき、または区切りの行が見つからないまま最後まで読み飛ばしたときは、見落としうるので止める
for ((h = 0; h < ${#HD_KIND[@]}; h++)); do
  if [[ "${HD_SKIP[h]}" == 2 || ( "${HD_SKIP[h]}" == 1 && "${HD_USED[h]}" != true ) ]]; then
    block "書き方を確かめられません：ヒアドキュメント（<<）らしい書き方の後ろの行を、コマンドとして確かめられない（引用符や注釈の中の <<、または区切りの行がない）。" \
      "ヒアドキュメントは <<'EOF' … EOF の形で、区切りの行まで書いてください。<< を含む文章は、一重引用符で区切ったヒアドキュメントで渡してください。"
  fi
done

# ---- 取り込み ----
if (( ${#merges[@]} > 1 )); then
  block "gh pr merge は1回のコマンドで1件ずつ実行してください（1件ごとに完了の定義を機械で確かめるため。今のコマンドには ${#merges[@]} 件ある）。"
fi
if (( ${#merges[@]} == 1 )); then
  pr="${merges[0]}"
  if [[ "$pr" == \?* ]]; then
    block "gh pr merge の取り込み先を1つに決められません：${pr#\?}" \
      "gh pr merge <PR番号> --squash --delete-branch のように、PR番号を数字で1つだけ書いてください（取り込む前に、完了の定義を機械で確かめるため）。"
  fi
  if command -v timeout >/dev/null 2>&1; then
    out="$(timeout "${ZERO_GUARD_TIMEOUT:-90}" "$here/check-merge-ready.sh" "$pr" 2>&1)"; rc=$?
  else
    out="$("$here/check-merge-ready.sh" "$pr" 2>&1)"; rc=$?
  fi
  (( rc == 124 )) && out+=$'\n'"確かめられません：時間内に終わらなかった"
  if (( rc != 0 )); then
    block "PR #$pr はまだ取り込めません（.claude/hooks/check-merge-ready.sh の判定）。" "$out" \
      "足りないものをそろえてから取り込んでください。確かめられない（GitHubに問い合わせられない）ときは取り込まず、サイクルの記録に書いて次の周に回してください。"
  fi
fi

# ---- main へのプッシュ ----
# 空の配列の展開は ${a[@]+"${a[@]}"} と書く（bash 4.4 より前は set -u のもとで "${a[@]}" が空だと落ちる。#232）
for p in ${pushes[@]+"${pushes[@]}"}; do
  if [[ "$p" == \?* ]]; then
    block "main へのプッシュかどうかを確かめられません：${p#\?}" \
      "git -C <作業コピーの絶対パス> push origin <ブランチ名> のように、行き先とブランチ名をそのまま書いてください。"
  fi
  gdir="${p%%$'\t'*}"; src="${p#*$'\t'}"
  # origin/main が送るものの祖先でなければ、main のコミットを消す（強制でなければ GitHub も断るが、手元で先に止める）
  git -C "$gdir" merge-base --is-ancestor origin/main "$src" 2>/dev/null \
    || block "main に送ろうとしているもの（$src）が origin/main の後に続いていないか、確かめられません（$gdir）。" \
      "main のコミットを消すプッシュは通しません。git fetch で origin/main を新しくし、その上に積んでから送ってください。"
  files="$(git -C "$gdir" log --format= --name-only "origin/main..$src" 2>/dev/null)" \
    || block "main に送ろうとしているコミットを確かめられません（$gdir の origin/main..$src）。"
  bad="$(grep -vE '^(docs/status/|docs/process/lessons\.md$)' <<<"$files" | grep -v '^$' | sort -u)"
  if [[ -n "$bad" ]]; then
    block "main に直接プッシュできるのは docs/status/ と docs/process/lessons.md の更新だけです。次のファイルの変更はPRを通してください。" "$bad"
  fi
done
exit 0
