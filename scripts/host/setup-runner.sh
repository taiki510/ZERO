#!/usr/bin/env bash
# GitHub Actions のセルフホストランナーを、専用ユーザー ghrunner の systemd サービスとして登録する（ADR-0010）。
# 何度実行してもよい（登録済みの台は飛ばす）。
#
# 使い方：~/ZERO/scripts/host/setup-runner.sh [台数（既定 3）]
# 前提：
#   - setup-dev.sh を実行し、Windows 側で wsl --shutdown して開き直し、systemd が動いていること
#   - gh に、リポジトリの管理権限を持つオーナー本人のアカウントでログインしていること
#     （ランナーの登録用の一時トークンを取り、リポジトリ変数を設定するため。エージェント用のトークンでは権限が足りない）
set -euo pipefail

repo="taiki510/ZERO"
count="${1:-3}"
label="zero"
base="/opt/actions-runner"
runs_on='["self-hosted","linux","x64","zero"]'

if [[ "$(ps -p 1 -o comm=)" != "systemd" ]]; then
  echo "systemd が動いていません。setup-dev.sh の後に、Windows 側で wsl --shutdown して開き直してください。" >&2
  exit 1
fi
for cmd in docker gh jq curl sha256sum; do
  command -v "$cmd" >/dev/null 2>&1 || { echo "$cmd がありません。先に setup-dev.sh を実行してください。" >&2; exit 1; }
done
gh auth status >/dev/null 2>&1 || { echo "gh にログインしていません（gh auth login）。" >&2; exit 1; }

echo "== 専用ユーザー ghrunner =="
if ! id ghrunner >/dev/null 2>&1; then
  sudo useradd --system --create-home --home-dir /var/lib/ghrunner --shell /bin/bash ghrunner
fi
sudo usermod -aG docker ghrunner
# エージェントのユーザーのホーム（トークンなどがある）を、ランナーのジョブから読めないようにする
chmod 750 "$HOME"

echo "== ランナー本体の取得と検証 =="
release="$(gh api repos/actions/runner/releases/latest)"
version="$(jq -r .tag_name <<<"$release" | sed 's/^v//')"
sha="$(jq -r .body <<<"$release" | grep -oE '<!-- BEGIN SHA linux-x64 -->[0-9a-f]{64}<!-- END SHA linux-x64 -->' | grep -oE '[0-9a-f]{64}' || true)"
if [[ -z "$sha" ]]; then
  echo "ランナーの配布物のハッシュを、公開ページから読み取れませんでした。中断します。" >&2
  exit 1
fi
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
curl -fsSL -o "$tmp/runner.tar.gz" \
  "https://github.com/actions/runner/releases/download/v${version}/actions-runner-linux-x64-${version}.tar.gz"
echo "${sha}  $tmp/runner.tar.gz" | sha256sum -c -

deps_installed=false
for i in $(seq 1 "$count"); do
  dir="$base/$i"
  echo "== ランナー ${i}（${dir}） =="
  if sudo test -f "$dir/.runner"; then
    echo "登録済みなので飛ばします。"
    continue
  fi
  sudo mkdir -p "$dir"
  sudo tar -xzf "$tmp/runner.tar.gz" -C "$dir"
  sudo chown -R ghrunner:ghrunner "$dir"
  if [[ "$deps_installed" == false ]]; then
    sudo "$dir/bin/installdependencies.sh"
    deps_installed=true
  fi
  token="$(gh api -X POST "repos/${repo}/actions/runners/registration-token" --jq .token)"
  sudo -u ghrunner -H bash -c 'cd "$1" && ./config.sh --unattended --url "https://github.com/$2" --token "$3" --name "$4" --labels "$5" --work _work --replace' \
    _ "$dir" "$repo" "$token" "$(hostname)-${i}" "$label"
  (cd "$dir" && sudo ./svc.sh install ghrunner && sudo ./svc.sh start)
done

echo "== 登録されたランナー =="
gh api "repos/${repo}/actions/runners" --jq '.runners[] | "\(.name)  \(.status)  \([.labels[].name] | join(","))"'

current="$(gh variable get CI_RUNS_ON --repo "$repo" 2>/dev/null || true)"
if [[ "$current" == "$runs_on" ]]; then
  echo "CIの実行先は、すでにこの端末です（CI_RUNS_ON=${runs_on}）。"
else
  read -r -p "CIの実行先をこの端末に切り替えますか（リポジトリ変数 CI_RUNS_ON を設定する）[y/N] " answer
  if [[ "$answer" == [yY] ]]; then
    gh variable set CI_RUNS_ON --repo "$repo" --body "$runs_on"
    echo "切り替えました。戻すときは：gh variable delete CI_RUNS_ON --repo ${repo}"
  fi
fi
