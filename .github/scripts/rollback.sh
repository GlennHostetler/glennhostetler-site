#!/usr/bin/env bash
# Put the previous release back after a failed deployment: its image AND its Bicep, so a bad
# change to either one is undone. Run from the repository root by deploy.yml.
#
# Needs: PREVIOUS_IMAGE (registry/glennsite:<commit SHA>), RG, ROLLBACK_NAME, PARAMS.
#
# Limit: Bicep deployments are incremental, so a resource ADDED by the failed release stays.
set -euo pipefail

previous_sha="${PREVIOUS_IMAGE##*:}"
echo "Rolling back to the release from commit ${previous_sha}"

# Image tags are commit SHAs, so the tag says which infrastructure code went with the image.
git fetch --quiet --depth=1 origin "$previous_sha"
git checkout FETCH_HEAD -- infra

export IMAGE="$PREVIOUS_IMAGE"
export TARGET_PORT=8080
az deployment group create \
  --resource-group "$RG" \
  --name "$ROLLBACK_NAME" \
  --parameters "$PARAMS" \
  --output none

# A plain "does it answer?" check. Today's Playwright tests may expect things the old release lacks.
url=$(az deployment group show --resource-group "$RG" --name "$ROLLBACK_NAME" \
  --query properties.outputs.appUrl.value --output tsv)
curl --fail --silent --show-error --retry 6 --retry-delay 5 --retry-all-errors "$url" > /dev/null
echo "Rolled back. The site answers at $url"
