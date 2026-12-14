#!/usr/bin/env bash
# 製品の検証の試験（#307、docs/specs/fhir-interchange.md 7.1、ADR-0040）が使う FHIR パッケージ（tgz）を、リポジトリの外に取得する。
# FHIR 本体・JP Core・JP の用語集のパッケージは、リポジトリにもコンテナにも入れない（JP Core の実装ガイドにライセンスの表記がなく、
# 用語集には第三者の著作権表示があるため。3.2）。試験の部品だけが読む。
# 置き場所：環境変数 ZERO_FHIR_PACKAGES（既定は ~/.cache/zero-fhir/packages）。
# 取得済みで SHA-256 が合えば取りに行かない。取得したファイルは SHA-256 を照合し、合わなければ消して失敗する（値は実験 E1 が 2026-12-04 に取得した版のもの）。
# 試験の部品（tests/Zero.Api.Tests/FhirApi/Interchange/FhirPackages.cs）が、パッケージがない・合わないときにこの手順を呼ぶ。
# 取得できなければ、検証の試験は飛ばさずに失敗する（飛ばすと関門が黙って弱くなるため）。
# 例外はクラウドのセッション（CLAUDE_CODE_REMOTE=true）で、通信の理由で取れなかったときだけ（#747）。試験の部品がそれを見分けられるよう、
# 終了コードを分ける：0 = 用意できた、3 = 通信の理由で取れなかった（curl が失敗。宛先が許されていない・接続が切れた・時間切れ・
# HTTP の誤り）、それ以外 = SHA-256 が合わないなど（どこでも失敗にする）。この手順そのものは、クラウドかどうかで振る舞いを変えない。
# 外へ出られない環境では、この手順を外へ出られる所で実行し、できたファイルを置き場所に写す（docs/process/host-setup.md の「FHIR パッケージ」）。
set -euo pipefail

dest="${ZERO_FHIR_PACKAGES:-$HOME/.cache/zero-fhir/packages}"
mkdir -p "$dest"

fetch() {
  local name="$1" url="$2" sha="$3" tmp
  if [[ -f "$dest/$name" ]] && echo "$sha  $dest/$name" | sha256sum --check --status; then
    echo "取得済み: $name"
    return 0
  fi
  tmp="$(mktemp "$dest/.$name.XXXXXX")"
  if ! curl --fail --silent --show-error --location --proto '=https' --proto-redir '=https' --tlsv1.2 \
      --connect-timeout 20 --max-time 300 --retry 2 --output "$tmp" "$url"; then
    rm -f "$tmp"
    echo "取得できません: $name（$url。通信の理由）" >&2
    return 3
  fi
  if ! echo "$sha  $tmp" | sha256sum --check --status; then
    rm -f "$tmp"
    echo "SHA-256 が合いません: $name（提供元で版が差し替えられた可能性。docs/research/e1-fhir-jpcore-roundtrip.md の版と照らしてから値を直す）" >&2
    return 1
  fi
  mv "$tmp" "$dest/$name"
  echo "取得: $name"
}

# 1つでも失敗したら、その終了コード（3 か 1）で止まる（set -e は、失敗したコマンドの終了コードで抜ける）
fetch hl7.fhir.r4.core-4.0.1.tgz \
  https://packages.fhir.org/hl7.fhir.r4.core/4.0.1 \
  ebd7731df7d36b5b7d39d5fb6c9d77b44bb7fe5742f1a2e87f164738c3289d44
fetch jp-core.r4-1.2.0-snap.tgz \
  https://jpfhir.jp/fhir/core/1.2.0/jp-core.r4-1.2.0-snap.tgz \
  25e0384c1665ab00134fee8751baa7ec92f56a644aac0685a6d9dd8caafc5c12
fetch jpfhir-terminology.r4-2.2611.0.tgz \
  https://jpfhir.jp/fhir/core/terminology/jpfhir-terminology.r4-2.2611.0.tgz \
  2834698c83c9115446428a1d2592f87461ed48bf80b89f8133378e3840cc3095
