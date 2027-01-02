#!/usr/bin/env bash
# scripts/release.sh（リリースのひとまとまりを作る・部品表を脆弱性の情報と照らす。#1628）の試験。
# 偽の docker で、使い捨てのリポジトリと置き場を使う（イメージのビルド・通信はしない）。データ形式の版は、本物のソースの写しから読む
# （ソースの書き方が変わって読めなくなったら、ここで落ちる）。確かめること：
#   - build：必要なファイルがそろう、コミットした中身から作る、変更の内容が前のリリースからの分になる、途中で止まったら何も残さない
#   - check：確かめられないとき（情報を取れない、見本で見つからない、部品表・結果が欠けている、中身が変わった）に「見つからなかった」と言わない
#   - 部品表を読む道具は通信なしで動き、通信する回には脆弱性の情報の置き場しか渡さない
set -uo pipefail
src="$(cd "$(dirname "$0")/.." && pwd)"
T="$(mktemp -d)"
trap 'chmod -R u+w "$T"; rm -rf "$T"' EXIT
fails=0
ok() { echo "ok   - $1"; }
ng() { echo "FAIL - $1"; sed 's/^/       /' "$T/out" | tail -n 8; fails=$((fails + 1)); }
check() { if eval "$2"; then ok "$1"; else ng "$1"; fi; }

# --- 使い捨てのリポジトリ（本物のソースのうち、release.sh が読むものの写し）---
R="$T/repo"
mkdir -p "$R"
(cd "$src" && cp --parents scripts/release.sh scripts/release-sample.cdx.json scripts/cloud/remote-flag.sh deploy/compose.yaml deploy/Dockerfile \
  src/Zero.Kernel/Portability/PortableFiles.cs src/Zero.Kernel/Chain/HashChain.cs src/Modules/Zero.Modules.FhirApi/Interchange/FhirInterchangeConstants.cs \
  src/Zero.Api/packages.lock.json web/package.json web/package-lock.json src/Modules/*/Migrations/*.cs "$R") || exit 1
export GIT_CONFIG_NOSYSTEM=1 HOME="$T/home" GIT_AUTHOR_NAME=t GIT_AUTHOR_EMAIL=t@example.invalid GIT_COMMITTER_NAME=t GIT_COMMITTER_EMAIL=t@example.invalid
unset CLAUDE_CODE_REMOTE ZERO_SAVED_REMOTE_FLAG
mkdir -p "$HOME" "$T/bin"
git init -q -b main "$R"
git -C "$R" add -A
git -C "$R" commit -q -m 'はじめ'
first="$(git -C "$R" rev-parse HEAD)"

# --- 偽の docker ---
cat >"$T/bin/docker" <<'FAKE'
#!/usr/bin/env bash
printf '%s\n' "$*" >>"$FAKE_LOG"
all=" $* "
case "$all" in
  " compose "*" config "*)
    jq -n --arg s "$(grep -oE 'anchore/syft:[^ ]+' deploy/compose.yaml)" --arg g "$(grep -oE 'anchore/grype:[^ ]+' deploy/compose.yaml)" \
      '{services: {syft: {image: $s}, grype: {image: $g}}}' ;;
  " build "*) cp -r "${@: -1}" "$FAKE_CONTEXT"; exit "${FAKE_BUILD_RC:-0}" ;;
  " save -o "*) echo image >"$3" ;;
  " image inspect "*) echo "sha256:$(printf 'c%.0s' {1..64})" ;;
  " image rm "*) ;;
  *" --entrypoint find "*) printf '%s' "${FAKE_UNREADABLE:-}" ;;
  *" --entrypoint dpkg-query "*) printf 'zlib1g\t1:1.3-1\tamd64\nlibc6\t2.41-12\tamd64\n' ;;
  *" anchore/syft:"*" docker-archive:"*)
    jq -n --arg skip "${FAKE_SBOM_SKIP:-none}" '{bomFormat: "CycloneDX", components: [
      {name: "libc6", version: "2.41-12", purl: "pkg:deb/debian/libc6@2.41-12?distro=debian-13"},
      {name: "zlib1g", version: "1:1.3-1", purl: "pkg:deb/debian/zlib1g@1%3A1.3-1?distro=debian-13"},
      {name: "n", version: "10", purl: "pkg:nuget/Microsoft.NETCore.App.Runtime.linux-x64@10"},
      {name: "a", version: "10", purl: "pkg:nuget/Microsoft.AspNetCore.App.Runtime.linux-x64@10"},
      {name: "Npgsql", version: "10", purl: "pkg:nuget/Npgsql@10"}] | map(select(.name != $skip))}' ;;
  *" anchore/syft:"*" dir:"*)
    jq -n --arg skip "${FAKE_SBOM_SKIP:-none}" '{bomFormat: "CycloneDX", components: [
      {name: "Npgsql", version: "10", purl: "pkg:nuget/Npgsql@10"}, {name: "react", version: "19", purl: "pkg:npm/react@19"}] | map(select(.name != $skip))}' ;;
  *" anchore/grype:"*" db update "*) exit "${FAKE_UPDATE_RC:-0}" ;;
  *" anchore/grype:"*" sbom:"*)
    [[ -z "${FAKE_SCAN_RC:-}" ]] || exit "$FAKE_SCAN_RC"
    base() { jq -n --argjson m "$1" --argjson v "${FAKE_DB_VALID:-true}" --arg d "${FAKE_DISTRO-debian}" --arg dv "${2:-13}" \
      '{matches: $m, distro: {name: $d, version: $dv}, descriptor: {db: {status: {valid: $v, built: "2027-01-01T00:00:00Z"}}}}'; }
    hit() { jq -cn --arg p "$1" --arg i "$2" --arg s "$3" --arg f "$4" '{artifact: {name: $p, version: "1"}, vulnerability: {id: $i, severity: $s, fix: {state: $f, versions: (if $f == "fixed" then ["2"] else [] end)}}}'; }
    case "$all" in
      *release-sample.cdx.json:*)
        m="$( { hit libssl3t64 CVE-2025-9230 Critical fixed; hit Microsoft.AspNetCore.App.Runtime.linux-x64 GHSA-5rrx-jjjq-q2r5 Critical fixed
          hit Newtonsoft.Json GHSA-5crp-9r3c-p9vr High fixed; hit lodash GHSA-35jh-r3h4-6jhm High fixed; } | jq -cs --arg miss "${FAKE_SAMPLE_MISS:-none}" 'map(select(.artifact.name != $miss))')"
        base "$m" ;;
      *sbom-image.cdx.json:*)
        if [[ -n "${FAKE_FOUND:-}" ]]; then
          m="$( { hit libc6 CVE-1 High fixed; hit libc-bin CVE-1 High fixed; hit perl-base CVE-2 Low not-fixed; hit perl-modules CVE-2 Critical not-fixed; hit zlib1g CVE-3 Unknown not-fixed; } | jq -cs .)"
          base "$m" 13.8
        else base '[]' "${FAKE_IMAGE_DEBIAN:-13.8}"; fi ;;
      *) base '[]' ;;
    esac ;;
  *) echo "偽の docker：知らない呼び出し：$*" >&2; exit 99 ;;
esac
FAKE
chmod +x "$T/bin/docker"
export PATH="$T/bin:$PATH" FAKE_LOG="$T/log" FAKE_CONTEXT="$T/context" ZERO_RELEASES_DIR="$T/releases" ZERO_GRYPE_DB_DIR="$T/db"
rel() { : >"$FAKE_LOG"; rm -rf "$FAKE_CONTEXT"; env "${E[@]}" "$R/scripts/release.sh" "$@" >"$T/out" 2>&1; rc=$?; E=(A=); }
E=(A=)
has() { grep -qF -- "$1" "$T/out"; }
leftover() { find "$T/releases" -mindepth 1 -maxdepth 1 -name ".*" 2>/dev/null | grep -q .; }

# --- build ---
echo '未コミット' >"$R/web/uncommitted.txt"; echo '// 未コミット' >>"$R/web/package.json"
rel build r1 --since none
d="$T/releases/r1"
check "build：リリースを作れる" "[[ $rc == 0 ]]"
check "build：必要なファイルがそろう" "[[ \$(ls '$d' | tr '\n' ' ') == 'SHA256SUMS changes.md data-formats.json image.tar os-packages.txt release.json sbom-app.cdx.json sbom-image.cdx.json ' ]]"
check "build：未コミットの変更・追跡外のファイルは入らない" "[[ ! -e '$FAKE_CONTEXT/web/uncommitted.txt' ]] && cmp -s '$FAKE_CONTEXT/web/package.json' '$src/web/package.json'"
check "build：取り出したソースは、ほかの利用者（イメージの実行用の利用者）も読める" "[[ -z \$(find '$FAKE_CONTEXT' -type f ! -perm -o=r) ]]"
check "build：前のビルドの残りを使わない（OS の部品の版が古いままにならない）" "grep -q '^build --no-cache ' '$FAKE_LOG'"
check "build：コミットとイメージの ID が残る" "jq -e --arg c '$first' '.commit == \$c and (.imageId | startswith(\"sha256:ccc\")) and (.baseImages | length) == 4' '$d/release.json' >/dev/null"
check "build：OS の部品の名前・版・機種が残る" "grep -qP '^libc6\t2\.41-12\tamd64\$' '$d/os-packages.txt'"
readable="$(sed -nE 's/.*ReadableVersions = (\[.*\]);/\1/p' "$src/src/Zero.Kernel/Portability/PortableFiles.cs")"
check "build：読めるデータ形式の版が、ソースの一覧と同じ" "jq -e --argjson r '$readable' '.tenantExport.reads == \$r and (.tenantExport.reads | length) > 1' '$d/data-formats.json' >/dev/null"
modules="$(find "$src"/src/Modules -mindepth 2 -maxdepth 2 -name Migrations | wc -l)"
ids="$(cat "$src"/src/Modules/*/Migrations/*.cs | grep -c '^\[Migration(\|^ *\[Migration(')"
check "build：DB の移行が、全モジュールの分あり、数が印（[Migration]）の数と同じ（$modules モジュール・$ids 件）" \
  "jq -e '(.database.migrations | length) == $modules and ([.database.migrations[].count] | add) == $ids' '$d/data-formats.json' >/dev/null"
check "build：部品表を作る道具は通信なしで動く" "! grep 'anchore/syft:' '$FAKE_LOG' | grep -v ' config ' | grep -qv -- '--network none'"
rel build r1 --since none
check "build：同じ名前では作り直さない" "[[ $rc == 1 ]] && has '同じ名前のリリースがある'"

git -C "$R" checkout -q -- web/package.json
git -C "$R" commit -q --allow-empty -m '2つめの変更'
rel build r2 --since r1 --no-image
check "build：変更の内容は、前のリリースからの分だけ" "[[ $rc == 0 ]] && grep -q '2つめの変更' '$T/releases/r2/changes.md' && ! grep -q 'はじめ' '$T/releases/r2/changes.md'"
check "build：--no-image ではイメージを残さず、そう記録する" "[[ ! -e '$T/releases/r2/image.tar' ]] && jq -e '.imageFile == null' '$T/releases/r2/release.json' >/dev/null"

limited() { # <何を> <回数>：部品表の道具を動かした回数と、そのすべてで権限が絞られていること
  check "$1：道具は毎回（$2 回）、読み取り専用・権限なし・今の利用者で動く" \
    "[[ \$(grep -c '^run .*anchore/' '$FAKE_LOG') == $2 && \$(grep '^run .*anchore/' '$FAKE_LOG' | grep -F -- ' --read-only ' | grep -F -- ' --user $(id -u):$(id -g) ' \
      | grep -F -- ' --cap-drop ALL ' | grep -cF -- ' --security-opt no-new-privileges ') == $2 ]]"
}
limited "build" 2

refuse() { # <名前> <出力にあるべき文> <環境変数> <引数…>
  local name="$1" text="$2"; E=("$3"); shift 3
  rel "$@"
  check "$name" "[[ $rc == 1 ]] && has '$text' && [[ ! -e '$T/releases/bad' ]] && ! leftover"
}
refuse "build：部品表が OS の部品を取りこぼすと止まり、何も残さない" "部品表の OS の部品が、イメージの中の一覧と違う" FAKE_SBOM_SKIP=zlib1g build bad --since none
refuse "build：イメージの部品表に .NET の実行環境がないと止まる" ".NET の実行環境かサーバーの部品がない" FAKE_SBOM_SKIP=n build bad --since none
refuse "build：アプリの部品表に画面の部品がないと止まる" "サーバーか画面の部品がない" FAKE_SBOM_SKIP=react build bad --since none
refuse "build：実行用の利用者が読めないファイルがあると止まる" "読めないファイルがある" FAKE_UNREADABLE=/app/appsettings.json build bad --since none
refuse "build：前のリリースが見つからないと止まる" "前のリリースが見つからない" A= build bad --since nothing
# PR を1つのコミットにまとめて取り込んだ後の main：ブランチで作った版のコミットは履歴にない
main_commit="$(git -C "$R" rev-parse HEAD)"
git -C "$R" checkout -q -b topic
git -C "$R" commit -q --allow-empty -m 'ブランチの途中'
topic="$(git -C "$R" rev-parse HEAD)"
git -C "$R" checkout -q main
git -C "$R" commit -q --allow-empty -m 'まとめて取り込んだコミット'
refuse "build：まとめて取り込んだ後の main に、ブランチのコミットを渡すと、--since none を案内して止まる" \
  "が、今のコミットの履歴にない（main にあるコミットを渡す。記録にまだなければ --since none" A= build bad --since "$topic"
E=(FAKE_BUILD_RC=1); rel build bad --since none
check "build：ビルドに失敗したら何も残さない" "[[ $rc != 0 && ! -e '$T/releases/bad' ]] && ! leftover"
sed -i 's/ReadableVersions = \[/ReadableVersions = [ ..Older, /' "$R/src/Zero.Kernel/Portability/PortableFiles.cs"
git -C "$R" commit -qam '読めない書き方'
refuse "build：読めるデータ形式の版を読めないと止まる" "データ形式の版を読めない" A= build bad --since none
git -C "$R" reset -q --hard HEAD~1
for bad in "build" "build r3" "build ../x --since none" "build -x --since none" "build r3 --since none --other" "check" "check ../r1" "check r1 r2" "sample x" "" "other"; do
  # shellcheck disable=SC2086 # 引数に分ける
  rel $bad
  check "使い方の誤りは 2：「$bad」" "[[ $rc == 2 ]]"
done

# --- check ---
git -C "$R" update-ref refs/remotes/origin/main HEAD
rel build r3 --since "$main_commit" --no-image
rel check r3
check "check：main にあるコミットの行には、試しの版の印が付かない" \
  "[[ $rc == 0 ]] && grep -qF '| r3（\`$(git -C "$R" rev-parse HEAD | cut -c1-12)\`） |' '$T/out'"
rel check r1
check "check：main にないコミットの行には、試しの版の印が付く（次の --since に使わないため）" \
  "[[ $rc == 0 ]] && grep -qF '| r1（\`${first:0:12}\`。main にない試しの版） |' '$T/out'"
check "check：見つからなかったときも、記録の行が出る" "[[ $rc == 0 ]] && grep -qE '^\| 20[0-9-]{8} \| r1（.*\| 2027-01-01 \| 見つけた \| 見つからなかった \| 見つからなかった \|' '$T/out'"
check "check：結果の全体（見本・イメージ・アプリ）が残る" "[[ \$(ls '$d'/checks/*/ | tr '\n' ' ') == 'app.json image.json sample.json ' ]]"
check "check：部品表を渡す回は通信なし" "[[ \$(grep -c 'sbom:/in' '$FAKE_LOG') == 3 ]] && ! grep 'sbom:/in' '$FAKE_LOG' | grep -qv -- '--network none'"
check "check：通信する回に渡すのは、脆弱性の情報の置き場だけ" "[[ \$(grep ' db update' '$FAKE_LOG' | grep -o -- ' -v [^ ]*') == ' -v $T/db:/db' ]]"
check "check：照らし合わせは3回とも、5日より古い情報を断る設定で動く" \
  "[[ \$(grep 'sbom:/in' '$FAKE_LOG' | grep -F -- ' -e GRYPE_DB_VALIDATE_AGE=true ' | grep -cF -- ' -e GRYPE_DB_MAX_ALLOWED_BUILT_AGE=120h ') == 3 ]]"
limited "check" 4
E=(FAKE_FOUND=1); rel check r1
check "check：見つかった件数を番号ごとに（部品で重さが違えば最も重いものに）数え、直した版の有無と、重さの分からないものも出す" "[[ $rc == 0 ]] && has '緊急 1（直した版あり 0）、高 1（直した版あり 1）、重さ不明 1（直した版あり 0）'"
check "check：直した版が出ている部品と版が出る" "has '  libc6  1  2  CVE-1  High' && has '  CVE-2  Critical  perl-modules'"

cannot() { # <名前> <出力にあるべき文> <環境変数>：止まり、「見つからなかった」の行を出さない
  E=("$3"); rel check r1
  check "check：$1" "[[ $rc == 1 ]] && has '$2' && ! grep -q '^| ' '$T/out'"
}
cannot "脆弱性の情報を取れないと止まる" "脆弱性の情報を取れない" FAKE_UPDATE_RC=1
cannot "照らし合わせが失敗すると止まる" "照らし合わせに失敗した" FAKE_SCAN_RC=1
cannot "情報が有効でないと止まる" "照らし合わせの結果を読めない" FAKE_DB_VALID=false
cannot "部品表から OS の種類を読めないと止まる" "OS の種類（Debian）を読めていない" FAKE_DISTRO=
cannot "イメージの Debian の大きい版が見本と違うと止まる（13.8 と 13 は同じとみなす）" "イメージの Debian の大きい版が見本と違う" FAKE_IMAGE_DEBIAN=14.1
for p in libssl3t64 Microsoft.AspNetCore.App.Runtime.linux-x64 Newtonsoft.Json lodash; do
  cannot "見本の $p を見つけられないと止まる" "見本の $p の" "FAKE_SAMPLE_MISS=$p"
  jq -e --arg p "$p" 'any(.components[]; .name == $p)' "$src/scripts/release-sample.cdx.json" >/dev/null || ng "見本に $p がない"
done
rel check r9
check "check：ないリリースは止まる" "[[ $rc == 1 ]] && has 'リリースがない'"
chmod u+w "$d/sbom-image.cdx.json"; echo ' ' >>"$d/sbom-image.cdx.json"
rel check r1
check "check：作った後に部品表が変わっていたら止まる" "[[ $rc == 1 ]] && has '作ったときのハッシュと違う'"
rel sample
check "sample：見本だけを確かめられる" "[[ $rc == 0 ]] && has '見本の脆弱性をすべて見つけた'"

echo
(( fails == 0 )) && echo "test-release: すべて通過" || { echo "test-release: 失敗 $fails 件"; exit 1; }
