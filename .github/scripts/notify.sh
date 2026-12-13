#!/usr/bin/env bash
# Post what shipped, or what failed, as a comment on the "Deployment log" issue. GitHub then
# emails the people who follow it. Run by the notify job in deploy.yml.
#
# Needs: GH_TOKEN, REPO, OWNER, SHA, RUN_URL, DEV_RESULT, PROD_RESULT.
# Optional: DEV_ROLLBACK, PROD_ROLLBACK, PROD_PREVIOUS (commit that prod ran before), DRILL.
set -euo pipefail

short() { echo "${1:0:7}"; }

# What a failed environment means for the site, judged by how its rollback step ended.
after_failure() {
  case "$1" in
    success) echo "The previous release was restored." ;;
    failure) echo "**The rollback also failed. Check the site now.**" ;;
    *)       echo "No rollback ran." ;;
  esac
}

if [ "$PROD_RESULT" = "success" ]; then
  title="✅ Shipped to prod: $(short "$SHA")"
  detail="Changes in this release:"
elif [ "$DEV_RESULT" = "failure" ]; then
  title="⚠️ Dev deployment failed: $(short "$SHA")"
  detail="Nothing was sent to prod. $(after_failure "${DEV_ROLLBACK:-}") Changes that did not ship:"
else
  title="⚠️ Prod was not deployed successfully: $(short "$SHA")"
  detail="$(after_failure "${PROD_ROLLBACK:-}") Changes in the attempted release:"
fi
[ "${DRILL:-}" = "true" ] && title="$title (rollback drill)"

# The "why": commit titles since the release prod was running. Each links to its pull request.
if [ -n "${PROD_PREVIOUS:-}" ] && [ "$PROD_PREVIOUS" != "$SHA" ]; then
  changes=$(gh api "repos/$REPO/compare/$PROD_PREVIOUS...$SHA" --jq '.commits[].commit.message | split("\n")[0]')
else
  changes=$(gh api "repos/$REPO/commits/$SHA" --jq '.commit.message | split("\n")[0]')
fi
# An "@name" in a commit title would notify that person, so break it up.
zero_width=$'​'
changes=$(printf '%s\n' "$changes" | sed "s/@/@${zero_width}/g; s/^/- /")

body=$(printf '### %s\n\n%s\n\n%s\n\n[Pipeline run](%s)\n\n@%s' "$title" "$detail" "$changes" "$RUN_URL" "$OWNER")
printf '%s\n' "$body" >> "${GITHUB_STEP_SUMMARY:-/dev/null}"

# One long-running issue holds the history. It is created the first time.
issue=$(gh issue list --repo "$REPO" --label deployments --state open --json number --jq '.[0].number // empty')
if [ -z "$issue" ]; then
  gh label create deployments --repo "$REPO" --description "Deployment notifications" --color 0e8a16 --force
  issue=$(gh issue create --repo "$REPO" --title "Deployment log" --label deployments \
    --body "The pipeline adds a comment here for every release and every failed deployment.")
  issue=${issue##*/}
fi
gh issue comment "$issue" --repo "$REPO" --body "$body"
