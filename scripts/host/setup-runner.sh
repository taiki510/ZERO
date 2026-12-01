#!/usr/bin/env bash
# GitHub Actions のセルフホストランナーを、専用ユーザー ghrunner の systemd サービスとして登録する（ADR-0010）。
# 何度実行してもよい（登録済みの台は飛ばす）。
#
# 使い方：~/ZERO/scripts/host/setup-runner.sh [台数（既定 3）]
#   途中で、ランナーの登録用トークンを聞かれる。GitHub のリポジトリの
#   Settings → Actions → Runners → New self-hosted runner の画面で、Configure の欄に出る
#   `--token` の後ろの文字列を貼り付ける（1時間だけ有効。全台の登録に同じものを使える）。
# 前提：setup-dev.sh を実行し、ログインし直していること。
#
# CIの実行先の切り替え（リポジトリ変数 CI_RUNS_ON）は、このスクリプトでは行わない。
# 仮想マシンにオーナー本人のGitHubのログインを置かないため（手順書の手順12）。
set -euo pipefail

repo="taiki510/ZERO"
count="${1:-3}"
label="zero"
base="/opt/actions-runner"

for cmd in docker jq curl sha256sum systemctl; do
  command -v "$cmd" >/dev/null 2>&1 || { echo "$cmd がありません。先に setup-dev.sh を実行してください。" >&2; exit 1; }
done

echo "== 専用ユーザー ghrunner =="
if ! id ghrunner >/dev/null 2>&1; then
  sudo useradd --system --create-home --home-dir /var/lib/ghrunner --shell /bin/bash ghrunner
fi
sudo usermod -aG docker ghrunner
# エージェントのユーザーのホーム（トークンなどがある）を、ランナーのジョブから直接は読めないようにする。
# docker グループは root と同じ権限なので、これは境界ではなく取り違えを防ぐための区切り（境界は仮想マシン。ADR-0010）。
chmod 750 "$HOME"

echo "== ランナー本体の取得と検証 =="
release="$(curl -fsSL https://api.github.com/repos/actions/runner/releases/latest)"
version="$(jq -r .tag_name <<<"$release" | sed 's/^v//')"
sha="$(jq -r .body <<<"$release" | grep -oE '<!-- BEGIN SHA linux-x64 -->[0-9a-f]{64}<!-- END SHA linux-x64 -->' | grep -oE '[0-9a-f]{64}' || true)"
if [[ -z "$version" || -z "$sha" ]]; then
  echo "ランナーの版か配布物のハッシュを、公開ページから読み取れませんでした。中断します。" >&2
  exit 1
fi
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
curl -fsSL -o "$tmp/runner.tar.gz" \
  "https://github.com/actions/runner/releases/download/v${version}/actions-runner-linux-x64-${version}.tar.gz"
echo "${sha}  $tmp/runner.tar.gz" | sha256sum -c -

token=""
deps_installed=false
for i in $(seq 1 "$count"); do
  dir="$base/$i"
  echo "== ランナー ${i}（${dir}） =="
  if sudo test -f "$dir/.runner"; then
    echo "登録済みなので飛ばします。"
    continue
  fi
  if [[ -z "$token" ]]; then
    read -rsp "ランナーの登録用トークン（画面には出ません）: " token
    echo
  fi
  sudo mkdir -p "$dir"
  sudo tar -xzf "$tmp/runner.tar.gz" -C "$dir"
  sudo chown -R ghrunner:ghrunner "$dir"
  if [[ "$deps_installed" == false ]]; then
    sudo "$dir/bin/installdependencies.sh"
    deps_installed=true
  fi
  # トークンはコマンドの引数ではなく、環境変数 ACTIONS_RUNNER_INPUT_TOKEN で渡す（プロセスの一覧や sudo のログに出さないため）。
  # ランナーは ACTIONS_RUNNER_INPUT_<名前> を --<名前> として読み、トークンは秘密の値として扱う（actions/runner の CommandSettings.cs）。
  # read は改行に出会わないと失敗するので、printf で改行を付けて渡す。
  if ! printf '%s\n' "$token" | sudo -u ghrunner -H bash -c '
    IFS= read -r ACTIONS_RUNNER_INPUT_TOKEN || exit 1
    export ACTIONS_RUNNER_INPUT_TOKEN
    cd "$1" && ./config.sh --unattended --url "https://github.com/$2" --name "$3" --labels "$4" --work _work --replace
  ' _ "$dir" "$repo" "$(hostname)-${i}" "$label"; then
    echo "ランナー ${i} の登録に失敗しました。登録用トークンの期限（1時間）が切れていないか確かめ、もう一度実行してください。" >&2
    exit 1
  fi
  (cd "$dir" && sudo ./svc.sh install ghrunner && sudo ./svc.sh start)
done
unset token

echo "== ランナーのサービスの状態 =="
systemctl list-units --type=service --no-pager 'actions.runner.*' || true

cat <<EOF

ランナーの登録が済みました。GitHub の Settings → Actions → Runners で、${count}台が Idle（待機中）になっているか確かめてください。
CIの実行先をこの仮想マシンに切り替えるのは、手順書の手順12です（オーナーのアカウントで行う）。
EOF
