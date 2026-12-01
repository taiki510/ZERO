#!/usr/bin/env bash
# コンテナイメージの固定を確かめる（#17、#35）。
# Dependabot は deploy/compose.yaml のイメージを更新するが、ワークフロー（.github/workflows/*.yml）の中の
# イメージは見ない。そこで、ワークフローで使うイメージは compose.yaml と同じ参照（タグとダイジェスト）に
# そろえることにし、ここで食い違いを止める。ワークフローでしか使わないイメージ（gitleaks など）も、
# compose.yaml に profiles 付きのサービスとして置き、Dependabot の監視に入れる。
# Dependabot が compose.yaml だけを更新したPRはこの検査で落ちるので、同じPRでワークフロー側もそろえる。
#
# ワークフローの中でイメージとして読むもの：
#   - `image:` の値（services 欄、`container:` の下、アクションの `with:` の引数）
#   - `container:` に直接書いた値（短縮形）。値のない `container:` は、その下に `image:` がなければ落とす
#     （ジョブやサービスの名前としての `container:` は除く）
#   - `uses: docker://<参照>`
#   - `docker run` / `docker create` / `docker pull`（`docker container run`・`docker image pull` も）の
#     イメージの位置の引数。シェルのように引用符・`\`・区切り（`;` `&&` `|` など）を解いて1つずつのコマンドに
#     分け、オプションを読み飛ばしてイメージの引数を取り出し、`image:` の値と同じ基準で確かめる。
#     知らないオプション（docker の全体のオプションを含む）があると、引数の位置を決められないので落とす。
#     ブロック（`run: |`、`>-`）の折り返しと行末の `\`、ブロック記号なしの複数行の値（引用符付きを含む）は
#     つなげて読む。シェルの `\`・引用符・bash の `$'…'`（`\x63` などのエスケープ）・`$"…"` は解いてから
#     docker の語を探す（`d\ocker` も docker として読む）
#   - `bash -c`・`sh -c`・`eval`・`ssh` などに文字列として渡した docker のコマンドと、二重引用符の中の
#     `$(docker …)`。空白か区切りを含む引数は、docker の語を含むかどうかにかかわらず、どのコマンドの引数でも
#     1つのコマンドの列として読み直す（#53。内側で `d\ocker`・`do''cker`・`$'\x64ocker'` と崩したものも、
#     読み直したときに docker として読む。`echo "docker run x"` のような説明の文字列も検査されるので、
#     そこは厳しい側に倒れる）。二重引用符の中の `\` は bash と同じく `$` `` ` `` `"` `\` 改行の前でだけ解く。
#     `\` か引用符を含む引数が1つでもあるコマンドは、引数を空白でつないだ列も読み直す。`eval`・`ssh`・`watch`
#     や `| bash` に渡す `echo` は引数をつないでからシェルとして読むので、崩した docker を1語の引数にした
#     `eval 'd\ocker' run x` も docker として読む（PR #54 の再レビュー）。コマンドの名前では絞らない
#   - 引用符の外の波かっこの展開は、展開をまねせずに落とす：文字の範囲（`{c..e}ocker`）はいつでも、「,」の展開
#     （`{docker,run,x}`・`d{o,}cker`・`docker {run,x} x`）は、同じコマンドに d・o・c・k・e・r がこの順に現れる
#     とき（「,」の展開は文字を消すだけなので、それ以外から docker は作れない）。引用符の中の波かっこも、
#     つないで読み直すときに同じく確かめる（`eval '{docker,run,x}'`）。`${…}`・`${{ }}` は展開ではないので除く
#   - ローカルのアクション（`uses: ./<パス>`）の action.yml（action.yaml）と、ローカルの再利用ワークフロー。
#     ワークフローと同じ基準で読み、その中の `uses: ./…` もたどる（#53）。見つからない・リポジトリの外を
#     指すもの（フォルダか、その下の action.yml・再利用ワークフローのファイルそのものがリンクで外に出るもの）は、
#     読まずに落とす。Docker のアクションの `runs.image: Dockerfile` は、元のイメージの固定を確かめられない
#     ので落とす（使うなら、この検査を広げてから）
#   - ファイルのどこにあっても、`<名前>@sha256:<64桁>` の形の参照（コメントの中も含む）
# キーは引用符で包んだもの（`"image":`）と、コロンの前に空白があるもの（`image :`）も読む。
# YAML の値の引用符は、YAML として読んだ後の形にしてから確かめる（#53）：二重引用符の中のエスケープ
# （`"do\x63ker run …"`、`"im\x61ge":` のようなキーも）と、単一引用符の中の `''`。フロー形式（`{ }`・`[ ]`）の
# 値の中の二重引用符の文字列も、エスケープを解いた形で下の「読めない書き方」と docker のコマンドを確かめる
# （`{"\x69mage": x}`、`{uses: "\x64ocker://…"}`、`{run: "do\x63ker run …"}`。PR #54 のレビュー）。
# 読めない書き方は通さない側に倒す：`image`・`container` がキーらしく現れたのに上の形で読めなかった行
# （フロー形式の `{image: x}` など）、`uses: docker://` の形で読めなかった `docker://`、二重引用符の中の
# 読めないエスケープ（行末の `\` での改行、ASCII の印字できる文字以外になるもの、知らないもの）は落とす。
# フロー形式の中の docker のコマンドは、`}` や `,` も引数の一部として読むので、固定した参照でも落ちうる
# （厳しい側。フロー形式で run を書かない）。
# ブロック（`|`・`>`）の中身は、親より深い字下げの行。`key: |` と `- key: |` ではキーの位置、`- |` では
# `-` の位置を親とする（#53。`- run: |` の次の行がキーと同じ字下げなら、ブロックは空で、その行は兄弟のキー）。
# 対象外にするのは、CIの中で作るイメージ `zero:ci-${{ github.run_id }}` だけで、値（docker のコマンドでは
# イメージの位置の引数）との完全一致で判定する。ほかの `${{ }}` を含む値（リポジトリ変数や matrix から渡す
# イメージ）は、ダイジェストで固定されていないものとして落とす。
#
# 残る限界（行ごとに読む簡易な解析なので、ワークフローの変更は関門の独立レビューで見る前提とする）：
#   - 明示キー（`? image`）、マージキー（`<<: *x`）やアンカーで別の場所から持ち込む値は読まない
#   - シェルスクリプトのファイル（`run: scripts/x.sh`）の中の docker のコマンド、変数・関数・別名を通した
#     呼び出し（`$DOCKER run`）、`printf` や `$( )` の出力で組み立てたコマンド（`$(echo docker) run`）、
#     `docker` 以外のコマンド（podman など）、`docker compose` が compose のファイルから読むイメージは読まない
#   - 変数の展開で語を組み立てる形は、`$DOCKER run` のように語の全体が変数のものに限らず読まない。語の途中に
#     空の変数を挟む形（`d$@ocker run x`・`d${X}ocker run x`・`eval "d$@ocker" run x`）や、既定値で docker に
#     なる形（`${X:-docker} run x`）も、bash が展開してから docker として動かすが、ここでは docker として読まない
#   - ファイル名の展開（グロブ）で組み立てたコマンドは読まない：`/usr/bin/d?cker run x`、`/usr/bin/d[o]cker run x`、
#     `/usr/*/d[o]cker run x`、`/usr/bin/dock*r run x`、`eval /usr/bin/'d[o]cker' run x`。GitHub のランナーには
#     `/usr/bin/docker` があるので、bash はこれらを `/usr/bin/docker run x` に展開して動かす（PR #54 のレビュー）
#   - リモートのアクション（`uses: owner/repo@<コミット>`）の中で使うイメージは読まない（アクションは
#     コミットのハッシュで固定する決まりで、中身はそのコミットに固定される）
#
# 確かめること：
#   1. compose.yaml のイメージは、すべてダイジェスト（@sha256:）で固定されている
#   2. ワークフロー（とローカルのアクション）のイメージは、すべてダイジェストで固定され、compose.yaml に
#      同じ参照がある
#   3. PostgreSQL のメジャー版は 17（ADR-0001。次のメジャー版への移行は設計判断として扱う）
#
# 使い方: scripts/check-image-pins.sh [compose.yaml のパス] [ワークフローのフォルダ] [リポジトリのルート]
#   引数を省くと、リポジトリの deploy/compose.yaml と .github/workflows を調べ、ローカルのアクションは
#   このリポジトリのルートから探す。
# 終了コード：問題がなければ 0、あれば 1
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
compose="${1:-$root/deploy/compose.yaml}"
workflows="${2:-$root/.github/workflows}"
# ローカルのアクション（uses: ./…）を探す起点。GitHub はリポジトリのルートからのパスとして読む
repo_root="${3:-$root}"
postgres_major="17"
# CIの中で `docker build -t` で作るイメージ。レジストリから取ってこないので固定の対象外
built_ref='zero:ci-${{ github.run_id }}'

[[ -f "$compose" ]] || { echo "compose のファイルがありません: $compose" >&2; exit 1; }
[[ -d "$workflows" ]] || { echo "ワークフローのフォルダがありません: $workflows" >&2; exit 1; }

# YAML を行ごとに読み、イメージとして扱う値を「種類<TAB>行番号<TAB>値」で出す。
#   key    : image: / container: / uses: docker:// の値（引用符と行末のコメントは外す。空なら読めない）
#   dimg   : docker run / create / pull のイメージの位置の引数（空なら読めない）
#   dbad   : docker のコマンドを解析できなかった理由
#   unread : image・container・docker:// が現れたのに、決まった形で読めなかった行
# mawk・busybox の awk でも動くよう、POSIX の awk の機能だけを使う。
scan() {
  awk -v built_ref="$built_ref" '
    BEGIN {
      built_compact = built_ref; gsub(/[ \t]/, "", built_compact)
      # docker のオプション。ここにないオプションがあるとイメージの引数の位置を決められないので落とす
      # （新しいオプションを使うときは、値を取るかどうかを確かめてここに足す）
      G_VAL  = "^(-H|--host|--context|-c|--config|-l|--log-level|--tlscacert|--tlscert|--tlskey)$"
      G_BOOL = "^(-D|--debug|--tls|--tlsverify)$"
      R_BOOL = "^(--rm|-d|--detach|-i|--interactive|-t|--tty|--init|--privileged|--read-only|-P|--publish-all|--no-healthcheck|--oom-kill-disable|--disable-content-trust|-q|--quiet|--sig-proxy|--use-api-socket)$"
      R_VAL  = "^(-v|--volume|-w|--workdir|-e|--env|--env-file|--name|--network|--net|--network-alias|-u|--user|--entrypoint|--platform|-p|--publish|--mount|-l|--label|--label-file|--cpus|-c|--cpu-shares|-m|--memory|--memory-swap|--memory-reservation|--pull|--add-host|--cap-add|--cap-drop|--security-opt|--tmpfs|--ulimit|-h|--hostname|--domainname|--pids-limit|--shm-size|--stop-timeout|--stop-signal|--restart|--log-driver|--log-opt|--volumes-from|--device|--dns|--gpus|--ipc|--pid|--runtime|--group-add|--userns|--uts|--cidfile|--cgroupns|--expose|--link|-a|--attach|--health-cmd|--health-interval|--health-retries|--health-timeout|--mac-address|--ip|--ip6|--storage-opt|--sysctl)$"
      P_BOOL = "^(-a|--all-tags|-q|--quiet|--disable-content-trust)$"
      P_VAL  = "^(--platform)$"
      UNREAD_RE = "(^|[^A-Za-z0-9_.-])[\"\047]?(image|container)[\"\047]?[ \t]*:"
      ANYKEY_RE = "^[ \t]*(-[ \t]+)*(\"[^\"]*\"|\047[^\047]*\047|[^ \t#\"\047-][^:#]*)[ \t]*:([ \t]|$)"
      BLOCK_RE = "(:|^[ \t]*-)[ \t]*[|>][-+0-9]*[ \t]*$"
      depth = 0
      for (i = 32; i < 127; i++) CHR[i] = sprintf("%c", i)
      CHR[9] = "\t"; CHR[10] = "\n"
    }
    function trim(s) { sub(/^[ \t]+/, "", s); sub(/[ \t\r]+$/, "", s); return s }
    function indent(s) { match(s, /^[ ]*/); return RLENGTH }
    function lead(s) { match(s, /^[ \t]*(-[ \t]+)*/); return RLENGTH }
    # 引用符を外し、YAML の引用符の中の書き方を読む。二重引用符は \ のエスケープ、単一引用符は '' を解く
    function unquote(s,   q) {
      if (length(s) < 2) return s
      q = substr(s, 1, 1)
      if (substr(s, length(s), 1) != q) return s
      if (q == "\047") { s = substr(s, 2, length(s) - 2); gsub(/\047\047/, "\047", s); return s }
      if (q == "\"") return ydq(substr(s, 2, length(s) - 2))
      return s
    }
    function hexval(h,   i, v, d) {
      v = 0
      for (i = 1; i <= length(h); i++) {
        d = index("0123456789abcdef", tolower(substr(h, i, 1)))
        if (d == 0) return -1
        v = v * 16 + d - 1
      }
      return v
    }
    # YAML の二重引用符の値のエスケープを解く（#53）。「\x63」で docker の語を崩す書き方などを、
    # YAML を読んだ後の形（GitHub が受け取る形）で確かめるため。読めないもの（行末の \ による改行の
    # エスケープ、ASCII の外の文字や制御文字になるもの、知らないエスケープ）は ybad を立てて落とす。
    function ydq(s,   out, i, n, c, len, v) {
      out = ""; n = length(s)
      for (i = 1; i <= n; i++) {
        c = substr(s, i, 1)
        if (c != "\\") { out = out c; continue }
        if (i == n) { ybad = 1; return out }
        i++; c = substr(s, i, 1)
        if (c == "\\" || c == "\"" || c == "/") { out = out c; continue }
        if (c == "t" || c == "\t") { out = out "\t"; continue }
        if (c == "n") { out = out "\n"; continue }
        len = (c == "x") ? 2 : (c == "u") ? 4 : (c == "U") ? 8 : 0
        if (len == 0 || i + len > n) { ybad = 1; out = out "\\" c; continue }
        v = hexval(substr(s, i + 1, len)); i += len
        if (v in CHR) out = out CHR[v]
        else { ybad = 1; out = out "?" }
      }
      return out
    }
    # フロー形式（{ }・[ ]）の値の中の二重引用符の文字列を、エスケープを解いた中身に置き換える（PR #54 の
    # レビューの必須1）。`{"\x69mage": x}` や `{run: "do\x63ker run …"}` を YAML として読んだ後の形で確かめるため。
    # 単一引用符の文字列はそのまま写す（中の " を引用符の始まりと取り違えない）。読めないエスケープは ybad を立てる
    function ydq_flow(s,   out, i, j, n, c, prev) {
      out = ""; n = length(s)
      for (i = 1; i <= n; i++) {
        c = substr(s, i, 1)
        prev = (i == 1) ? " " : substr(s, i - 1, 1)
        if (c == "\047" && prev ~ /[ \t\[{,:]/) {
          for (j = i + 1; j <= n; j++) {
            if (substr(s, j, 1) != "\047") continue
            if (substr(s, j + 1, 1) == "\047") { j++; continue }
            break
          }
          out = out substr(s, i, j - i + 1); i = j; continue
        }
        if (c == "\"" && prev ~ /[ \t\[{,:]/) {
          for (j = i + 1; j <= n; j++) {
            if (substr(s, j, 1) == "\\") { j++; continue }
            if (substr(s, j, 1) == "\"") break
          }
          out = out ydq(substr(s, i + 1, j - i - 1)); i = j; continue
        }
        out = out c
      }
      return out
    }
    # YAML のコメントを外す。語の頭で始まる引用符の中の # はコメントとみなさない
    function ynocomment(s,   i, n, c, q, prev) {
      q = ""; n = length(s)
      for (i = 1; i <= n; i++) {
        c = substr(s, i, 1)
        if (q == "\"") { if (c == "\\") i++; else if (c == "\"") q = ""; continue }
        if (q == "\047") { if (c == "\047") q = ""; continue }
        prev = (i == 1) ? " " : substr(s, i - 1, 1)
        if ((c == "\"" || c == "\047") && prev ~ /[ \t\[{,]/) { q = c; continue }
        if (c == "#" && prev ~ /[ \t]/) return substr(s, 1, i - 1)
      }
      return s
    }
    function emit(kind, ln, v) { printf "%s\t%d\t%s\n", kind, ln, v }
    function T(j) { return (j <= nt) ? tok[j] : "" }
    function optname(o) { sub(/=.*$/, "", o); return o }
    # docker run / create / pull の、オプションを読み飛ばした後のイメージの引数を出す
    function parse_image(j, ln, isrun,   o, name) {
      while (j <= nt && T(j) ~ /^-/) {
        o = T(j)
        if (o == "--") { j++; break }
        name = optname(o)
        if (isrun && o ~ /^-[a-zA-Z][a-zA-Z]+$/) {
          if (o ~ /^-[ditPq]+$/) { j++; continue }          # -it のような真偽のオプションのまとめ書き
          if (("-" substr(o, 2, 1)) ~ R_VAL) { j++; continue } # -eX=1 のような値の続け書き
          emit("dbad", ln, "オプション " o " を解析できません"); return
        }
        if (name ~ (isrun ? R_BOOL : P_BOOL)) { j++; continue }
        if (name ~ (isrun ? R_VAL : P_VAL)) { j += (o ~ /=/) ? 1 : 2; continue }
        emit("dbad", ln, "オプション " o " を解析できません"); return
      }
      o = T(j)
      if (o == built_compact) o = built_ref
      emit("dimg", ln, o)
    }
    # 1つのコマンド（tok[1..nt]）の中の docker を調べる
    function analyze(ln,   i, j, o, name, sc, joined, rejoin) {
      joined = ""; rejoin = 0
      for (i = 1; i <= nt; i++) {
        # 空白か区切りを含む引数（bash -c・sh -c・eval に渡す文字列、二重引用符の中の $( ) など）は、
        # あとで1つのコマンドの列として読み直す（#53）。「docker」の語を含むかどうかでは絞らない。
        # 内側のシェルが解く `d\ocker`・`do''cker`・`$'\x64ocker'` は、この時点ではまだ docker の形をしていない
        # ため（PR #54 のレビューの必須2）。
        if (tok[i] ~ /[ \t\n;&|()`<>]/) SQ[++sqn] = tok[i]
        # \ か引用符を含む引数が1つでもあれば、引数を空白でつないだ列も読み直す（PR #54 の再レビューの必須1）。
        # eval・ssh・watch や「| bash」に渡す echo は、引数をつないでからシェルとして読み直すので、崩した docker を
        # 1語の引数（eval に単一引用符で渡す d\ocker）にしても内側のシェルでは docker になる。コマンドの名前では絞らない。
        # 読み直す文字列は、どちらも引用符や \ を外した分か区切りの分だけ元より短くなるので止まる
        # （念のため 200 回の上限もある）
        # 引用符の中の波かっこ（eval に単一引用符で渡す {docker,run,x}）も、つないで読み直すと展開されるので同じく読み直す
        joined = joined (i > 1 ? " " : "") tok[i]
        # （引用符の外の波かっこはこの回で確かめ、読み直しても短くならないので、引用符の中のものだけを対象にする）
        if (tok[i] ~ /[\\"\047]/ || TQ[i]) rejoin = 1
      }
      if (rejoin) SQ[++sqn] = joined
      # 引用符の外の波かっこの展開（{docker,run,x}・d{o,}cker・{c..e}ocker・docker {run,x} x）は、bash が展開して
      # からコマンドにするので、docker のコマンドを組み立てられる。展開はまねしないで落とす（PR #54 の再レビューの
      # 推奨1）。文字の範囲（{c..e}）はいつでも落とす。「,」の展開は文字を消すだけなので、コマンドのどこかに
      # d・o・c・k・e・r がこの順に現れるときだけ落とす（単一引用符で包んだ JSON のような引数は通す）
      for (i = 1; i <= nt; i++)
        if (TB[i] == 2 || (TB[i] == 1 && joined ~ /d.*o.*c.*k.*e.*r/)) emit("brace", ln, tok[i])
      for (i = 1; i <= nt; i++) {
        if (tok[i] != "docker" && tok[i] !~ /\/docker$/) continue
        j = i + 1
        while (j <= nt && T(j) ~ /^-/) {
          o = T(j); name = optname(o)
          if (name ~ G_BOOL) j++
          else if (name ~ G_VAL) j += (o ~ /=/) ? 1 : 2
          else { emit("dbad", ln, "docker の全体のオプション " o " を解析できません"); j = -1; break }
        }
        if (j < 0) continue
        sc = T(j)
        if (sc == "container" && T(j + 1) ~ /^(run|create)$/) { j++; sc = T(j) }
        else if (sc == "image" && T(j + 1) == "pull") { j++; sc = "pull" }
        if (sc == "run" || sc == "create") parse_image(j + 1, ln, 1)
        else if (sc == "pull") parse_image(j + 1, ln, 0)
      }
    }
    # ${{ ... }} の中の空白を詰める（シェルの語の区切りと取り違えないため）
    function compact(s,   out, e) {
      out = ""
      while (match(s, /\$\{\{[^}]*\}\}/)) {
        e = substr(s, RSTART, RLENGTH); gsub(/[ \t]/, "", e)
        out = out substr(s, 1, RSTART - 1) e; s = substr(s, RSTART + RLENGTH)
      }
      return out s
    }
    # $'…' の中の、i の位置から始まるエスケープ（\ の次の文字から）を解いた文字を返す。最後に読んだ位置は
    # AE_END に入れる。ASCII の印字できる文字にならないものは「?」にする（docker の語やイメージの参照にはならない）
    function ansi_esc(text, i,   c, len, digits, v, k, d) {
      c = substr(text, i, 1); AE_END = i
      if (c == "n") return "\n"
      if (c == "t") return "\t"
      if (c == "\\" || c == "\047" || c == "\"" || c == "?") return c
      len = (c == "x") ? 2 : (c == "u") ? 4 : (c == "U") ? 8 : 0
      if (len > 0) { digits = "0123456789abcdef"; v = 0; k = 0; i++ }
      else if (c ~ /[0-7]/) { len = 3; digits = "01234567"; v = 0; k = 0 }
      else return "?"
      while (k < len && i <= length(text)) {
        d = index(digits, tolower(substr(text, i, 1)))
        if (d == 0) break
        v = v * length(digits) + d - 1; k++; i++
      }
      AE_END = i - 1
      return (k > 0 && (v in CHR)) ? CHR[v] : "?"
    }
    # 語を1つ区切る。sk は引用符の外の文字だけを残した写し（引用符の中や \ の後の文字は「x」に置き換える）で、
    # 波かっこの展開があるかを TB に入れる（2：文字の範囲 {a..z}、1：「,」の展開 {a,b}、0：なし）。${…}・${{ }} の波かっこは展開ではないので除く
    function endtok(tk, sk) {
      tok[++nt] = tk
      gsub(/\$\{\{[^}]*\}\}/, "x", sk); gsub(/\$\{[^}]*\}/, "x", sk)
      TB[nt] = (sk ~ /\{[A-Za-z]\.\.[A-Za-z](\.\.[-0-9]+)?\}/) ? 2 : (sk ~ /\{[^{}]*,[^{}]*\}/) ? 1 : 0
      # 引用符の中にだけ波かっこの展開の形があるか（つないで読み直すと引用符が外れて展開されうる）。TQ に入れる
      gsub(/\$\{\{[^}]*\}\}/, "x", tk); gsub(/\$\{[^}]*\}/, "x", tk)
      TQ[nt] = (tk ~ /\{[^{}]*(,|\.\.)[^{}]*\}/ && sk !~ /\{[^{}]*(,|\.\.)[^{}]*\}/) ? 1 : 0
    }
    # シェルのように語に分け、コマンドの区切りごとに analyze する。dry なら分けるだけ（コメントの有無を sh_comment に）
    function shell_scan(text, ln, dry,   i, n, c, q, tk, sk, intok) {
      text = compact(text); nt = 0; tk = ""; sk = ""; intok = 0; q = ""; sh_comment = 0; n = length(text)
      for (i = 1; i <= n; i++) {
        c = substr(text, i, 1)
        if (q == "\047") { if (c == "\047") q = ""; else { tk = tk c; sk = sk "x" } continue }
        if (q == "A") {
          if (c == "\047") { q = ""; continue }
          if (c == "\\" && i < n) { tk = tk ansi_esc(text, i + 1); sk = sk "x"; i = AE_END; continue }
          tk = tk c; sk = sk "x"; continue
        }
        if (q == "\"") {
          # 二重引用符の中の \ は、$ ` " \ 改行の前でだけ働く（ほかの文字の前では \ が残る。bash と同じ。
          # "$'\x64ocker' …" を bash -c に渡すと、内側のシェルが \x64 を解くので、ここで \ を消さない）
          if (c == "\\" && i < n && substr(text, i + 1, 1) ~ /[$`"\\\n]/) { i++; tk = tk substr(text, i, 1); sk = sk "x"; continue }
          if (c == "\"") q = ""; else { tk = tk c; sk = sk "x" }
          continue
        }
        # bash の $'…'（ANSI-C の引用符。\x63 などのエスケープを解く）と $"…"（二重引用符と同じ）。#53
        if (c == "$" && substr(text, i + 1, 1) == "\047") { q = "A"; i++; intok = 1; continue }
        if (c == "$" && substr(text, i + 1, 1) == "\"") { q = "\""; i++; intok = 1; continue }
        if (c == "\047" || c == "\"") { q = c; intok = 1; continue }
        if (c == "\\") { if (i < n) { i++; tk = tk substr(text, i, 1); sk = sk "x" } intok = 1; continue }
        if (c == " " || c == "\t") { if (intok) { endtok(tk, sk); tk = ""; sk = ""; intok = 0 } continue }
        if (c ~ /[;&|()`<>\n]/) {
          if (intok) { endtok(tk, sk); tk = ""; sk = ""; intok = 0 }
          if (!dry) analyze(ln)
          nt = 0; continue
        }
        if (c == "#" && !intok) { sh_comment = 1; break }
        tk = tk c; sk = sk c; intok = 1
      }
      if (intok) endtok(tk, sk)
      if (!dry) analyze(ln)
      nt = 0
    }
    # シェルのコマンドの文字列を読む。中に文字列として渡す docker のコマンドがあれば、それも読む
    function scan_shell(text, ln,   qi) {
      sqn = 0; qi = 0; SQ[++sqn] = text
      while (qi < sqn) {
        if (++qi > 200) { emit("dbad", ln, "文字列として渡すコマンドの入れ子が多すぎます"); break }
        shell_scan(SQ[qi], ln, 0)
      }
    }
    function has_comment(s) { shell_scan(s, 0, 1); return sh_comment }
    function flush() { if (cur != "") scan_shell(cur, curln); cur = "" }
    function close_container() {
      if (cpend && !cseen) emit("key", cln, "")
      cpend = 0
    }
    # ブロックの外の1つの論理行（複数行の値はつなげたもの）を読む
    function logical(text, ln,   body, col, key, v, parent, isname, rest, dec) {
      ybad = 0
      body = ynocomment(text)
      col = lead(body)
      if (match(body, ANYKEY_RE)) {
        key = substr(body, col + 1, RLENGTH - col); sub(/[ \t]*:[ \t]*$/, "", key); key = unquote(key)
        while (depth > 0 && lvl_ind[depth] >= col) depth--
        parent = (depth > 0) ? lvl_key[depth] : ""
        depth++; lvl_ind[depth] = col; lvl_key[depth] = key
        v = trim(substr(body, RSTART + RLENGTH))
      } else { key = ""; v = trim(substr(body, col + 1)) }
      if (key == "image" || key == "container") {
        v = unquote(v)
        # ジョブやサービスの名前としての image: / container:（値なし）はキーではない
        isname = (v == "" && (parent == "jobs" || parent == "services"))
        if (key == "container" && v == "" && !isname) { close_container(); cpend = 1; cind = col; cln = ln; cseen = 0 }
        else if (!isname) {
          if (key == "image" && cpend && col > cind) cseen = 1
          emit("key", ln, v)
        }
      } else if (key == "uses") {
        v = unquote(v)
        if (v ~ /^docker:\/\//) emit("key", ln, v)
        else if (v ~ /^\.\//) emit("local", ln, v)
        else if (v ~ /docker:\/\//) emit("unread", ln, trim(body))
      } else {
        if (body ~ UNREAD_RE || body ~ /docker:\/\//) emit("unread", ln, trim(body))
        if (v != "") scan_shell(unquote(v), ln)
        # フロー形式の値（「-」やキーの直後、アンカー・タグの後が { か [）は、二重引用符のエスケープを解いた形でも
        # 同じように確かめる（PR #54 のレビューの必須1）。フロー形式でない行の " はシェルの引用符なので解かない
        rest = substr(body, col + 1)
        if (rest ~ /^[\[{]/ || v ~ /^([&!][^ \t]*[ \t]+)*[\[{]/) {
          dec = ydq_flow(rest)
          if (dec != rest) {
            if (dec ~ UNREAD_RE || dec ~ /docker:\/\//) emit("unread", ln, trim(body))
            scan_shell(dec, ln)
          }
        }
      }
      if (ybad) emit("yesc", ln, trim(body))
    }
    {
      line = $0; sub(/\r$/, "", line)
      if (inblock) {
        if (line ~ /^[ \t]*$/) { flush(); next }
        ind = indent(line)
        if (ind > blockpar && (blockind < 0 || ind >= blockind)) {
          if (blockind < 0) blockind = ind
          content = substr(line, blockind + 1)
          if (content ~ /docker:\/\//) emit("unread", NR, trim(content))
          if (style == ">" && ind == blockind && cur != "") { cur = cur " " content; next }
          if (style == "|" && cur ~ /\\$/ && !has_comment(cur)) { sub(/\\$/, "", cur); cur = cur " " content; next }
          flush(); cur = content; curln = NR; next
        }
        flush(); inblock = 0
      }
      if (line ~ /^[ \t]*(#.*)?$/) next
      ind = indent(line)
      if (pl != "") {
        # ブロック記号なしの複数行の値：キーより深い行は値の続き
        if (ind > plind && ind != plcol) { pl = pl " " trim(line); next }
        logical(pl, plln); pl = ""
      }
      if (cpend && ind <= cind) close_container()
      body = ynocomment(line)
      if (body ~ BLOCK_RE) {
        logical(line, NR)
        # 中身は親より深い行。親は「key: |」ならキーの位置、「- key: |」でもキーの位置（「-」ではない）、
        # 「- |」なら「-」の位置（#53）
        inblock = 1; blockind = -1; cur = ""
        blockpar = match(body, ANYKEY_RE) ? lead(body) : ind
        style = (body ~ /\|[-+0-9]*[ \t]*$/) ? "|" : ">"
        next
      }
      # 値のないキー（アンカーやタグだけのものを含む）と、「-」だけの行は、その下に入れ子が続くのですぐ読む
      if (body ~ /^[ \t]*-[ \t]*$/ || (match(body, ANYKEY_RE) && trim(substr(body, RSTART + RLENGTH)) ~ /^([&!][^ \t]*)?$/)) { logical(line, NR); next }
      pl = line; plln = NR; plind = ind
      plcol = match(body, ANYKEY_RE) ? lead(body) : -1
    }
    END {
      if (inblock) flush()
      if (pl != "") logical(pl, plln)
      close_container()
    }
  ' "$1"
}
digest_re='@sha256:[0-9a-f]{64}$'
# ファイルのどこにあっても拾う、ダイジェスト付きの参照
pinned_tokens() {
  grep -noE '[A-Za-z0-9][A-Za-z0-9._/:-]*@sha256:[0-9a-f]{64}' "$1" | sed -E 's|^([0-9]+):(docker://)?|\1\t|' || true
}

errors=()
unread_msg="にイメージの指定らしい書き方がありますが、決まった形で読めません（\`image: <参照>\` のように1行に書いてください）"
yesc_msg='の二重引用符の値のエスケープを読めません（読めるのは \x・\u・\U で ASCII の印字できる文字にするもの、\\ \" \/ \t \n だけ。行末の \ での改行も読みません。エスケープを使わずに書いてください）'

compose_scanned="$(scan "$compose")"
compose_images="$(awk -F'\t' '$1 == "key" && $3 != "" { print $3 }' <<<"$compose_scanned")"
[[ -n "$compose_images" ]] || errors+=("compose.yaml からイメージを1つも読めません: $compose")
while IFS=$'\t' read -r kind ln val; do
  case "$kind" in
    key) [[ -z "$val" ]] && errors+=("compose.yaml:${ln} のイメージの値を読めません（同じ行に参照を書いてください）") ;;
    unread) errors+=("compose.yaml:${ln} ${unread_msg}: $val") ;;
    yesc) errors+=("compose.yaml:${ln} ${yesc_msg}: $val") ;;
  esac
done <<<"$compose_scanned"
while IFS= read -r ref; do
  [[ -z "$ref" ]] && continue
  if [[ ! "$ref" =~ $digest_re ]]; then
    errors+=("compose.yaml のイメージがダイジェストで固定されていません: $ref")
  fi
  name="${ref%%@*}"; repo="${name%:*}"; tag="${name##*:}"
  # タグがない参照（レジストリのポート番号の : だけがある場合を含む）
  if [[ "$name" == "$repo" || "$tag" == */* ]]; then repo="$name"; tag=""; fi
  if [[ "${repo##*/}" == "postgres" && ! "$tag" =~ ^${postgres_major}($|[.-]) ]]; then
    errors+=("PostgreSQL のメジャー版が ${postgres_major} ではありません: $ref（移行は設計判断として ADR で扱う）")
  fi
done <<<"$compose_images"

check_ref() { # <場所> <参照> [<種類の説明（例：docker のコマンドの）>]
  local where="$1" ref="${2#docker://}" label="${3:-}"
  [[ "$ref" == "$built_ref" ]] && return 0
  if [[ -z "$ref" ]]; then
    errors+=("${where} の${label}イメージの値を読めません（同じ行に参照を書いてください）")
  elif [[ ! "$ref" =~ $digest_re ]]; then
    errors+=("${where} の${label}イメージがダイジェストで固定されていません: $ref")
  elif ! grep -qxF -- "$ref" <<<"$compose_images"; then
    errors+=("${where} の${label}イメージが compose.yaml と一致しません（Dependabot の更新が漏れます）: $ref")
  fi
}

repo_real="$(realpath -e -- "$repo_root")" || { echo "リポジトリのルートがありません: $repo_root" >&2; exit 1; }

# 読むファイルの列。ワークフローから始め、ローカルのアクション（uses: ./…）の action.yml と
# ローカルの再利用ワークフローを見つけるたびに足す（#53）。同じファイルは1度だけ読む。
declare -A seen=()
queue=()
enqueue() { # <ファイル>
  local real
  real="$(realpath -e -- "$1")" || { errors+=("ファイルを読めません: $1"); return 0; }
  [[ -n "${seen[$real]:-}" ]] && return 0
  seen[$real]=1
  queue+=("$real")
}

inside_repo() { # <リンクをたどった後のパス>
  [[ "$1" == "$repo_real" || "$1" == "$repo_real"/* ]]
}

# uses: ./<パス> の先のファイルを、リポジトリの中にあることを確かめてから読むファイルに足す。
# 確かめるのは最後に開くファイルそのもの（リンクをたどった先）。フォルダだけを確かめると、その下の
# action.yml をリンクにして外のファイルを読ませ、その行をエラーとして出力させられる（PR #54 の
# セキュリティレビューの推奨1）。外を指すものは読まずに落とす。
enqueue_local() { # <場所> <uses の値> <ファイル>
  local real
  real="$(realpath -e -- "$3")" || { errors+=("$1 のローカルのアクション（$2）のファイルを読めません"); return 0; }
  if ! inside_repo "$real"; then
    errors+=("$1 のローカルのアクション（$2）がリポジトリの外を指しています")
    return 0
  fi
  enqueue "$real"
}

# uses: ./<パス> の先を読むファイルに足す。<パス> はリポジトリのルートから。
# リンクをたどった先がリポジトリの外なら落とす。
local_action() { # <場所> <uses の値>
  local where="$1" val="$2" real f
  real="$(realpath -m -- "$repo_root/${val#./}")" \
    || { errors+=("${where} のローカルのアクション（${val}）のパスを読めません"); return 0; }
  if ! inside_repo "$real"; then
    errors+=("${where} のローカルのアクション（${val}）がリポジトリの外を指しています")
    return 0
  fi
  if [[ -f "$real" && ( "$real" == *.yml || "$real" == *.yaml ) ]]; then
    enqueue_local "$where" "$val" "$real"   # ローカルの再利用ワークフロー
    return 0
  fi
  for f in "$real/action.yml" "$real/action.yaml"; do
    if [[ -f "$f" ]]; then enqueue_local "$where" "$val" "$f"; return 0; fi
  done
  errors+=("${where} のローカルのアクション（${val}）の action.yml が見つかりません")
}

shopt -s nullglob
for f in "$workflows"/*.yml "$workflows"/*.yaml; do enqueue "$f"; done
qi=0
while (( qi < ${#queue[@]} )); do
  f="${queue[$qi]}"; qi=$((qi + 1))
  rel="${f#"$repo_real"/}"
  scanned="$(scan "$f")"
  while IFS=$'\t' read -r kind ln val; do
    [[ -z "$kind" ]] && continue
    case "$kind" in
      key) check_ref "${rel}:${ln}" "$val" ;;
      dimg) check_ref "${rel}:${ln}" "$val" " docker のコマンドの" ;;
      dbad) errors+=("${rel}:${ln} の docker のコマンドのイメージの引数を決められません: $val（scripts/check-image-pins.sh のオプションの一覧を確かめてください）") ;;
      unread) errors+=("${rel}:${ln} ${unread_msg}: $val") ;;
      yesc) errors+=("${rel}:${ln} ${yesc_msg}: $val") ;;
      brace) errors+=("${rel}:${ln} のシェルの波かっこの展開（{a,b}・{a..b}）は、docker のコマンドを組み立てられるので読みません（展開を使わずに書くか、引用符で包んでください）: $val") ;;
      local) local_action "${rel}:${ln}" "$val" ;;
      *) errors+=("${rel}:${ln} の読み取りの結果が想定と違います: $kind") ;;
    esac
  done <<<"$scanned"
  while IFS=$'\t' read -r ln ref; do
    [[ -z "$ref" ]] && continue
    check_ref "${rel}:${ln}" "$ref"
  done < <(pinned_tokens "$f")
done

if [[ ${#errors[@]} -gt 0 ]]; then
  echo "コンテナイメージの固定に問題があります:"
  printf '%s\n' "${errors[@]}" | awk '!seen[$0]++' | sed 's/^/  - /'
  echo "ワークフローのイメージは deploy/compose.yaml と同じ参照（タグとダイジェスト）にそろえてください。"
  echo "ワークフローでしか使わないイメージは、compose.yaml に profiles 付きのサービスとして置きます（gitleaks の例を参照）。"
  exit 1
fi
echo "コンテナイメージの固定: 問題はありません。"
