#!/usr/bin/env bash
# リリースのひとまとまりを作り、その部品表を脆弱性の情報と照らし合わせる（#1628。手順と読み方は docs/operations/release.md）。
#
# 使い方
#   scripts/release.sh build <名前> --since <前のリリースの名前かコミット|none> [--no-image]
#       今のコミット（HEAD）からイメージをビルドし、<置き場>/<名前>/ に次をそろえる。未コミットの変更は入らない。
#         image.tar                イメージ（docker load で戻せる）。--no-image なら残さない（週1回の確認用）
#         sbom-image.cdx.json      イメージの部品表（OS の部品・.NET の実行環境・サーバーの部品）
#         sbom-app.cdx.json        アプリの依存部品の部品表（ロックファイルから。画面の部品はまとめられてイメージからは読めないため）
#         os-packages.txt          OS の部品の名前・版・機種（イメージの中の dpkg の一覧）
#         data-formats.json        このリリースが読めるデータ形式の版
#         changes.md               前のリリースからの変更
#         release.json・SHA256SUMS コミット・イメージの ID・土台のイメージ・道具の版と、各ファイルのハッシュ
#   scripts/release.sh check <名前>
#       ハッシュを確かめ、脆弱性の情報を最新にし、見本（古い部品）で見つけられることを確かめてから、2つの部品表を照らし合わせる。
#       結果の全体は <置き場>/<名前>/checks/<日時>/ に残し、docs/status/vulnerability-checks.md に足す1行を出す。
#   scripts/release.sh sample
#       見本の確かめだけを行う。
#
# 環境変数
#   ZERO_RELEASES_DIR   置き場（既定 ~/zero-releases。リポジトリの外。消えない端末に置く）
#   ZERO_GRYPE_DB_DIR   脆弱性の情報の置き場（既定 ~/.cache/zero-grype。約4GB）
# 終了コード：0 終わった（脆弱性が見つかったときも0。要る対応は人か担当が結果を読んで決める）、1 確かめられなかった、2 使い方の誤り
#
# 守ること：確かめられないときに「見つからなかった」と言わない（情報が古い・取れない、見本で見つからない、部品表に OS の部品が足りないときは
# 1 で止まる）。部品表やイメージを読む道具のコンテナは通信なしで動かす。通信するのは、何も渡さずに脆弱性の情報を取る回だけ。
set -euo pipefail
cd "$(dirname "$0")/.."
umask 022 # 取り出したソースの権限がイメージに移る。狭くすると、イメージの中の実行用の利用者がアプリのファイルを読めない

die() { echo "release: $*" >&2; exit 1; }
usage() { echo "使い方: $0 build <名前> --since <前のリリースの名前かコミット|none> [--no-image] | check <名前> | sample" >&2; exit 2; }
step() { printf '\n== %s ==\n' "$1" >&2; }

releases="$(realpath -m -- "${ZERO_RELEASES_DIR:-$HOME/zero-releases}")"
db_dir="$(realpath -m -- "${ZERO_GRYPE_DB_DIR:-$HOME/.cache/zero-grype}")"
sample=scripts/release-sample.cdx.json
# 見本で必ず見つかるべきもの（部品 脆弱性の番号）。OS・.NET の実行環境・サーバーの部品・画面の部品を1つずつ
sample_expected=(
  "libssl3t64 CVE-2025-9230"
  "Microsoft.AspNetCore.App.Runtime.linux-x64 GHSA-5rrx-jjjq-q2r5"
  "Newtonsoft.Json GHSA-5crp-9r3c-p9vr"
  "lodash GHSA-35jh-r3h4-6jhm"
)

valid_name() { [[ "$1" =~ ^[0-9A-Za-z][0-9A-Za-z._-]{0,63}$ ]]; }

# 道具のイメージは deploy/compose.yaml の参照（ダイジェストで固定。Dependabot が更新を提案する）を使う
tool_image() {
  local img
  img="$(docker compose -f deploy/compose.yaml --profile tools config --format json | jq -r --arg s "$1" '.services[$s].image // empty')"
  [[ "$img" =~ ^anchore/$1:v[0-9.]+@sha256:[0-9a-f]{64}$ ]] || die "deploy/compose.yaml の $1 の参照を読めない（${img:-なし}）"
  echo "$img"
}

# tool_run <docker run の引数…>：道具を、今の利用者・読み取り専用・権限なしで動かす
tool_run() {
  docker run --rm --read-only --tmpfs /tmp:size=4g,mode=1777 --user "$(id -u):$(id -g)" --cap-drop ALL --security-opt no-new-privileges "$@"
}

# --- 部品表を作る -------------------------------------------------------------------------------------------------

# 読めるデータ形式の版を、リリースするソースから読む。1つでも読めなければ止める（空の一覧を残さない）
data_formats() {
  local src="$1" files="$1/src/Zero.Kernel/Portability/PortableFiles.cs" fhir="$1/src/Modules/Zero.Modules.FhirApi/Interchange/FhirInterchangeConstants.cs"
  local current readable chain fhir_version jp_core migrations="[]" dir last count
  current="$(sed -nE 's/^ *public const int CurrentVersion = ([0-9]+);.*/\1/p' "$files")"
  readable="$(sed -nE 's/^ *public static readonly IReadOnlyList<int> ReadableVersions = (\[[0-9, ]+\]);.*/\1/p' "$files")"
  chain="$(sed -nE '/class ChainFormatVersion/,/^}/s/^ *public const short Current = ([0-9]+);.*/\1/p' "$src/src/Zero.Kernel/Chain/HashChain.cs")"
  fhir_version="$(sed -nE 's/^ *public const string FhirVersion = "([^"]+)";.*/\1/p' "$fhir")"
  jp_core="$(sed -nE 's/^ *public const string JpCoreVersion = "([^"]+)";.*/\1/p' "$fhir")"
  for dir in "$src"/src/Modules/*/Migrations; do
    last="$(find "$dir" -maxdepth 1 -name '[0-9]*_*.cs' ! -name '*.Designer.cs' -printf '%f\n' | LC_ALL=C sort | tail -n 1)"
    count="$(find "$dir" -maxdepth 1 -name '[0-9]*_*.cs' ! -name '*.Designer.cs' | wc -l)"
    [[ -n "$last" ]] || die "移行のファイルがない：${dir#"$src"/}"
    migrations="$(jq -c --arg m "$(basename "$(dirname "$dir")")" --arg l "${last%.cs}" --argjson c "$count" '. + [{module: $m, last: $l, count: $c}]' <<<"$migrations")"
  done
  jq -n --argjson current "${current:-null}" --argjson readable "${readable:-null}" --argjson chain "${chain:-null}" \
    --arg fhir "$fhir_version" --arg jp "$jp_core" --argjson migrations "$migrations" '
    if ($current == null or $chain == null or $fhir == "" or $jp == "" or ($migrations | length) == 0
        or ($readable | index($current)) == null) then error("データ形式の版を読めない") else
    { tenantExport: { format: "zero.tenant-export", writes: $current, reads: $readable },
      database: { note: "この版までの移行が当たった DB を読む。古い DB は --migrate でここまで上げる", migrations: $migrations },
      hashChain: { writes: $chain },
      fhirExport: { note: "書き出しだけ", fhir: $fhir, jpCore: $jp } } end' \
    || die "データ形式の版を読めない（ソースの書き方が変わったなら data_formats を直す）"
}

# deb_list <部品表>：部品表にある OS の部品を「名前<TAB>版」で出す
deb_list() { jq -r '.components[] | select((.purl // "") | startswith("pkg:deb/")) | "\(.name)\t\(.version)"' "$1" | LC_ALL=C sort -u; }

cmd_build() {
  local name="${1:-}" since="" keep_image=true
  valid_name "$name" || usage
  shift
  while (( $# > 0 )); do
    case "$1" in
      --since) (( $# >= 2 )) || usage; since="$2"; shift 2 ;;
      --no-image) keep_image=false; shift ;;
      *) usage ;;
    esac
  done
  [[ -n "$since" ]] || usage
  local dest="$releases/$name" commit prev="" on_main=false syft
  [[ ! -e "$dest" ]] || die "同じ名前のリリースがある：$dest（作り直すなら別の名前にする）"
  commit="$(git rev-parse HEAD)"
  # PR は1つのコミットにまとめて取り込むので、ブランチのコミットは main の履歴に残らない
  local since_hint="main にあるコミットを渡す。記録にまだなければ --since none。浅い取得の作業コピーなら git fetch --unshallow origin を先に流す"
  if [[ "$since" != none ]]; then
    if valid_name "$since" && [[ -f "$releases/$since/release.json" ]]; then since="$(jq -r .commit "$releases/$since/release.json")"; fi
    prev="$(git rev-parse --verify --quiet --end-of-options "$since^{commit}")" || die "前のリリースが見つからない：$since（$since_hint）"
    git merge-base --is-ancestor "$prev" "$commit" || die "前のリリース（${prev:0:12}）が、今のコミットの履歴にない（$since_hint）"
  fi
  if git merge-base --is-ancestor "$commit" origin/main 2>/dev/null; then on_main=true; fi
  [[ -z "$(git status --porcelain --untracked-files=no)" ]] || echo "release: 未コミットの変更は入らない（${commit:0:12} から作る）" >&2
  syft="$(tool_image syft)"

  mkdir -p "$releases"
  work="$(mktemp -d "$releases/.$name.XXXXXX")"
  tag="zero-release:$name" # docker load で戻したときの名前になる
  trap 'docker image rm -f "$tag" >/dev/null 2>&1 || true; rm -rf "$work"' EXIT
  local out="$work/out" src="$work/src" locks="$work/locks"
  mkdir "$out" "$src" "$locks" "$locks/api" "$locks/web"
  git archive --format=tar "$commit" | tar -x -C "$src"

  step "イメージのビルド（${commit:0:12}。OS の部品を今の版で入れるため、前のビルドの残りは使わない）"
  # shellcheck source=scripts/cloud/remote-flag.sh
  source scripts/cloud/remote-flag.sh
  cloud_build_args
  docker build --no-cache "${CLOUD_BUILD_ARGS[@]}" \
    --label "org.opencontainers.image.version=$name" --label "org.opencontainers.image.revision=$commit" \
    -f "$src/deploy/Dockerfile" -t "$tag" "$src" >&2
  local unreadable
  unreadable="$(docker run --rm --network none --read-only --entrypoint find "$tag" /app ! -readable)"
  [[ -z "$unreadable" ]] || die "イメージの実行用の利用者が読めないファイルがある：$(head -n 3 <<<"$unreadable")"
  docker save -o "$out/image.tar" "$tag"

  step "部品表の作成"
  tool_run --network none -v "$out:/in:ro" "$syft" scan docker-archive:/in/image.tar -q \
    --source-name zero --source-version "$name" -o cyclonedx-json >"$out/sbom-image.cdx.json"
  cp "$src/src/Zero.Api/packages.lock.json" "$locks/api/"
  cp "$src/web/package.json" "$src/web/package-lock.json" "$locks/web/"
  tool_run --network none -v "$locks:/in:ro" "$syft" scan dir:/in -q \
    --source-name zero-app --source-version "$name" -o cyclonedx-json >"$out/sbom-app.cdx.json"
  # shellcheck disable=SC2016 # dpkg-query の書式で、シェルの変数ではない
  docker run --rm --network none --read-only --entrypoint dpkg-query "$tag" -W -f '${Package}\t${Version}\t${Architecture}\n' \
    | LC_ALL=C sort >"$out/os-packages.txt"
  [[ -s "$out/os-packages.txt" ]] || die "イメージの OS の部品の一覧が空"
  # 部品表が OS の部品を取りこぼしていないか、イメージの中の一覧と名前・版で照らす
  diff <(cut -f1,2 "$out/os-packages.txt" | LC_ALL=C sort -u) <(deb_list "$out/sbom-image.cdx.json") >&2 \
    || die "部品表の OS の部品が、イメージの中の一覧と違う（上の差）"
  jq -e '[.components[] | .purl // "" | split("@")[0]] as $p
    | all("pkg:nuget/Microsoft.NETCore.App.Runtime.linux-x64", "pkg:nuget/Microsoft.AspNetCore.App.Runtime.linux-x64", "pkg:nuget/Npgsql"; . as $x | $p | index($x) != null)' \
    "$out/sbom-image.cdx.json" >/dev/null || die "イメージの部品表に .NET の実行環境かサーバーの部品がない"
  jq -e '[.components[] | .purl // "" | split("@")[0]] as $p | all("pkg:nuget/Npgsql", "pkg:npm/react"; . as $x | $p | index($x) != null)' \
    "$out/sbom-app.cdx.json" >/dev/null || die "アプリの部品表にサーバーか画面の部品がない"

  step "データ形式の版・変更の内容・目録"
  data_formats "$src" >"$out/data-formats.json"
  {
    echo "# $name の変更"
    echo
    if [[ -n "$prev" ]]; then echo "前のリリース（\`${prev:0:12}\`）から \`${commit:0:12}\` まで。"; else echo "最初から \`${commit:0:12}\` まで。"; fi
    echo
    git log --first-parent --format='- %cs `%h` %s' "${prev:+$prev..}$commit"
  } >"$out/changes.md"
  local image_id bases
  image_id="$(docker image inspect --format '{{.Id}}' "$tag")"
  bases="$(sed -nE 's/^FROM +([^ ]+@sha256:[0-9a-f]{64}).*/\1/p' "$src/deploy/Dockerfile" | jq -Rn '[inputs]')"
  [[ "$keep_image" == true ]] || rm "$out/image.tar"
  jq -n --arg name "$name" --arg commit "$commit" --arg prev "$prev" --argjson on_main "$on_main" --arg at "$(date -u +%FT%TZ)" \
    --arg id "$image_id" --argjson kept "$keep_image" --argjson bases "$bases" --arg syft "$syft" \
    '{name: $name, commit: $commit, previousCommit: (if $prev == "" then null else $prev end), commitOnMain: $on_main, builtAt: $at,
      imageId: $id, imageFile: (if $kept then "image.tar" else null end), baseImages: $bases, sbomTool: $syft}' >"$out/release.json"
  (cd "$out" && sha256sum -- * >SHA256SUMS)
  # 途中で別の実行が同じ名前を作っていたら、その中へ入れずに止まる（-T）。ファイルは書き換えない前提で読み取り専用にする
  chmod a-w "$out"/*
  mv -T -n "$out" "$dest"
  [[ ! -e "$out" ]] || die "同じ名前のリリースが先に作られた：$dest"
  echo "release: 作った：$dest" >&2
  [[ "$on_main" == true ]] || echo "release: 注意：このコミットは origin/main にない（試しの版として扱う）" >&2
  echo "release: 次は scripts/release.sh check $name" >&2
}

# --- 脆弱性の情報と照らし合わせる ---------------------------------------------------------------------------------

grype_update() {
  step "脆弱性の情報を最新にする"
  mkdir -p "$db_dir"
  tool_run -e GRYPE_DB_CACHE_DIR=/db -v "$db_dir:/db" "$grype" db update >&2 || die "脆弱性の情報を取れない。確かめていない（見つからなかった、ではない）"
}

# scan <部品表> <結果の置き場所>：通信なしで照らし合わせる。情報が5日より古いときは grype が失敗する
scan() {
  tool_run --network none -e GRYPE_DB_CACHE_DIR=/db -e GRYPE_DB_AUTO_UPDATE=false -e GRYPE_DB_VALIDATE_AGE=true -e GRYPE_DB_MAX_ALLOWED_BUILT_AGE=120h \
    -e GRYPE_CHECK_FOR_APP_UPDATE=false -v "$db_dir:/db:ro" -v "$(realpath "$1"):/in/sbom.json:ro" "$grype" sbom:/in/sbom.json -q -o json >"$2" \
    || die "照らし合わせに失敗した：$1。確かめていない（見つからなかった、ではない）"
  jq -e '(.matches | type) == "array" and .descriptor.db.status.valid == true and (.descriptor.db.status.built | type) == "string"' "$2" >/dev/null \
    || die "照らし合わせの結果を読めない：$1"
}

check_sample() {
  local result="$1" e
  step "見本（既知の脆弱性のある古い部品）で見つけられるか"
  scan "$sample" "$result"
  for e in "${sample_expected[@]}"; do
    jq -e --arg p "${e% *}" --arg v "${e#* }" 'any(.matches[]; .artifact.name == $p and .vulnerability.id == $v)' "$result" >/dev/null \
      || die "見本の ${e% *} の ${e#* } を見つけられない。照らし合わせが働いていない"
    echo "  見つけた：$e" >&2
  done
}

# summary <結果…>：脆弱性の番号で数えた件数（同じ番号が複数の部品に当たっても1件。重さが違えば最も重いもの）を、1行の文にする
summary() {
  jq -rs '
    def rank: . as $s | ["Critical", "High", "Medium", "Low", "Negligible"] | index($s) // length;
    [.[].matches[] | {id: .vulnerability.id, severity: .vulnerability.severity, fixed: (.vulnerability.fix.state == "fixed")}]
    | group_by(.id) | map({severity: (map(.severity) | min_by(rank)), fixed: any(.[]; .fixed)}) as $v
    | if ($v | length) == 0 then "見つからなかった" else
      [ (["Critical", "緊急"], ["High", "高"], ["Medium", "中"], ["Low", "低"], ["Negligible", "ごく低"], ["その他", "重さ不明"]) as [$k, $label]
        | [$v[] | select(.severity == $k or ($k == "その他" and ((.severity | IN("Critical", "High", "Medium", "Low", "Negligible")) | not)))]
        | select(length > 0) | "\($label) \(length)（直した版あり \(map(select(.fixed)) | length)）" ] | join("、") end' "$@"
}

cmd_check() {
  local name="${1:-}" dir out sum trial=""
  (( $# == 1 )) && valid_name "$name" || usage
  dir="$releases/$name"
  [[ -f "$dir/SHA256SUMS" ]] || die "リリースがない：$dir"
  (cd "$dir" && sha256sum --check --strict --quiet SHA256SUMS) || die "リリースの中身が、作ったときのハッシュと違う：$dir"
  for sum in sbom-image.cdx.json sbom-app.cdx.json release.json; do
    grep -q "  $sum\$" "$dir/SHA256SUMS" || die "SHA256SUMS に $sum がない：$dir"
  done
  [[ -n "$(deb_list "$dir/sbom-image.cdx.json")" ]] || die "イメージの部品表に OS の部品がない"
  grype="$(tool_image grype)"
  grype_update
  out="$dir/checks/$(date -u +%Y%m%dT%H%M%SZ)"
  work="$(mktemp -d)"
  trap 'rm -rf "$work"' EXIT
  check_sample "$work/sample.json"
  step "部品表の照らし合わせ"
  scan "$dir/sbom-image.cdx.json" "$work/image.json"
  scan "$dir/sbom-app.cdx.json" "$work/app.json"
  # OS の種類を読めないと、OS の部品の脆弱性が1件も出ない。大きい版（13.8 なら 13）が見本と違うと、その版の情報があることを見本で確かめたことにならない
  jq -e '.distro.name == "debian" and (.distro.version | length > 0)' "$work/image.json" >/dev/null || die "部品表から OS の種類（Debian）を読めていない"
  jq -es 'map(.distro.version | split(".")[0]) | .[0] == .[1]' "$work/image.json" "$work/sample.json" >/dev/null \
    || die "イメージの Debian の大きい版が見本と違う。土台の版を上げたなら、$sample と sample_expected も同じ版の部品に直す"
  mkdir -p "$out"
  cp "$work"/*.json "$out/"

  echo "直した版が出ているもの（部品・今の版・直した版・番号・重さ）："
  jq -rs '[.[].matches[] | select(.vulnerability.fix.state == "fixed")
      | [.artifact.name, .artifact.version, (.vulnerability.fix.versions | join(" ")), .vulnerability.id, .vulnerability.severity]] | unique
      | if length == 0 then "  なし" else .[] | "  " + join("  ") end' "$work/image.json" "$work/app.json"
  echo "緊急・高で、直した版がまだないもの（番号・重さ・部品）："
  jq -rs '[.[].matches[] | select(.vulnerability.fix.state != "fixed" and (.vulnerability.severity | IN("Critical", "High")))] | group_by(.vulnerability.id)
      | if length == 0 then "  なし" else .[] | "  \(.[0].vulnerability.id)  \(.[0].vulnerability.severity)  \(map(.artifact.name) | unique | join(" "))" end' \
    "$work/image.json" "$work/app.json"
  echo "結果の全体：$out"
  echo
  # main にないコミットの行は、次の週1回の確認の --since に使えない（docs/operations/release.md の3節）
  jq -e '.commitOnMain == true' "$dir/release.json" >/dev/null || trial="。main にない試しの版"
  echo "docs/status/vulnerability-checks.md に足す行（最後の欄に、要る対応とチケットを書く）："
  echo "| $(TZ=Asia/Tokyo date +%F) | $name（\`$(jq -r '.commit[0:12]' "$dir/release.json")\`${trial}） | \`$(sha256sum "$dir/sbom-image.cdx.json" | cut -c1-16)\` | $(jq -r '.descriptor.db.status.built[0:10]' "$work/image.json") | 見つけた | $(summary "$work/image.json") | $(summary "$work/app.json") |  |"
}

cmd_sample() {
  (( $# == 0 )) || usage
  grype="$(tool_image grype)"
  grype_update
  work="$(mktemp -d)"
  trap 'rm -rf "$work"' EXIT
  check_sample "$work/sample.json"
  echo "release: 見本の脆弱性をすべて見つけた"
}

for c in docker jq git; do command -v "$c" >/dev/null 2>&1 || die "$c がない"; done
sub="${1:-}"
(( $# > 0 )) && shift
case "$sub" in
  build) cmd_build "$@" ;;
  check) cmd_check "$@" ;;
  sample) cmd_sample "$@" ;;
  *) usage ;;
esac
