#!/usr/bin/env bash
# クラウドのセッションで scripts/verify.sh が環境の理由で落ちないようにする仕組み（#747・#717）の試験。
#   - scripts/cloud/remote-flag.sh：verify.sh が消す前の印（CLAUDE_CODE_REMOTE）を覚え、渡すと決めた呼び出しにだけ付け直す。
#     印がなければ何も付けない。イメージのビルドの引数（host の網とプロキシの名前）は、クラウドのときだけ、値を書かずに足す
#   - verify.sh：印を付け直すのは、バックエンドの試験（dotnet test）と --full の dev-app.sh up だけで、フックの試験には付けない（#680 を守る）。
#     --full のコンテナのビルドに、クラウドのときだけの引数を渡す
#   - バックエンドの試験が呼ぶシェル（fetch-fhir-packages.sh・dev-app.sh code）は、印で振る舞いを変えない（印を渡してもフックの試験と
#     同じ問題が起きない）
#   - scripts/fetch-fhir-packages.sh：通信の理由で取れなければ終了コード3、SHA-256 が合わなければ1（試験の部品は、3 でクラウドのときだけ飛ばす）
# 使い方: scripts/cloud/test-cloud-verify.sh（bash・sha256sum が要る。外へは出ない）。CI（.github/workflows/ci.yml の ops-scripts）と verify.sh で動く。
set -uo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd -P)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

pass=0
fail=0
check() { if eval "$2"; then pass=$((pass + 1)); printf 'ok   %s\n' "$1"; else fail=$((fail + 1)); printf 'NG   %s\n' "$1"; fi; }

echo "== remote-flag.sh：覚えた印を、渡すと決めた呼び出しにだけ付ける"
probe="$work/probe"
printf '#!/usr/bin/env bash\nprintf "%%s" "${CLAUDE_CODE_REMOTE-unset}"\n' >"$probe"
chmod +x "$probe"
in_verify() { # $1 = 呼び出し元の印（空なら付けない）、残り = 消した後に流すコマンド。verify.sh と同じ順で読み込む
  local flag="$1"; shift
  (
    if [[ -n "$flag" ]]; then export CLAUDE_CODE_REMOTE="$flag"; else unset CLAUDE_CODE_REMOTE; fi
    # shellcheck source=scripts/cloud/remote-flag.sh
    source "$root/scripts/cloud/remote-flag.sh"
    remote_flag_save
    unset CLAUDE_CODE_REMOTE
    "$@"
  )
}
check "クラウド（印 true）：with_remote_flag の中では印が true に戻る" '[[ "$(in_verify true with_remote_flag "$probe")" == true ]]'
check "クラウド（印 true）：with_remote_flag を付けない呼び出し（フックの試験など）には印が渡らない" '[[ "$(in_verify true "$probe")" == unset ]]'
check "印なし（CI・仮想マシン）：with_remote_flag を付けても印は付かない（空の印も作らない）" '[[ "$(in_verify "" with_remote_flag "$probe")" == unset ]]'
check "with_remote_flag は、コマンドの終了コードをそのまま返す" 'in_verify true with_remote_flag false; [[ $? -eq 1 ]]'

show_args() { cloud_build_args; if [[ ${#CLOUD_BUILD_ARGS[@]} -gt 0 ]]; then printf '%s|' "${CLOUD_BUILD_ARGS[@]}"; fi; }
# 確かめに関わるプロキシの変数。試験を流す環境（クラウドのセッションには HTTPS_PROXY・no_proxy などがある）に左右されないよう、
# 下の試験は、これらをすべて消してから、試験ごとに決めた値だけを置いて流す（#759）。
TEST_PROXY_VARS=(HTTP_PROXY HTTPS_PROXY NO_PROXY http_proxy https_proxy no_proxy)
with_proxies() { # 引数 = NAME=VALUE…（なくてもよい）、-- の後 = 流すコマンド
  (
    unset "${TEST_PROXY_VARS[@]}"
    while [[ "$1" != -- ]]; do export "${1?}"; shift; done
    shift
    "$@"
  )
}
check "試験で決めるプロキシの変数は、remote-flag.sh がビルドに渡す一覧と同じ（増えたら、ここも増やす）" \
  '[[ "$(source "$root/scripts/cloud/remote-flag.sh"; printf "%s|" "${ZERO_PROXY_VARS[@]}")" == "$(printf "%s|" "${TEST_PROXY_VARS[@]}")" ]]'
check "クラウド：ビルドの引数は host の網と、値のあるプロキシの名前だけ（値は書かない）" \
  '[[ "$(with_proxies HTTP_PROXY=http://u:secret@proxy.invalid:1 https_proxy=http://u:secret@proxy.invalid:1 NO_PROXY= -- in_verify true show_args)" == "--network|host|--build-arg|HTTP_PROXY|--build-arg|https_proxy|" ]]'
check "クラウド：プロキシの変数が1つもなければ、ビルドの引数は host の網だけ" \
  '[[ "$(with_proxies -- in_verify true show_args)" == "--network|host|" ]]'
check "クラウド：プロキシの変数が6つともあれば、6つの名前をすべて渡す" \
  '[[ "$(with_proxies HTTP_PROXY=a HTTPS_PROXY=b NO_PROXY=c http_proxy=d https_proxy=e no_proxy=f -- in_verify true show_args)" == "--network|host|--build-arg|HTTP_PROXY|--build-arg|HTTPS_PROXY|--build-arg|NO_PROXY|--build-arg|http_proxy|--build-arg|https_proxy|--build-arg|no_proxy|" ]]'
check "クラウド：ビルドの引数に、プロキシの値（資格情報）を書かない" \
  '! with_proxies HTTP_PROXY=http://u:secret@proxy.invalid:1 HTTPS_PROXY=http://u:secret@proxy.invalid:1 -- in_verify true show_args | grep -q secret'
check "印なし：環境にプロキシがあっても、ビルドの引数は空（仮想マシン・CI の docker build は変わらない）" \
  '[[ -z "$(with_proxies HTTP_PROXY=http://proxy.invalid:1 -- in_verify "" show_args)" ]]'
check "印が true でない値なら、ビルドの引数は空" '[[ -z "$(with_proxies HTTP_PROXY=http://proxy.invalid:1 -- in_verify 1 show_args)" ]]'

echo "== verify.sh：印を付け直すのはバックエンドの試験と dev-app.sh up だけ"
V="$root/scripts/verify.sh"
save_line="$(grep -n '^remote_flag_save$' "$V" | cut -d: -f1)"
unset_line="$(grep -n '^unset CLAUDE_CODE_REMOTE$' "$V" | cut -d: -f1)"
check "印を覚えてから消す（消す行は今までどおりある。#680）" '[[ -n "$save_line" && -n "$unset_line" && "$save_line" -lt "$unset_line" ]]'
check "印を付け直す呼び出しは、dotnet test の2つ（受入ブランチで Pending を外す形と、ふつうの形）と scripts/dev-app.sh up の3つだけ" \
  '[[ "$(grep -E "^ *with_remote_flag " "$V" | sed -E "s/^ *with_remote_flag //; s/ 9>&-$//" | tr "\n" "|")" == "dotnet test --no-build -c Release \"\${verify_filter[@]}\" --filter-not-trait \"Status=Pending\"|dotnet test --no-build -c Release \"\${verify_filter[@]}\"|scripts/dev-app.sh up|" ]]'
check "印を付け直す呼び出しが、ほかの書き方（変数の前置きや export）で紛れ込んでいない" \
  '! grep -nE "CLAUDE_CODE_REMOTE=|export CLAUDE_CODE_REMOTE|ZERO_SAVED_REMOTE_FLAG" "$V"'
check "--full のコンテナのビルドは、クラウドのときだけの引数を付けて動かす" \
  'grep -qx "  docker build \"\${CLOUD_BUILD_ARGS\[@\]}\" -f deploy/Dockerfile -t zero:verify . 9>&-" "$V" && grep -qE "^ *cloud_build_args( |$)" "$V"'

echo "== バックエンドの試験が呼ぶシェルは、印で振る舞いを変えない"
called="$(grep -rhoE 'Path\.Combine\(RepositoryRoot\(\), "scripts", "[a-z-]+\.sh"' "$root/tests" --include='*.cs' | sed -E 's/.*"([a-z-]+\.sh)"$/\1/' | sort -u | tr '\n' ' ')"
check "バックエンドの試験が呼ぶシェルは fetch-fhir-packages.sh と dev-app.sh だけ（増えたら、ここで印の影響を確かめ直す）" '[[ "$called" == "dev-app.sh fetch-fhir-packages.sh " ]]'
check "バックエンドの試験は、フック（.claude/hooks/）を呼ばない" '! grep -rqE "\.claude/hooks|\"\.claude\", \"hooks\"" "$root/tests" --include="*.cs"'
check "fetch-fhir-packages.sh は印を読まない（説明の行のほか）" '! grep -vE "^ *#" "$root/scripts/fetch-fhir-packages.sh" | grep -q CLAUDE_CODE_REMOTE'
check "dev-app.sh の印で変わるのは compose の重ね合わせだけで、試験が呼ぶ code はそれを使わない" \
  '[[ "$(grep -vE "^ *#" "$root/scripts/dev-app.sh" | grep -c CLAUDE_CODE_REMOTE)" == 2 ]] && ! sed -n "/^  code)/,/;;/p" "$root/scripts/dev-app.sh" | grep -qE "compose|docker"'

echo "== fetch-fhir-packages.sh：通信の理由は終了コード3、SHA-256 の不一致は1"
mkdir -p "$work/bin"
# 偽の curl：FAKE_CURL=fail なら接続の失敗（終了コード7）、それ以外は --output に違う中身を書いて成功
cat >"$work/bin/curl" <<'EOF'
#!/usr/bin/env bash
out=""
while [[ $# -gt 0 ]]; do
  if [[ "$1" == --output ]]; then out="$2"; shift; fi
  shift
done
printf 'curl\n' >>"$FAKE_CURL_LOG"
if [[ "${FAKE_CURL:-}" == fail ]]; then echo "curl: (7) Failed to connect" >&2; exit 7; fi
printf 'not the real package\n' >"$out"
EOF
chmod +x "$work/bin/curl"
fetch_rc() { # $1 = 偽の curl の振る舞い、$2 = 置き場所
  : >"$work/curl.log"
  PATH="$work/bin:$PATH" FAKE_CURL="$1" FAKE_CURL_LOG="$work/curl.log" ZERO_FHIR_PACKAGES="$2" \
    bash "$root/scripts/fetch-fhir-packages.sh" >"$work/fetch.out" 2>&1
  echo $?
}
rc="$(fetch_rc fail "$work/p1")"
check "通信の理由で取れなければ、終了コード3で止まる" '[[ "$rc" == 3 ]] && grep -q "通信の理由" "$work/fetch.out"'
check "通信の理由で止まったら、書きかけのファイルを残さない" '[[ -z "$(ls -A "$work/p1")" ]]'
rc="$(fetch_rc ok "$work/p2")"
check "SHA-256 が合わなければ、終了コード1で止まる（クラウドでも飛ばさない側）" '[[ "$rc" == 1 ]] && grep -q "SHA-256 が合いません" "$work/fetch.out"'
check "SHA-256 が合わないファイルは置かない" '[[ -z "$(ls -A "$work/p2")" ]]'
mkdir -p "$work/p3" && printf 'stale\n' >"$work/p3/hl7.fhir.r4.core-4.0.1.tgz"
rc="$(fetch_rc fail "$work/p3")"
check "置いてあるファイルの SHA-256 が合わなければ取り直しに行き、取れなければ終了コード3" '[[ "$rc" == 3 && -s "$work/curl.log" ]]'
check "試験の部品（FhirPackages.cs）の「通信の理由」の終了コードが、手順の終了コードと同じ3" \
  'grep -qE "NetworkFailureExitCode = 3;" "$root/tests/Zero.Api.Tests/FhirApi/Interchange/FhirPackages.cs" && grep -qE "^ *return 3$" "$root/scripts/fetch-fhir-packages.sh"'
check "試験の部品が飛ばすのは、終了コード3で、しかも印が true のときだけ" \
  'grep -qF "process.ExitCode == NetworkFailureExitCode && Environment.GetEnvironmentVariable(\"CLAUDE_CODE_REMOTE\") == \"true\"" "$root/tests/Zero.Api.Tests/FhirApi/Interchange/FhirPackages.cs"'

printf '\n結果：通過 %d、失敗 %d\n' "$pass" "$fail"
[[ "$fail" -eq 0 ]]
