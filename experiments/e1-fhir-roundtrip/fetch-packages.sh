#!/usr/bin/env bash
# 実験 E1（#248）が使う FHIR パッケージ（tgz）を、リポジトリの外に取得する。
# JP Core と用語集のパッケージはリポジトリに入れない（#248 の受入条件。用語集には第三者の著作権表示がある）。
# 置き場所：環境変数 ZERO_E1_PACKAGES（既定は ~/.cache/zero-e1/packages）。
# 取得したファイルは SHA-256 を照合し、合わなければ消して失敗する（2026-12-04 に取得した版の値）。
set -euo pipefail

dest="${ZERO_E1_PACKAGES:-$HOME/.cache/zero-e1/packages}"
mkdir -p "$dest"

fetch() {
  local name="$1" url="$2" sha="$3" tmp
  if [[ -f "$dest/$name" ]] && echo "$sha  $dest/$name" | sha256sum --check --status; then
    echo "取得済み: $name"
    return 0
  fi
  tmp="$(mktemp "$dest/.$name.XXXXXX")"
  curl --fail --silent --show-error --location --proto '=https' --tlsv1.2 --output "$tmp" "$url"
  if ! echo "$sha  $tmp" | sha256sum --check --status; then
    rm -f "$tmp"
    echo "SHA-256 が合いません: $name（提供元で版が差し替えられた可能性。報告の版と照らしてから値を直す）" >&2
    return 1
  fi
  mv "$tmp" "$dest/$name"
  echo "取得: $name"
}

fetch hl7.fhir.r4.core-4.0.1.tgz \
  https://packages.fhir.org/hl7.fhir.r4.core/4.0.1 \
  ebd7731df7d36b5b7d39d5fb6c9d77b44bb7fe5742f1a2e87f164738c3289d44
fetch jp-core.r4-1.2.0-snap.tgz \
  https://jpfhir.jp/fhir/core/1.2.0/jp-core.r4-1.2.0-snap.tgz \
  25e0384c1665ab00134fee8751baa7ec92f56a644aac0685a6d9dd8caafc5c12
fetch jpfhir-terminology.r4-2.2611.0.tgz \
  https://jpfhir.jp/fhir/core/terminology/jpfhir-terminology.r4-2.2611.0.tgz \
  2834698c83c9115446428a1d2592f87461ed48bf80b89f8133378e3840cc3095

# 参考の検証（JP-CLINS 1.13.0 の JP_Patient_eCS）に使うパッケージ。--clins を付けたときだけ取得する。
# JP-CLINS は JP Core 1.2.0 でなく 1.1.2-clins に依存する（正規URLが同じなので、検証器は別に作る）。
if [[ "${1:-}" == "--clins" ]]; then
  fetch jp-core.r4-1.1.2-clins-snap.tgz \
    https://jpfhir.jp/fhir/core/1.1.2-clins/jp-core.r4-1.1.2-clins-snap.tgz \
    f6d2359184d229b03c8ae8896be73f7c2dfa18ace5602f887634e3759cd804dd
  fetch jp-eCSCLINS.r4-1.13.0-snap.tgz \
    https://jpfhir.jp/fhir/clins/pkghistory/jp-eCSCLINS.r4-1.13.0-snap.tgz \
    9d8d75a55a94be8ee8ba2bc136353ff8a0db3c60d4fdab8c9f858dc887382b84
fi
