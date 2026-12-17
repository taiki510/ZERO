#!/usr/bin/env bash
# dotnet にパスが通っていないセッションで、1回の単純なコマンドで dotnet を動かす（#881）。
# 使い方: scripts/dotnet.sh <dotnet の引数…>（例: scripts/dotnet.sh build -c Release）
# 重い区間（全体のビルド・試験）は枠を通す: bash scripts/heavy-slot.sh run <説明> -- scripts/dotnet.sh test --no-build -c Release
# 「export PATH=… && dotnet …」のように && でつなぐと、権限の判定で止まることがあるため、この1つのコマンドにしてある。
set -euo pipefail
if ! command -v dotnet >/dev/null 2>&1 && [[ -x "$HOME/.dotnet/dotnet" ]]; then
  export PATH="$HOME/.dotnet:$PATH"
fi
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
exec dotnet "$@"
