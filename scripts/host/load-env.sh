# shellcheck shell=bash
# 無人の実行で使う環境を整える。scripts/pm-loop.sh、scripts/pm-cycle.sh、scripts/usage-check.sh が読み込む。
#   - PATH の末尾に ~/.local/bin（claude）と ~/.dotnet を足す。末尾に足すのは、試験で偽の claude を
#     PATH の先頭に置いたとき、本物が優先されないようにするため
#   - ~/.config/zero/claude.env（Claude のトークン。docs/process/host-setup.md の手順8）があれば読み込む
#   - ~/.config/zero/pm.env（連続運転の上限や待ち時間の設定。手順13）があれば読み込む。ここに書いた値は、
#     起動時の環境変数より優先される
for dir in "$HOME/.local/bin" "$HOME/.dotnet"; do
  if [[ -d "$dir" && ":$PATH:" != *":$dir:"* ]]; then export PATH="$PATH:$dir"; fi
done
for file in "$HOME/.config/zero/claude.env" "$HOME/.config/zero/pm.env"; do
  if [[ -f "$file" ]]; then
    set -a
    # shellcheck disable=SC1090
    . "$file"
    set +a
  fi
done
unset dir file
# 従量課金のAPIキーでは動かさない。Claude Code はこれらがあると、サブスクリプション（CLAUDE_CODE_OAUTH_TOKEN）より
# 優先して使い、ヘッドレス（-p）では確認なしに従量課金になるため（ADR-0017）。pm.env などに書かれていても消す
unset ANTHROPIC_API_KEY ANTHROPIC_AUTH_TOKEN
