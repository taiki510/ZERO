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
#     呼び出し（`$DOCKER run`）、`docker` 以外のコマンド（podman など）、`docker compose` が compose のファイル
#     から読むイメージは読まない
#   - 語の全体が変数かコマンド置換のもの（`$DOCKER run`・`"${X}" run`・`$(echo docker) run`・`` `echo docker` run ``）
#     と、`*` と変数だけからなる語（`/usr/bin/* run`）は読まない（ワークフローの `docs/**` のような値で落ちないため）。
#     語の途中に挟む置換は下のとおり落とす。`printf` やヒアドキュメントの出力を `| bash` に渡して組み立てる
#     コマンドも、出力を作るコマンドの引数に docker の語が現れない限り読まない
#   - コマンド置換の終わりは、かっこの深さと引用符・`\` を数えて探す簡易な読み方で、case の `x)`・コメント・
#     ヒアドキュメントは区別しない（bash より早く閉じたとみなすことはあっても、閉じた後の語も確かめる）。
#     ブロックの中で複数の行にまたがるコマンド置換は、行ごとに読む（1行目の `d$(` は、閉じないものとして落ちる）
#   - リモートのアクション（`uses: owner/repo@<コミット>`）の中で使うイメージは読まない（アクションは
#     コミットのハッシュで固定する決まりで、中身はそのコミットに固定される）
#   - Dockerfile は deploy/Dockerfile だけを読む。ほかの場所に Dockerfile やビルドの定義を足したとき（compose の
#     `build:` の `dockerfile`、ワークフローの `docker build -f <別のファイル>`、`docker buildx bake`）は読まない。
#     ビルドのときに読み取り部品を選ぶ引数（`--build-arg BUILDKIT_SYNTAX=…`）も読まない。足すときはこの検査も広げる
#     （PR #103 のレビューの推奨3）
#
# 変数・コマンド置換・ファイル名の展開で docker になりうる語は落とす（#95。PR #54 のレビューで限界として残したもの）：
#   語の最後の「/」の後を、変数（`$X`・`${X}`・`$@`・`${{ }}`）・コマンド置換と算術展開（`$(…)`・`` `…` ``・
#   `$((…))`）・拡張グロブ（`?(…)`・`*(…)`・`+(…)`・`@(…)`・`!(…)`）・`*` を「何にでもなる」、`?` と `[…]` を
#   「どれか1文字」として、`docker` に一致しうるかで判定する。コマンド置換は、中のかっこ・引用符・エスケープした
#   バッククォート（`` `true \`x\`` ``）を数えて終わりを探し、閉じないものは終わりまでを「何にでもなる」とする。
#   文字の組の閉じる「]」は bash と同じ規則で探す（先頭の `!`・`^` の後の最初の `]` はふつうの文字、
#   `[:lower:]`・`[.o.]`・`[=o=]` は1つのまとまり）。既定値・代わりの値（`${X:-w}`・`${X:+w}` など）は
#   w に置き換えた形でも確かめる。例：`d$@ocker run x`・`d${X}ocker run x`・`eval "d$@ocker" run x`・
#   `${X:-docker} run x`・`d$()ocker run x`・`d``ocker run x`・`d$((0))ocker run x`・`/usr/bin/d?cker run x`・
#   `/usr/*/d[o]cker run x`・`/usr/bin/d[[:lower:]]cker run x`・`/usr/bin/d[]o]cker run x`・`/usr/bin/dock*r run x`・
#   `eval /usr/bin/'d[o]cker' run x`。コマンドの位置かどうかは問わず、`echo d*r` のような引数でも落ちる（厳しい側）。
#   引用符の中の `$` も展開として扱う。単一引用符の中の `?` `*` `[` は展開しないので読まない（`bash -c` や
#   `eval` で読み直すときに確かめる）
#
# Dockerfile（deploy/Dockerfile）が取ってくるイメージも、すべてダイジェストで固定されていることを確かめる（#95）：
#   FROM のイメージ、COPY・ADD の `--from=`、RUN の `--mount=…,from=…`（キーの大文字・小文字は問わない）。
#   前の段の名前と scratch は確かめない。数字だけの値を前の段の番号として確かめないのは COPY・ADD の `--from=`
#   だけ（BuildKit が段の番号として読むのは COPY の `--from` だけで、FROM と `--mount` の `from=` では数字だけの値も
#   イメージの名前 `docker.io/library/<数字>` として読む。PR #103 の4回目のレビュー）。段の名前（`AS <名前>`）は
#   BuildKit が受け付ける形（小文字にして `[a-z][a-z0-9_.-]*`）だけを読む。行末の `\` の続きは、BuildKit と同じく空白を挟まずにつなぐ（語の途中で
#   切った `FR\`＋`OM alpine:3` も FROM として読む）。1行目の先頭の BOM は外してから読む。
#   compose.yaml との一致は求めない（Dockerfile は Dependabot の docker の更新が直接見るため）。
#   BuildKit（moby/buildkit の frontend/dockerfile/parser と dockerfile2llb）と読み方が分かれうる書き方は、
#   読み方をまねずに落とす（PR #103 の再々レビュー。BuildKit の読み方と1つずつ突き合わせた一覧）：
#   - 区切りの文字：BuildKit は語を `[ \t\v\f\r]` で、オプションの間では 0x85・0xA0 のバイトでも、行頭・
#     コメント・指示では Unicode の空白でも区切る。タブ以外の制御文字（行の途中の CR を含む）と NUL はどの行でも、
#     ASCII 以外のバイトはコメントの行の外で落とす。これで BuildKit の区切りは空白とタブだけになる
#   - 指示：`# syntax=`・`// syntax=`・JSON の `{"syntax": …}` は、固定していても落とす（別の読み取り部品が
#     読むので、この検査の読み方が当てはまらない）。`# escape=` も落とす（行の続きの記号が変わる）。BuildKit は
#     先頭の指示だけを読むが、ここでは位置を決めず、行頭・「#」の後に ASCII 以外のバイトを挟んでいても読む（厳しい側）
#   - 行の続き：BuildKit は行末の `\` の前が `\` のときは続きとみなさない。行末の `\\` は落とす
#   - ヒアドキュメント：`<<` を含む命令は落とす（中身の行は命令でないが、読み分けない。中身の
#     `FROM … AS <名前>` を段の名前として登録すると、後の `--from=<名前>` を確かめない緩い側に倒れるため）
#   - ONBUILD：落とす（土台にした段で動き、`ONBUILD COPY --from=…` もイメージを取ってくる）
#   - 引用符と `\`：BuildKit はオプションとイメージの名前の引用符・`\` を解く（`--fr"om"=…` は `--from=…`）。
#     FROM の語と、COPY・ADD・RUN のオプションに引用符か `\` があれば落とす
#   - 変数（ARG）を使ったイメージ・`--from`・`from=`、知らない FROM・COPY・ADD・RUN の `--` のオプション、
#     FROM の余分な語、`--from 値`・`--mount 値` の形は落とす
#   残る限界：土台のイメージ（ダイジェストで固定したもの）の中の ONBUILD、ADD で取ってくる URL・Git の中身
#   （イメージではない）、ビルドのときの `--build-context` での段・イメージの差し替えは読まない
#
# 確かめること：
#   1. compose.yaml のイメージは、すべてダイジェスト（@sha256:）で固定されている
#   2. ワークフロー（とローカルのアクション）のイメージは、すべてダイジェストで固定され、compose.yaml に
#      同じ参照がある
#   3. PostgreSQL のメジャー版は 17（ADR-0001。次のメジャー版への移行は設計判断として扱う）
#   4. Dockerfile が取ってくるイメージは、すべてダイジェストで固定されている
# 読むファイル（compose.yaml、ワークフロー、ローカルのアクション、Dockerfile）は、リンクをたどった先が
# リポジトリのルートの中にあることを確かめてから読む。外なら読まずに落とす（#95）。
#
# 使い方: scripts/check-image-pins.sh [compose.yaml のパス] [ワークフローのフォルダ] [リポジトリのルート] [Dockerfile のパス]
#   引数を省くと、リポジトリの deploy/compose.yaml と .github/workflows を調べ、ローカルのアクションは
#   このリポジトリのルートから探す。Dockerfile は、省くと <リポジトリのルート>/deploy/Dockerfile。
# 終了コード：問題がなければ 0、あれば 1
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
compose="${1:-$root/deploy/compose.yaml}"
workflows="${2:-$root/.github/workflows}"
# ローカルのアクション（uses: ./…）を探す起点。GitHub はリポジトリのルートからのパスとして読む
repo_root="${3:-$root}"
dockerfile="${4:-$repo_root/deploy/Dockerfile}"
postgres_major="17"
# CIの中で `docker build -t` で作るイメージ。レジストリから取ってこないので固定の対象外
built_ref='zero:ci-${{ github.run_id }}'

[[ -f "$compose" ]] || { echo "compose のファイルがありません: $compose" >&2; exit 1; }
[[ -d "$workflows" ]] || { echo "ワークフローのフォルダがありません: $workflows" >&2; exit 1; }
[[ -f "$dockerfile" ]] || { echo "Dockerfile がありません: $dockerfile" >&2; exit 1; }
repo_real="$(realpath -e -- "$repo_root")" || { echo "リポジトリのルートがありません: $repo_root" >&2; exit 1; }

inside_repo() { # <リンクをたどった後のパス>
  [[ "$1" == "$repo_real" || "$1" == "$repo_real"/* ]]
}

# 読む前に、ファイルそのもの（リンクをたどった先）がリポジトリの中にあることを確かめる（#95）。
# 外のファイルを読むと、その行がエラーとして出力に出る（PR #54 のセキュリティレビューの推奨1と同じ理由）。
# compose.yaml と Dockerfile は、外なら読まずに止める
in_repo_file() { # <説明> <パス>
  local real
  real="$(realpath -e -- "$2")" || { echo "$1 を読めません: $2" >&2; exit 1; }
  if ! inside_repo "$real"; then
    echo "$1 がリポジトリの外を指しています（リンクをたどった先）。読まずに止めます: $2" >&2
    exit 1
  fi
  printf '%s\n' "$real"
}
compose="$(in_repo_file "compose のファイル" "$compose")" || exit 1
dockerfile="$(in_repo_file "Dockerfile" "$dockerfile")" || exit 1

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
        # 引用符の中のグロブの文字（TG）も同じく、つないで読み直すと展開されうるので読み直す（#95）
        if (tok[i] ~ /[\\"\047]/ || TQ[i] || TG[i]) rejoin = 1
      }
      if (rejoin) SQ[++sqn] = joined
      # 引用符の外の波かっこの展開（{docker,run,x}・d{o,}cker・{c..e}ocker・docker {run,x} x）は、bash が展開して
      # からコマンドにするので、docker のコマンドを組み立てられる。展開はまねしないで落とす（PR #54 の再レビューの
      # 推奨1）。文字の範囲（{c..e}）はいつでも落とす。「,」の展開は文字を消すだけなので、コマンドのどこかに
      # d・o・c・k・e・r がこの順に現れるときだけ落とす（単一引用符で包んだ JSON のような引数は通す）
      for (i = 1; i <= nt; i++)
        if (TB[i] == 2 || (TB[i] == 1 && joined ~ /d.*o.*c.*k.*e.*r/)) emit("brace", ln, tok[i])
      # 変数やファイル名の展開で docker になりうる語は落とす（#95。コマンドの位置かどうかは問わない）
      for (i = 1; i <= nt; i++) if (TX[i]) emit("expand", ln, tok[i])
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
    # 語の中の変数の展開を置き換えた写しを返す（#95）。置き換えた後の各文字が引用符の外のグロブの文字かどうかの
    # 写しは EW_MASK に入れる（tk と sk は1文字ずつ対応する。sk は引用符の中の文字を「x」にしたもの）。
    # 変数（$X・${X}・$@・$1 など）と GitHub の式（${{ }}）は何にでもなるので「\001」（どんな列にもなる印）にする。
    # dflt が 1 なら、既定値や代わりの値を持つ形（${X:-w}・${X-w}・${X:=w}・${X:+w} など）は w に置き換える
    # （変数が空・未設定のときの形。w の中のグロブの文字は引用符の外のものとして扱う）。
    # 引用符の中の $ も展開として扱う（単一引用符の中の $ まで含むので厳しい側に倒れる）
    function expand_word(tk, sk, dflt,   i, n, c, c2, out, om, j, inner, w) {
      out = ""; om = ""; n = length(tk)
      for (i = 1; i <= n; i++) {
        c = substr(tk, i, 1)
        if (c == "$" && i < n) {
          c2 = substr(tk, i + 1, 1)
          if (c2 == "{") {
            j = index(substr(tk, i + 2), "}")
            if (j == 0) { out = out "\001"; om = om "\001"; break }   # 閉じない：残りは何にでもなるとみなす
            inner = substr(tk, i + 2, j - 1); i = i + 1 + j
            if (inner ~ /^\{/) { if (substr(tk, i + 1, 1) == "}") i++; out = out "\001"; om = om "\001"; continue }
            if (dflt && match(inner, /^[A-Za-z0-9_@*#?$!-]+:?[-=+]/)) {
              w = substr(inner, RLENGTH + 1); out = out w; om = om w; continue
            }
            out = out "\001"; om = om "\001"; continue
          }
          if (c2 ~ /[A-Za-z_]/) {
            match(substr(tk, i + 1), /^[A-Za-z_][A-Za-z0-9_]*/); i += RLENGTH
            out = out "\001"; om = om "\001"; continue
          }
          if (c2 ~ /[0-9@*#?$!-]/) { i++; out = out "\001"; om = om "\001"; continue }
        }
        out = out c; om = om substr(sk, i, 1)
      }
      EW_MASK = om
      return out
    }
    # 展開を置き換えた語（w と、その引用符の写し m）の最後の「/」の後が、グロブと変数の展開で「docker」になりうるか（#95）。
    # 「*」と変数だけからなる部分（`*`・`**`・`$X`）は数えない（パスの絞り込みの `docs/**` のような値で落ちないため。
    # 語の全体が変数の `$DOCKER run` は、残る限界として扱う）
    function could_be_docker(w, m,   i, k, n, c, re, fixed, j) {
      k = 0
      for (i = length(w); i >= 1; i--) if (substr(w, i, 1) == "/") { k = i; break }
      w = substr(w, k + 1); m = substr(m, k + 1)
      re = ""; fixed = 0; n = length(w)
      for (i = 1; i <= n; i++) {
        c = substr(w, i, 1)
        if (c == "\001" || (c == "*" && substr(m, i, 1) == "*")) { re = re ".*"; continue }
        if (c == "?" && substr(m, i, 1) == "?") { re = re "."; fixed++; continue }
        if (c == "[" && substr(m, i, 1) == "[") {
          # 文字の組（[o]・[!x]・[a-z]・[[:lower:]]・[]o]）は、中身を見ずに1文字のどれかとして扱う（厳しい側）。
          # 閉じる「]」は bash と同じ規則で探す：先頭の「!」「^」の後、組の最初の「]」はふつうの文字。
          # [:…:]・[.….]・[=…=] は1つのまとまりとして読み飛ばす（PR #103 のレビューの必須3。最初の「]」で
          # 閉じると [[:lower:]] や []o] を読み違える）。閉じないときは bash と同じくふつうの文字
          j = bracket_end(w, i)
          if (j > 0) { re = re "."; fixed++; i = j; continue }
        }
        fixed++
        # 英小文字と数字のほかは docker に現れないので、どれにも一致しない「X」にする（正規表現の記号を避ける）
        re = re (c ~ /[a-z0-9]/ ? c : "X")
      }
      return fixed > 0 && "docker" ~ ("^" re "$")
    }
    # w の i 文字目の「[」で始まる文字の組の、閉じる「]」の位置（閉じなければ 0）
    function bracket_end(w, i,   n, j, c, e, k) {
      n = length(w); j = i + 1
      if (substr(w, j, 1) == "!" || substr(w, j, 1) == "^") j++
      if (substr(w, j, 1) == "]") j++
      while (j <= n) {
        c = substr(w, j, 1)
        if (c == "]") return j
        if (c == "[" && substr(w, j + 1, 1) ~ /[:.=]/) {
          e = substr(w, j + 1, 1) "]"
          k = index(substr(w, j + 2), e)
          if (k > 0) { j = j + 3 + k; continue }   # 閉じた「:]」などの次へ（「:]」は j+1+k と j+2+k の位置）
        }
        j++
      }
      return 0
    }
    # 語が、変数の展開（d${X}ocker・d$@ocker・${X:-docker}）かファイル名の展開（d?cker・/usr/*/d[o]cker）で
    # docker のコマンドになりうるか（#95）。bash はこれらを展開してから docker として動かすが、ここでは展開を
    # まねしないので、なりうるものは落とす
    function may_be_docker(tk, sk,   w) {
      if (tk !~ /[$?*[]/) return 0
      w = expand_word(tk, sk, 0)
      if (could_be_docker(w, EW_MASK)) return 1
      w = expand_word(tk, sk, 1)
      return could_be_docker(w, EW_MASK)
    }
    # 語を1つ区切る。sk は引用符の外の文字だけを残した写し（引用符の中や \ の後の文字は「x」に置き換える）で、
    # 波かっこの展開があるかを TB に入れる（2：文字の範囲 {a..z}、1：「,」の展開 {a,b}、0：なし）。${…}・${{ }} の波かっこは展開ではないので除く
    function endtok(tk, sk,   gi) {
      tok[++nt] = tk
      TX[nt] = may_be_docker(tk, sk)
      # 引用符の中（か \ の後）にグロブの文字があるか。つないで読み直すと引用符が外れて展開されうる（#95。
      # eval に単一引用符で渡す /usr/bin/d[o]cker）。TG に入れる
      TG[nt] = 0
      for (gi = 1; gi <= length(tk); gi++)
        if (substr(tk, gi, 1) ~ /[?*[]/ && substr(sk, gi, 1) != substr(tk, gi, 1)) { TG[nt] = 1; break }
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
    function scan_shell(text, ln,   qi, cs) {
      sqn = 0; qi = 0; SQ[++sqn] = text
      while (qi < sqn) {
        if (++qi > 200) { emit("dbad", ln, "文字列として渡すコマンドの入れ子が多すぎます"); break }
        shell_scan(SQ[qi], ln, 0)
        # コマンド置換と算術展開（$(…)・`…`・$((…))）を変数に置き換えた写しも読む。語の途中に挟んだ
        # d$()ocker・d``ocker・d$((0))ocker は、何にでもなる変数として扱われて落ちる（PR #103 のレビューの推奨4）。
        # 元の文字列も読むので、置換の中の docker のコマンドはそのまま確かめられる
        # 拡張グロブ（@(o)・+(o)・!(x) など）も「何にでもなる」の * に置き換える（PR #103 の再レビューの推奨。
        # 前の行で shopt -s extglob とすれば /usr/bin/d@(o)cker は docker になる）
        if (SQ[qi] ~ /\$\(|`|[?*+@!]\(/) { cs = cs_replace(SQ[qi]); if (cs != SQ[qi]) SQ[++sqn] = cs }
      }
    }
    # s の i 文字目の「(」に対応する「)」の位置（なければ 0）。かっこの深さを数え、引用符（'…'・"…"・`…`）の中と
    # \ の次の文字は数えない（PR #103 の再レビューの必須。中に「(」を含む d$( (true) )ocker や d$(: "(")ocker を
    # 置き換えるため）
    function paren_end(s, i,   n, d, c, q) {
      n = length(s); d = 0; q = ""
      for (; i <= n; i++) {
        c = substr(s, i, 1)
        if (q == "\047") { if (c == "\047") q = ""; continue }
        if (c == "\\") { i++; continue }
        if (q != "") { if (c == q) q = ""; continue }
        if (c == "\047" || c == "\"" || c == "`") { q = c; continue }
        if (c == "(") d++
        else if (c == ")") { d--; if (d == 0) return i }
      }
      return 0
    }
    # s の i 文字目の「`」を閉じる「`」の位置（なければ 0）。\ の次の文字（中のエスケープした「\`」）は飛ばす
    # （PR #103 の再レビューの推奨。d`true \`true\``ocker を最初の「\`」で閉じたとみなさない）
    function bq_end(s, i,   n, c) {
      n = length(s)
      for (i++; i <= n; i++) {
        c = substr(s, i, 1)
        if (c == "\\") { i++; continue }
        if (c == "`") return i
      }
      return 0
    }
    # 左から順に、コマンド置換と算術展開（$(…)・$((…))・`…`）を ${__cs} に、拡張グロブ（?(…)・*(…)・+(…)・@(…)・!(…)）を
    # * に置き換える。閉じないものは、そこから終わりまでを置き換える（残りは何にでもなるとみなす。厳しい側）。
    # 置き換えるたびに「(」か「`」が1つ以上減るので止まる（念のため 1000 回の上限もある）
    function cs_replace(s,   k, st, e, rep) {
      for (k = 0; k < 1000; k++) {
        if (!match(s, /\$\(|`|[?*+@!]\(/)) break
        st = RSTART
        if (substr(s, st, 1) == "`") { e = bq_end(s, st); rep = "${__cs}" }
        else if (substr(s, st, 1) == "$") { e = paren_end(s, st + 1); rep = "${__cs}" }
        else { e = paren_end(s, st + 1); rep = "*" }
        if (e == 0) e = length(s)
        s = substr(s, 1, st - 1) rep substr(s, e + 1)
      }
      return s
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

# 読むファイルの列。ワークフローから始め、ローカルのアクション（uses: ./…）の action.yml と
# ローカルの再利用ワークフローを見つけるたびに足す（#53）。同じファイルは1度だけ読む。
declare -A seen=()
queue=()
enqueue() { # <ファイル>
  local real
  real="$(realpath -e -- "$1")" || { errors+=("ファイルを読めません: $1"); return 0; }
  # ワークフローのファイルも、リンクでリポジトリの外を指すものは読まずに落とす（#95）
  if ! inside_repo "$real"; then
    errors+=("$1 がリポジトリの外を指しています（リンクをたどった先）")
    return 0
  fi
  [[ -n "${seen[$real]:-}" ]] && return 0
  seen[$real]=1
  queue+=("$real")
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
      expand) errors+=("${rel}:${ln} の語は、変数の展開（\$X・\${X:-…}）かファイル名の展開（? * [ ]）で docker になりうるので読みません（展開を使わずに書いてください）: $val") ;;
      local) local_action "${rel}:${ln}" "$val" ;;
      *) errors+=("${rel}:${ln} の読み取りの結果が想定と違います: $kind") ;;
    esac
  done <<<"$scanned"
  while IFS=$'\t' read -r ln ref; do
    [[ -z "$ref" ]] && continue
    check_ref "${rel}:${ln}" "$ref"
  done < <(pinned_tokens "$f")
done

# Dockerfile（deploy/Dockerfile）が取ってくるイメージを「種類<TAB>行番号<TAB>値」で出す（#95）。
#   img : FROM のイメージ、COPY・ADD の --from、RUN の --mount の from= の値で、前の段の名前でも scratch でもないもの。
#         数字だけの値を前の段の番号として除くのは COPY・ADD の --from だけ（FROM と from= ではイメージとして出す）
#   bad : 決まった形で読めなかった理由。syntax の指示（# syntax=… など）は、固定していても img でなく bad として出す
#         （別の読み取り部品が Dockerfile を読むと、この検査の読み方が当てはまらなくなるため）
# 命令は大文字・小文字を区別しない。行末の \ の続きはつなげて読み、続きの途中のコメントの行は除く。
# BuildKit と読み方が分かれうる書き方は、読み方を合わせるのでなく落とす（一覧はスクリプトの冒頭）。
scan_dockerfile() {
  # バイト単位で読む（先頭の BOM を3バイトとして比べるため。UTF-8 のロケールの gawk では %c が文字になる）
  LC_ALL=C awk '
    function emit(kind, ln, v) { printf "%s\t%d\t%s\n", kind, ln, v }
    # idx が 1 のときだけ、数字だけの値を前の段の番号として読み飛ばす（COPY・ADD の --from。BuildKit が段の番号として
    # 読むのは COPY の --from だけで、FROM と RUN の --mount の from= では数字だけの値もイメージの名前として読む）
    function ref(ln, v, idx) {
      if (tolower(v) in stage || (idx && v ~ /^[0-9]+$/) || tolower(v) == "scratch") return
      emit("img", ln, v)
    }
    function instr(text, ln,   n, w, i, j, kw, v, img, parts, p, k, o) {
      # 区切りは空白とタブだけ。BuildKit が空白とみなすほかの文字（制御文字、0x85・0xA0 のバイト、Unicode の空白）は、
      # 下の行ごとの確かめで落としてあるので、ここに来る行では BuildKit と同じ区切りになる
      n = split(text, w, /[ \t]+/)
      i = (w[1] == "") ? 2 : 1
      kw = toupper(w[i])
      # ヒアドキュメント：BuildKit は、COPY・ADD・RUN（ONBUILD の中を含む）の行に「<<」があると、続く行を中身として
      # 読み、命令としては読まない。ここでは読み分けないので、「<<」を含む命令はどれも落とす（PR #103 の再々レビューの
      # 必須2。中身の「FROM … AS <名前>」を段の名前として登録すると、後の --from=<名前> を確かめない緩い側に倒れる）
      if (index(text, "<<")) { emit("bad", ln, kw " のヒアドキュメント（<<）は読みません（中身の行を命令と読み分けないため）"); return }
      # ONBUILD の命令は、その段を FROM で土台にした段で動く（ONBUILD COPY --from=… もイメージを取ってくる）。読まずに落とす
      if (kw == "ONBUILD") { emit("bad", ln, "ONBUILD は読みません（土台にした段で動く命令を確かめないため）"); return }
      if (kw == "FROM") {
        nfrom++
        # BuildKit はイメージの名前・オプションの引用符と \ を解くので、読み方の差が出ないよう落とす
        for (j = i + 1; j <= n; j++)
          if (w[j] ~ /["\047\\]/) { emit("bad", ln, "FROM の引用符・\\ を読めません: " text); return }
        for (j = i + 1; j <= n && w[j] ~ /^--/; j++)
          if (w[j] !~ /^--platform=[^ \t]+$/) { emit("bad", ln, "FROM のオプション " w[j] " を読めません"); return }
        img = w[j]
        if (img == "") { emit("bad", ln, "FROM のイメージがありません"); return }
        if (j + 1 <= n && !(j + 2 == n && toupper(w[j + 1]) == "AS")) { emit("bad", ln, "FROM の書き方を読めません: " text); return }
        if (img ~ /\$/) emit("bad", ln, "FROM のイメージに変数があります（固定を確かめられません）: " img)
        else ref(ln, img, 0)
        if (j + 2 == n) {
          # BuildKit は段の名前を小文字にして ^[a-z][a-z0-9-_.]*$ で確かめ、合わなければ止まる。合わない名前（数字だけの
          # 名前など）は段の名前として登録せずに落とす（後の FROM 0 などを段とみなして読み飛ばさないため）
          if (tolower(w[n]) !~ /^[a-z][a-z0-9_.-]*$/) { emit("bad", ln, "FROM の段の名前 " w[n] " を読めません"); return }
          stage[tolower(w[n])] = 1
        }
        return
      }
      if (kw == "COPY" || kw == "ADD" || kw == "RUN") {
        for (j = i + 1; j <= n && w[j] ~ /^--/; j++) {
          # オプションの名前は大文字・小文字をそろえて読む（BuildKit が受け付けない形でも、厳しい側に倒す）
          o = tolower(w[j])
          # 知らないオプションは落とす（BuildKit も知らないオプションでは止まる。黙って読み飛ばすと、--from や
          # --mount を別の形で書いたものを取りこぼしうる。PR #103 の再レビュー）。使うときは、イメージを取って
          # くるかどうかを確かめてから一覧に足す
          if (o !~ (kw == "RUN" ? RUN_OPT : (kw == "ADD" ? ADD_OPT : COPY_OPT))) {
            emit("bad", ln, kw " のオプション " w[j] " を読めません（scripts/check-image-pins.sh の一覧を確かめてください）")
          }
          else if (w[j] ~ /["\047\\]/) {
            # BuildKit はオプションの引用符と \ を解き、引用符の中の空白では語を区切らない（--fr"om"=… は --from=…、
            # --chown="0 --from=…" は1つのオプション）。--mount の値はさらに CSV として読まれ、引用符が外れる。
            # どのオプションでも、引用符と \ は読まずに落とす（PR #103 のレビュー・再々レビュー）
            emit("bad", ln, kw " の " w[j] " の引用符を読めません（引用符・\\ を使わずに書いてください）")
          }
          else if (o ~ /^--from=/) { v = substr(w[j], 8); if (v ~ /\$/) emit("bad", ln, kw " の --from に変数があります: " v); else ref(ln, v, 1) }
          else if (o == "--from" || o == "--mount") emit("bad", ln, kw " の " w[j] " の書き方を読めません（" o "=<値> と書いてください）")
          else if (o ~ /^--mount=/) {
            k = split(substr(w[j], 9), parts, ",")
            # キーは大文字・小文字を区別しない（BuildKit は FROM=alpine:3 も読む。PR #103 のレビュー）
            for (p = 1; p <= k; p++) if (tolower(parts[p]) ~ /^[ \t]*from[ \t]*=/) {
              v = parts[p]; sub(/^[^=]*=/, "", v)
              if (v ~ /\$/) emit("bad", ln, "RUN の --mount の from に変数があります: " v); else ref(ln, v, 0)
            }
          }
        }
      }
    }
    BEGIN {
      cur = ""; started = 0; BOM = sprintf("%c%c%c", 239, 187, 191)
      # COPY・ADD・RUN で読むオプション（名前は小文字にそろえて比べる）。--from と --mount は値を読んで確かめる。
      # ADD の --from は BuildKit にはないが、書かれていれば読んで確かめる（厳しい側）
      COPY_OPT = "^--(from|chown|chmod|link|parents|exclude)(=|$)"
      ADD_OPT  = "^--(from|chown|chmod|link|keep-git-dir|checksum|exclude|unpack)(=|$)"
      RUN_OPT  = "^--(mount|network|security|device)(=|$)"
    }
    {
      line = $0
      # BuildKit は1行目の先頭の BOM だけを外し、行末の CR を外す
      if (NR == 1 && substr(line, 1, 3) == BOM) line = substr(line, 4)
      sub(/\r$/, "", line)
      # (1) 区切りの文字（PR #103 の再々レビューの必須1）：BuildKit は命令の語を [ \t\v\f\r] で区切り、オプションの
      #     間では 0x85・0xA0 のバイトも、行頭・コメント・指示の判定では Unicode の空白（U+00A0・U+3000 など）も空白と
      #     みなす。ここでは空白とタブだけで区切るので、ほかに空白になりうるものは落とす：タブ以外の制御文字
      #     （行の途中の CR を含む）はどの行でも、ASCII 以外のバイトはコメントの行（「#」で始まる行）の外で
      if (line ~ /[\001-\010\013-\037\177]/) emit("bad", NR, "タブ以外の制御文字（改ページ・垂直タブ・行の途中の CR など）があります")
      iscomment = (line ~ /^[ \t]*#/)
      if (!iscomment && line ~ /[\200-\377]/) emit("bad", NR, "コメントの行の外に ASCII 以外の文字があります（BuildKit が空白として読む文字がありうるため）")
      # (2) 指示：BuildKit は、行頭と「#」の後の Unicode の空白を飛ばして指示を読み、syntax は「//」の後も読む
      #     （PR #103 のレビューの必須1）。syntax の指示は別の読み取り部品（イメージ）で Dockerfile を読ませるので、
      #     固定していても、この検査の読み方が当てはまらなくなる。escape の指示は行の続きの記号を変える。どちらも、
      #     ファイルのどこにあっても、空白になりうる ASCII 以外のバイトを挟んでいても落とす（厳しい側）。
      #     落としたうえで、ほかの行と同じく読み進める（読み飛ばすと、続きの行の読み方が BuildKit と変わるため）
      if (match(line, /^[ \t\200-\377]*(#|\/\/)[ \t\200-\377]*[A-Za-z][A-Za-z0-9]*[ \t]*=/)) {
        name = substr(line, 1, RLENGTH); sub(/[ \t]*=$/, "", name)
        match(name, /[A-Za-z][A-Za-z0-9]*$/); name = tolower(substr(name, RSTART))
        if (name == "syntax") emit("bad", NR, "syntax の指示は読みません（別の読み取り部品で読まれ、この検査の読み方が当てはまらないため）")
        if (name == "escape") emit("bad", NR, "escape の指示は読みません（行の続きの記号が変わるため）")
      }
      # (3) JSON の形の syntax の指示（ファイル全体が {"syntax": …} の JSON）。FROM がないので件数でも落ちるが、理由を出す
      if (!started && !(NR == 1 && line ~ /^#!/) && line !~ /^[ \t]*$/) {
        started = 1
        if (line ~ /^[ \t]*\{/) emit("bad", NR, "JSON の形の Dockerfile は読みません（syntax の指示を JSON で書けるため）")
      }
      if (iscomment || (cur != "" && line ~ /^[ \t]*$/)) next
      if (cur == "") curln = NR
      # (4) 行の続き：BuildKit は、行末の \ の前が \ でないときだけ続きとみなす（「\\」で終わる行は続きでない）。
      #     続きの読み違いは、厳しい側にも緩い側にも倒れうるので、「\\」で終わる行は落とす
      if (line ~ /\\\\[ \t]*$/) emit("bad", NR, "行末の「\\\\」は読みません（行の続きかどうかを読み違えないため）")
      # 続きの行は、BuildKit と同じく空白を挟まずにつなぐ（PR #103 の再レビューの必須。空白を挟むと、
      # 語の途中で切った「FR\」「OM alpine:3」や「--fr\」「om=alpine:3」を別の語として読み違える）
      if (line ~ /\\[ \t]*$/) { sub(/\\[ \t]*$/, "", line); cur = cur line; next }
      cur = cur line
      if (cur !~ /^[ \t]*$/) instr(cur, curln)
      cur = ""
    }
    END {
      if (cur !~ /^[ \t]*$/) instr(cur, curln)
      emit("count", 0, nfrom + 0)
    }
  ' "$1"
}

df_rel="${dockerfile#"$repo_real"/}"
# NUL のバイトは awk の実装によって扱いが違うので、awk で読む前に確かめて落とす（UTF-16 の Dockerfile もここで落ちる）
nul_count="$(LC_ALL=C tr -cd '\000' <"$dockerfile" | wc -c)"
[[ "$nul_count" =~ ^[[:space:]]*0$ ]] || errors+=("${df_rel} に NUL のバイトがあります（UTF-16 などは読みません）")
df_scanned="$(scan_dockerfile "$dockerfile")"
while IFS=$'\t' read -r kind ln val; do
  [[ -z "$kind" ]] && continue
  case "$kind" in
    img) [[ "$val" =~ $digest_re ]] || errors+=("${df_rel}:${ln} のイメージがダイジェストで固定されていません: $val") ;;
    bad) errors+=("${df_rel}:${ln} の書き方を読めません: $val") ;;
    count) df_from="$val" ;;
    *) errors+=("${df_rel}:${ln} の読み取りの結果が想定と違います: $kind") ;;
  esac
done <<<"$df_scanned"
# 読み取りが途中で止まって何も出さなかったときも落ちるよう、件数の行がないときは 0 とみなす
[[ "${df_from:-0}" =~ ^[0-9]+$ && "${df_from:-0}" -gt 0 ]] || errors+=("${df_rel} から FROM の命令を1つも読めません")

if [[ ${#errors[@]} -gt 0 ]]; then
  echo "コンテナイメージの固定に問題があります:"
  printf '%s\n' "${errors[@]}" | awk '!seen[$0]++' | sed 's/^/  - /'
  echo "ワークフローのイメージは deploy/compose.yaml と同じ参照（タグとダイジェスト）にそろえてください。"
  echo "ワークフローでしか使わないイメージは、compose.yaml に profiles 付きのサービスとして置きます（gitleaks の例を参照）。"
  exit 1
fi
echo "コンテナイメージの固定: 問題はありません。"
