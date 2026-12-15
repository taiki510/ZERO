#!/usr/bin/env bash
# レビュー済みの設定・役割・手順書を専用実行 VM の管理者所有プロファイルに置く。
set -euo pipefail
if (( EUID != 0 || $# != 3 )); then
  echo "使い方: sudo $0 <レビュー済み作業コピー> <専用ユーザー> <共有一時ディレクトリ>" >&2
  exit 2
fi
repo="$(realpath -e -- "$1")"
user=$2
shared="$(realpath -e -- "$3")"
uid="$(id -u "$user")"
home="$(getent passwd "$user" | cut -d: -f6)"
profile=/etc/zero/claude-profile
here="$(cd "$(dirname "$0")" && pwd)"
[[ "$uid" != 0 && "$home" == /* && "$home" != / && "$home" != *[[:space:]]* ]] || exit 2
mountpoint="$home/.claude"
[[ ! -L "$mountpoint" ]] || exit 2
entry="$profile $mountpoint none bind,nofail 0 0"
if awk -v path="$mountpoint" '$2 == path {found=1} END {exit !found}' /etc/fstab &&
    ! grep -Fxq "$entry" /etc/fstab; then
  echo "プロファイルのマウント先に既存の設定があります。" >&2
  exit 1
fi
if pgrep -u "$uid" >/dev/null; then
  echo "専用ユーザーのセッションを止めてから設定してください。" >&2
  exit 1
fi
[[ -f "$shared/.zero-shared" && -d "$shared/shell-snapshots" && -d "$shared/session-env" ]]
for source in "$repo/CLAUDE.md" "$repo/.claude/settings.json" "$repo/.claude/agents" "$repo/.claude/skills"; do
  [[ -e "$source" && -z "$(find "$source" ! -type f ! -type d -print -quit)" ]] || exit 1
done

install -d -m 0755 /etc/zero
work="$(mktemp -d /etc/zero/.claude-profile.XXXXXX)"
trap 'if [[ -d "$work" ]]; then rm -rf -- "$work"; fi' EXIT
chmod 0755 "$work"
install -m 0644 "$repo/CLAUDE.md" "$work/CLAUDE.md"
install -D -m 0755 "$here/claude-git.sh" "$work/bin/git"
cp -R --no-preserve=ownership -- "$repo/.claude/agents" "$repo/.claude/skills" "$work/"
chmod -R go-w "$work"
python3 - "$repo/.claude/settings.json" "$work/settings.json" <<'PY'
import json
from pathlib import Path
import sys

source = json.loads(Path(sys.argv[1]).read_text(encoding="utf-8"))
hooks = source["hooks"]
for groups in hooks.values():
    for group in groups:
        for hook in group["hooks"]:
            if hook["type"] != "command" or hook.get("shell", "bash") != "bash":
                raise ValueError("the runtime profile supports reviewed Bash hooks only")
permissions = {key: source["permissions"][key] for key in ("allow", "ask", "deny")
               if key in source["permissions"]}
permissions.update(blockReadsOutsideWorkingDirectories=True, blockWritesOutsideWorkingDirectories=True)
profile = {"permissions": permissions, "hooks": hooks,
           "disableClaudeAiConnectors": True, "autoMemoryEnabled": False}
Path(sys.argv[2]).write_text(json.dumps(profile, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
PY

state="$home/.local/state/zero/claude-profile"
for dir in cache debug downloads file-history plans projects session-env shell-snapshots tasks telemetry todos; do
  case "$dir" in
    session-env|shell-snapshots) target="$shared/$dir" ;;
    *)
      target="$state/$dir"
      runuser -u "$user" -- install -d -m 0700 "$target" ;;
  esac
  ln -s -- "$target" "$work/$dir"
done

# 以前の移行手順で登録した例外は専用ユーザーから外す。
rc=0
runuser -u "$user" -- /usr/bin/git config --global --unset-all safe.directory || rc=$?
[[ "$rc" == 0 || "$rc" == 5 ]]
if runuser -u "$user" -- /usr/bin/git config --system --get-all safe.directory >/dev/null; then
  echo "実行 VM のシステム設定に safe.directory の例外があります。" >&2
  exit 1
fi

if mountpoint -q "$mountpoint"; then
  [[ "$profile" -ef "$mountpoint" ]] || { echo "別のマウントが存在します。" >&2; exit 1; }
  umount -- "$mountpoint"
fi
if [[ ! -d "$mountpoint" ]]; then install -d -m 0755 "$mountpoint"; fi
if [[ -e "$profile" ]]; then
  backup="$(mktemp -d /etc/zero/.claude-profile-backup.XXXXXX)"
  mv -- "$profile" "$backup/profile"
fi
mv -- "$work" "$profile"
mount --bind "$profile" "$mountpoint"
if ! grep -Fxq "$entry" /etc/fstab; then printf '\n%s\n' "$entry" >>/etc/fstab; fi
systemctl daemon-reload
echo "管理者所有のプロファイルを取り付けました。"
