#!/usr/bin/env bash
# Shows what a deploy would change, and changes nothing. Run it after bootstrap.sh and before the first deploy.
#
# Usage: infra/what-if.sh [image sha]
set -euo pipefail
cd "$(dirname "$0")"
. ./common.sh

sha="${1:-$(git rev-parse origin/main)}"
require_login
echo "Subscription $subscription_name, resource group $RESOURCE_GROUP, images $sha"

az deployment group what-if --resource-group "$RESOURCE_GROUP" --template-file platform.bicep --parameters imageTag="$sha"

# The apps' template reads addresses from the platform, so it can only be checked once that exists.
if [ -n "$(azv resource list --resource-group "$RESOURCE_GROUP" --resource-type Microsoft.App/managedEnvironments --query "[].name")" ]; then
  az deployment group what-if --resource-group "$RESOURCE_GROUP" --template-file apps.bicep --parameters imageTag="$sha"
else
  echo
  echo "The platform doesn't exist yet, so the apps can't be previewed. The deploy workflow previews them before it deploys them."
fi
