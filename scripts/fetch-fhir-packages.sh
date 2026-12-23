#!/usr/bin/env bash
# 製品の検証の試験（#307、docs/specs/fhir-interchange.md 7.1、ADR-0040）が使う FHIR パッケージ（tgz）を、リポジトリの外に取得する。
# FHIR 本体・JP Core・JP の用語集のパッケージは、リポジトリにもコンテナにも入れない（JP Core の実装ガイドにライセンスの表記がなく、
# 用語集には第三者の著作権表示があるため。3.2）。試験の部品だけが読む。
# 置き場所：環境変数 ZERO_FHIR_PACKAGES（既定は ~/.cache/zero-fhir/packages）。
# 取得済みで SHA-256 が合えば取りに行かない。取得したファイルは SHA-256 を照合し、合わなければ消して失敗する。
# 値：FHIR 本体は実験 E1 が 2026-12-04 に取得したもの。JP Core と用語集は、提供元が 2026-12-19〜20 に同じ版番号・同じ URL のまま作り直したので、
# 2026-12-23 に取得したものに改めた。
#   JP Core：GitHub の 1.2.0 のリリース（jami-fhir-jp-wg/jp-core-v1x、2025-09-26）と比べ、検証の規則（必須・型・値セット）に違いがないことを確かめた。
#   用語集：比べられる別の公開元がなく、前の版との差分は見ていない。中身は定義の JSON だけで、版番号は同じ、定義の日付の最新は 2026-11-23。
# 合わなかった前の写しは、取り直したときに <名前>.old として残す（差し替えの中身を比べられるように）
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
  if [[ -f "$dest/$name" ]]; then mv "$dest/$name" "$dest/$name.old"; fi
  mv "$tmp" "$dest/$name"
  echo "取得: $name"
}

# 1つでも失敗したら、その終了コード（3 か 1）で止まる（set -e は、失敗したコマンドの終了コードで抜ける）
fetch hl7.fhir.r4.core-4.0.1.tgz \
  https://packages.fhir.org/hl7.fhir.r4.core/4.0.1 \
  ebd7731df7d36b5b7d39d5fb6c9d77b44bb7fe5742f1a2e87f164738c3289d44
fetch jp-core.r4-1.2.0-snap.tgz \
  https://jpfhir.jp/fhir/core/1.2.0/jp-core.r4-1.2.0-snap.tgz \
  a7a9488635be25dbbfc8171b4564aa68c710e52e0bdc2e0a497c16ad7d39b8d0
fetch jpfhir-terminology.r4-2.2611.0.tgz \
  https://jpfhir.jp/fhir/core/terminology/jpfhir-terminology.r4-2.2611.0.tgz \
  33b537d0090c0d203fc6d2eded2c9635f06108e2ebb3177f1a532082f6f8b0ad
