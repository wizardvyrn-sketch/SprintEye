#!/usr/bin/env bash
# Claude Code クラウドセッション(Linux コンテナ)用のセットアップ。
# .claude/settings.json の SessionStart フックから呼ばれる。
# ローカル(Windows)では CLAUDE_CODE_REMOTE が未設定なので何もしない。
#
# 入れるもの:
#   - .NET 10 SDK(Roslyn・SQLite・YAML・Excel 読み取りなどの検証プロト用)。apt の dotnet-sdk-10.0 を先に試し、
#     だめなら dot.net/v1/dotnet-install.sh を使う。Ubuntu の apt に 10 があるかは未確認(最初のクラウドセッションで確かめる)。
#   - Node は入れない。あるかどうかだけ報告する(関係図の試作用。無ければ docs/cloud-session.md を参照)。
# 失敗してもセッションは止めない(常に exit 0)。
set -u

if [ "${CLAUDE_CODE_REMOTE:-}" != "true" ]; then
  exit 0
fi

want_major=10

has_sdk() {
  command -v dotnet >/dev/null 2>&1 && dotnet --list-sdks 2>/dev/null | grep -q "^${want_major}\."
}

if has_sdk; then
  echo "[cloud-setup] .NET ${want_major} SDK already available: $(dotnet --version)"
else
  echo "[cloud-setup] installing .NET ${want_major} SDK..."

  # 1) Ubuntu のパッケージ(ネットワーク制限下でも通りやすい)
  if command -v apt-get >/dev/null 2>&1; then
    SUDO=""; [ "$(id -u)" -ne 0 ] && command -v sudo >/dev/null 2>&1 && SUDO="sudo"
    $SUDO apt-get update -qq >/dev/null 2>&1 && \
      $SUDO apt-get install -y -qq "dotnet-sdk-${want_major}.0" >/dev/null 2>&1
  fi

  # 2) だめなら dotnet-install.sh で $HOME/.dotnet へ
  if ! has_sdk; then
    curl -fsSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh && \
      bash /tmp/dotnet-install.sh --channel "${want_major}.0" --install-dir "$HOME/.dotnet" >/dev/null
    export PATH="$HOME/.dotnet:$PATH"
    export DOTNET_ROOT="$HOME/.dotnet"
    if [ -n "${CLAUDE_ENV_FILE:-}" ]; then
      {
        echo "export DOTNET_ROOT=\"$HOME/.dotnet\""
        echo "export PATH=\"$HOME/.dotnet:\$PATH\""
      } >> "$CLAUDE_ENV_FILE"
    fi
  fi
fi

if has_sdk; then
  echo "[cloud-setup] OK: dotnet $(dotnet --version)"
  # コードがあれば依存を復元しておく(まだ無い段階では何もしない)。
  # WPF/Host は Linux でビルドできないため、それを除いたフィルタ(*.cloud.slnf)があればそれを優先する。
  target="$(ls "$CLAUDE_PROJECT_DIR"/*.cloud.slnf "$CLAUDE_PROJECT_DIR"/*.slnx "$CLAUDE_PROJECT_DIR"/*.sln 2>/dev/null | head -n1 || true)"
  if [ -n "$target" ]; then
    (cd "$CLAUDE_PROJECT_DIR" && dotnet restore "$target" -p:EnableWindowsTargeting=true >/dev/null 2>&1 && echo "[cloud-setup] dotnet restore done ($(basename "$target"))")
  fi
else
  echo "[cloud-setup] WARNING: .NET ${want_major} SDK を導入できませんでした。docs/cloud-session.md の「ネットワーク設定」を確認してください。" >&2
fi

if command -v node >/dev/null 2>&1; then
  echo "[cloud-setup] node $(node --version)"
else
  echo "[cloud-setup] NOTE: node がありません(画面の試作 prototype/ui-graph を試すときだけ必要)。" >&2
fi
exit 0
