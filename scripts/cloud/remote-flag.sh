# shellcheck shell=bash
# クラウドのセッションの印（CLAUDE_CODE_REMOTE=true）を、scripts/verify.sh が消した後も、要るところにだけ渡す部品（#747）。
# verify.sh は、印で振る舞いを変えるフックの試験がクラウドでだけ落ちないよう、冒頭で印を消す（#680）。ところが、クラウドの環境に
# 合わせて飛ばす・渡す条件（IPv6 の試験・FHIR パッケージの試験を飛ばす、イメージのビルドにプロキシを渡す）も印を見るので、
# 消す前の印を覚えておき、その呼び出しにだけ付け直す。
# 使い方（verify.sh）：source してから remote_flag_save → unset CLAUDE_CODE_REMOTE。
#   with_remote_flag <コマンド…>  覚えた印を付けてコマンドを動かす（印がなかったら、付けずにそのまま動かす）
#   cloud_build_args              覚えた印がクラウドのものなら、docker build に足す引数を配列 CLOUD_BUILD_ARGS に入れる（ほかでは空）
# 試験：scripts/cloud/test-cloud-verify.sh

remote_flag_save() {
  ZERO_SAVED_REMOTE_FLAG="${CLAUDE_CODE_REMOTE:-}"
}

with_remote_flag() {
  if [[ -n "${ZERO_SAVED_REMOTE_FLAG:-}" ]]; then
    CLAUDE_CODE_REMOTE="$ZERO_SAVED_REMOTE_FLAG" "$@"
  else
    "$@"
  fi
}

# イメージのビルドに渡すプロキシの環境変数（#717）。deploy/compose.cloud.yaml の build.args と同じ一覧（試験で突き合わせる）。
ZERO_PROXY_VARS=(HTTP_PROXY HTTPS_PROXY NO_PROXY http_proxy https_proxy no_proxy)

# クラウドのセッションは外への通信をプロキシ経由で行い、ビルドの中のコンテナにはその設定が渡らない（apt-get が名前を引けない。#717）。
# ビルドの中の RUN をセッションと同じ網（--network host）で動かし、プロキシの環境変数を渡す。値はコマンドの引数に書かず、
# 名前だけを渡して環境から読ませる（プロキシの URL に資格情報が入っていても、プロセスの一覧に出さないため）。
# これらの名前は Docker が決めているビルドの引数で、Dockerfile に ARG がなければイメージの履歴に残らない。
cloud_build_args() {
  CLOUD_BUILD_ARGS=()
  [[ "${ZERO_SAVED_REMOTE_FLAG:-${CLAUDE_CODE_REMOTE:-}}" == true ]] || return 0
  CLOUD_BUILD_ARGS=(--network host)
  local v
  for v in "${ZERO_PROXY_VARS[@]}"; do
    if [[ -n "${!v:-}" ]]; then CLOUD_BUILD_ARGS+=(--build-arg "$v"); fi
  done
}
