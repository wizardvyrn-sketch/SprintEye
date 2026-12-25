#!/usr/bin/env bash
# セッション開始時の同期チェック(クラウドセッションとローカル PC の VS Code + Claude の両方で使う)。
# .claude/settings.json の SessionStart フックから呼ばれる。出力は Claude に文脈として渡る。
#
# 方針(CLAUDE.md「Cloud ⇄ local sync」):
#   - 作業ツリーがきれいで、リモートより遅れているだけなら、fast-forward で取り込む。
#   - 未コミットの変更がある、または分岐している場合は、何も変更せずに状況だけ報告する(merge は Claude が手で行う)。
#   - 失敗してもセッションは止めない(常に exit 0)。rebase・reset・force push はしない。
set -u
cd "${CLAUDE_PROJECT_DIR:-$(dirname "$0")/..}" 2>/dev/null || exit 0
command -v git >/dev/null 2>&1 || { echo "[sync] git not found"; exit 0; }
git rev-parse --is-inside-work-tree >/dev/null 2>&1 || exit 0

branch="$(git rev-parse --abbrev-ref HEAD 2>/dev/null)"
upstream="$(git rev-parse --abbrev-ref --symbolic-full-name '@{u}' 2>/dev/null || true)"
if [ -z "$upstream" ]; then
  # 上流が未設定なら origin/<同名ブランチ> を見る
  if git ls-remote --exit-code --heads origin "$branch" >/dev/null 2>&1; then upstream="origin/$branch"; fi
fi

if ! timeout 30 git fetch --quiet origin 2>/dev/null; then
  echo "[sync] WARNING: git fetch に失敗しました(オフライン?)。作業前に手で git pull すること。"
  exit 0
fi
if [ -z "$upstream" ]; then
  echo "[sync] branch=$branch(リモートに同名ブランチなし。push 時に -u で作成する)"
  exit 0
fi

behind="$(git rev-list --count "HEAD..$upstream" 2>/dev/null || echo 0)"
ahead="$(git rev-list --count "$upstream..HEAD" 2>/dev/null || echo 0)"
dirty="$(git status --porcelain 2>/dev/null | grep -v '^??' | head -n1)"
# 表の行は時系列の順に並ばない（新しい行を途中に足すことがある）ので、番号の大きい方を採る
version() { grep -E '^\| [0-9]+\.[0-9]+[A-Z]' docs/Version.md 2>/dev/null | cut -d'|' -f2 | tr -d ' ' | sort -V | tail -n1; }

echo "[sync] branch=$branch upstream=$upstream behind=$behind ahead=$ahead"
if [ "$behind" -gt 0 ] && [ "$ahead" -eq 0 ] && [ -z "$dirty" ]; then
  if git merge --ff-only --quiet "$upstream" 2>/dev/null; then
    echo "[sync] リモートの $behind 件のコミットを取り込みました(fast-forward):"
    git log --oneline -n "$behind" | sed 's/^/[sync]   /'
  else
    echo "[sync] WARNING: fast-forward できませんでした。作業前に git status を確認すること。"
  fi
elif [ "$behind" -gt 0 ] && [ "$ahead" -gt 0 ]; then
  echo "[sync] ACTION: ローカルとリモートが分岐しています(リモートに $behind 件、手元に未 push の $ahead 件)。"
  echo "[sync]   作業前に git merge $upstream で統合し(rebase しない)、テストを通してから push すること。"
  echo "[sync]   docs/Version.md の番号が重なっていたら、後から統合した側の番号を振り直す。"
elif [ "$behind" -gt 0 ]; then
  echo "[sync] ACTION: リモートに $behind 件の新しいコミットがありますが、未コミットの変更があるため取り込んでいません。"
  echo "[sync]   変更をコミット(または退避)してから git pull --ff-only すること。"
elif [ "$ahead" -gt 0 ]; then
  echo "[sync] NOTE: 未 push のコミットが $ahead 件あります。区切りがついたら push すること。"
else
  echo "[sync] 最新です。"
fi
[ -n "$dirty" ] && echo "[sync] NOTE: 未コミットの変更があります(git status で確認)。"
echo "[sync] 最新のバージョン: $(version)(docs/Version.md)。次の作業は docs/plan.md の「次の作業」を読むこと。"
exit 0
