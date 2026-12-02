#!/usr/bin/env bash
# Windows 端末上の Linux 仮想マシン（Ubuntu Server 24.04）に、開発とエージェントの実行に要る道具を入れる（ADR-0010、docs/process/host-setup.md）。
# 入れるもの：Docker Engine、GitHub CLI、.NET 10 SDK、Node.js 26、画面の確かめ用のブラウザ（コンテナのイメージ）、Claude Code。時刻帯を日本時間にする。
# 何度実行してもよい（入っているものは飛ばす）。
#
# 使い方：エージェントを動かすユーザー（zero）で実行する。途中で sudo のパスワードを聞かれる。
#   ~/ZERO/scripts/host/setup-dev.sh
set -euo pipefail

script_dir="$(cd "$(dirname "$0")" && pwd)"
repo_dir="$(cd "$script_dir/../.." && pwd)"
step() { printf '\n== %s ==\n' "$1"; }

if [[ "$(id -u)" == "0" ]]; then
  echo "root ではなく、エージェントを動かすユーザー（zero）で実行してください。" >&2
  exit 1
fi
. /etc/os-release
if [[ "${ID:-}" != "ubuntu" || "${VERSION_ID:-}" != "24.04" ]]; then
  echo "注意：Ubuntu 24.04 を前提にしたスクリプトです（今の環境：${PRETTY_NAME:-不明}）。" >&2
fi
arch="$(dpkg --print-architecture)"
case "$arch" in
  amd64) node_arch=x64 ;;
  arm64) node_arch=arm64 ;;
  *) echo "対応していないCPUアーキテクチャです：$arch" >&2; exit 1 ;;
esac

step "基本の道具"
sudo apt-get update -q
sudo apt-get install -y -q --no-install-recommends \
  ca-certificates curl gnupg git jq unzip xz-utils util-linux \
  libicu74 libssl3t64 zlib1g libgcc-s1 libstdc++6 libatomic1
sudo install -m 0755 -d /etc/apt/keyrings

step "Docker Engine（Docker の公式リポジトリから）"
if ! command -v docker >/dev/null 2>&1; then
  sudo curl -fsSL https://download.docker.com/linux/ubuntu/gpg -o /etc/apt/keyrings/docker.asc
  sudo chmod a+r /etc/apt/keyrings/docker.asc
  echo "deb [arch=${arch} signed-by=/etc/apt/keyrings/docker.asc] https://download.docker.com/linux/ubuntu ${VERSION_CODENAME} stable" \
    | sudo tee /etc/apt/sources.list.d/docker.list >/dev/null
  sudo apt-get update -q
  sudo apt-get install -y -q docker-ce docker-ce-cli containerd.io docker-buildx-plugin docker-compose-plugin
else
  echo "入っています：$(docker --version)"
fi
sudo usermod -aG docker "$USER"

step "GitHub CLI（GitHub の公式リポジトリから）"
if [[ ! -f /etc/apt/sources.list.d/github-cli.list ]]; then
  curl -fsSL https://cli.github.com/packages/githubcli-archive-keyring.gpg \
    | sudo tee /etc/apt/keyrings/githubcli-archive-keyring.gpg >/dev/null
  sudo chmod go+r /etc/apt/keyrings/githubcli-archive-keyring.gpg
  echo "deb [arch=${arch} signed-by=/etc/apt/keyrings/githubcli-archive-keyring.gpg] https://cli.github.com/packages stable main" \
    | sudo tee /etc/apt/sources.list.d/github-cli.list >/dev/null
  sudo apt-get update -q
fi
sudo apt-get install -y -q gh

step ".NET 10 SDK（Microsoft の公式スクリプトで ~/.dotnet に）"
if [[ ! -x "$HOME/.dotnet/dotnet" ]] || ! "$HOME/.dotnet/dotnet" --list-sdks | grep -q '^10\.'; then
  tmp="$(mktemp -d)"
  curl -fsSL https://dot.net/v1/dotnet-install.sh -o "$tmp/dotnet-install.sh"
  bash "$tmp/dotnet-install.sh" --channel 10.0 --install-dir "$HOME/.dotnet"
  rm -rf "$tmp"
else
  echo "入っています：$("$HOME/.dotnet/dotnet" --list-sdks | grep '^10\.' | tail -1)"
fi

step "Node.js 26（公式の配布物を、ハッシュを確かめて /usr/local/lib/nodejs に）"
node_major="$(tr -d '[:space:]' < "$repo_dir/web/.node-version" 2>/dev/null || echo 26)"
if ! command -v node >/dev/null 2>&1 || [[ "$(node -p 'process.versions.node.split(".")[0]')" != "$node_major" ]]; then
  tmp="$(mktemp -d)"
  base="https://nodejs.org/dist/latest-v${node_major}.x"
  curl -fsSL "$base/SHASUMS256.txt" -o "$tmp/SHASUMS256.txt"
  file="$(grep -oE "node-v${node_major}\.[0-9.]+-linux-${node_arch}\.tar\.xz" "$tmp/SHASUMS256.txt" | head -1)"
  curl -fsSL "$base/$file" -o "$tmp/$file"
  (cd "$tmp" && grep " ${file}\$" SHASUMS256.txt | sha256sum -c -)
  sudo mkdir -p /usr/local/lib/nodejs
  sudo tar -xJf "$tmp/$file" -C /usr/local/lib/nodejs
  dir="/usr/local/lib/nodejs/${file%.tar.xz}"
  for bin in node npm npx; do sudo ln -sf "$dir/bin/$bin" "/usr/local/bin/$bin"; done
  rm -rf "$tmp"
fi
# node が動かないとき（共有ライブラリの不足など）に、ここで止める。echo の引数の中のコマンドの失敗では set -e が効かないため、いったん変数に入れる。
node_version="$(node --version)"
echo "Node.js：${node_version}"

step "画面の確かめ用のブラウザ（Playwright の公式イメージ。#165。sudo は要らない）"
# Chromium と、それが要る共有ライブラリ・日本語のフォントはイメージに入っているので、仮想マシンには何も入れない。
# 参照（タグとダイジェスト）は deploy/compose.yaml の browser のものをそのまま使う。docker グループに入る前（初回）は飛ばす。
browser_image="$(sed -n 's#^[[:space:]]*image:[[:space:]]*\(mcr\.microsoft\.com/playwright:[^[:space:]]*@sha256:[0-9a-f]\{64\}\)[[:space:]]*$#\1#p' "$repo_dir/deploy/compose.yaml" | head -1)"
if [[ -z "$browser_image" ]]; then
  echo "deploy/compose.yaml にブラウザのイメージがありません（飛ばします）"
elif docker info >/dev/null 2>&1; then
  docker pull -q "$browser_image"
else
  echo "docker をまだ使えません。ログインし直した後に、もう一度このスクリプトを実行すると取ってきます（初回の scripts/dev-app.sh browse・e2e でも取ってきます）"
fi

step "Claude Code（公式のインストーラーで）"
if ! command -v claude >/dev/null 2>&1 && [[ ! -x "$HOME/.local/bin/claude" ]]; then
  curl -fsSL https://claude.ai/install.sh | bash
else
  echo "入っています"
fi

step "シェルの設定（.NET と Claude Code のパス）"
marker="# ZERO: dev tools (scripts/host/setup-dev.sh)"
if ! grep -qF "$marker" "$HOME/.profile" 2>/dev/null; then
  cat >>"$HOME/.profile" <<'EOF'

# ZERO: dev tools (scripts/host/setup-dev.sh)
export DOTNET_ROOT="$HOME/.dotnet"
export PATH="$HOME/.local/bin:$DOTNET_ROOT:$DOTNET_ROOT/tools:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
EOF
fi

step "時刻帯（記録やログの時刻を日本時間で出すため）"
sudo timedatectl set-timezone Asia/Tokyo

step "リポジトリの git の設定（このリポジトリだけに設定）"
if [[ -d "$repo_dir/.git" ]]; then
  git -C "$repo_dir" config user.name taiki510
  git -C "$repo_dir" config user.email 330773551+taiki510@users.noreply.github.com
  if gh auth status >/dev/null 2>&1; then gh auth setup-git; fi
fi

step "状態と設定の置き場"
mkdir -p "$HOME/.local/state/zero" "$HOME/.config/zero"
chmod 700 "$HOME/.config/zero"
chmod 750 "$HOME"

printf '\nsetup-dev: 完了。docker グループを有効にするため、一度ログアウトしてログインし直してください。\n'
