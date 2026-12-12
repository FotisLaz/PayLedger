#!/usr/bin/env bash
# Deletes the whole Azure deployment. It can't be undone: the database, the logs and the secrets are gone.
#
# Usage: infra/teardown.sh [--dry-run]     --dry-run only lists what would be deleted.
set -euo pipefail
cd "$(dirname "$0")"
. ./common.sh

dry_run=""
case "${1:-}" in
  "") ;;
  --dry-run) dry_run=yes ;;
  *) echo "usage: infra/teardown.sh [--dry-run]"; exit 2 ;;
esac

require_login
echo "Subscription: $subscription_name"
echo

group_exists=$(azv group exists --name "$RESOURCE_GROUP")
budget=""
if [ "$group_exists" = true ]; then
  budget=$(azv consumption budget list --resource-group "$RESOURCE_GROUP" --query "[0].name" 2> /dev/null || true)
  echo "Resource group $RESOURCE_GROUP with:"
  azv resource list --resource-group "$RESOURCE_GROUP" --query "[].[type, name]" | sort | sed 's/^/  /'
  echo "Budget: ${budget:-none found}"
else
  echo "Resource group $RESOURCE_GROUP doesn't exist."
fi
client_id=$(azv ad app list --display-name "$deploy_app_name" --query "[0].appId")
echo "Entra app $deploy_app_name: ${client_id:-none found}"

# An earlier run that stopped halfway leaves the vault in its deleted state, which still holds the secrets.
deleted_vaults() {
  azv keyvault list-deleted --resource-type vault \
    --query "[?contains(properties.vaultId, '/resourceGroups/$RESOURCE_GROUP/')].[name, properties.location]"
}
echo "Deleted vaults waiting for a purge: $(deleted_vaults | cut -f1 | tr '\n' ' ')"

if [ -n "$dry_run" ]; then
  echo
  echo "Dry run: nothing was deleted."
  exit 0
fi

cat << TEXT

Before you go on, stop deploys from starting halfway through:
  gh variable delete AZURE_CLIENT_ID
TEXT
read -r -p "To delete all of this for good, type the resource group's name: " typed
if [ "$typed" != "$RESOURCE_GROUP" ]; then
  echo "Stopped. Nothing was deleted."
  exit 1
fi

if [ "$group_exists" = true ]; then
  if [ -n "$budget" ]; then
    az consumption budget delete-with-rg --budget-name "$budget" --resource-group "$RESOURCE_GROUP"
    echo "Deleted the budget."
  fi
  if az monitor action-group delete --resource-group "$RESOURCE_GROUP" --name payledger-email; then
    echo "Deleted the action group."
  fi
  echo "Deleting the resource group. This takes several minutes."
  az group delete --name "$RESOURCE_GROUP" --yes
fi

# Azure keeps a deleted vault and its secrets for 7 days, and its name stays taken.
while IFS=$'\t' read -r name vault_location; do
  [ -n "$name" ] || continue
  az keyvault purge --name "$name" --location "$vault_location" < /dev/null
  echo "Purged the vault $name."
done <<< "$(deleted_vaults)"

if [ -n "$client_id" ]; then
  az ad app delete --id "$client_id"
  echo "Deleted the Entra app and its federated credential."
fi

echo
echo "Checking what is left:"
left=""
[ "$(azv group exists --name "$RESOURCE_GROUP")" = false ] || left="$left resource group $RESOURCE_GROUP;"
[ -z "$(deleted_vaults)" ] || left="$left a deleted vault;"
[ -z "$(azv ad app list --display-name "$deploy_app_name" --query "[0].appId")" ] || left="$left Entra app $deploy_app_name;"
if [ -n "$left" ]; then
  echo "  STILL THERE:$left run this script again."
  exit 1
fi
cat << TEXT
  Nothing in Azure.

This script doesn't touch GitHub. Still there:
  - the repository variable AZURE_CLIENT_ID, unless you deleted it above:  gh variable delete AZURE_CLIENT_ID
  - the variables AZURE_TENANT_ID and AZURE_SUBSCRIPTION_ID, and ALERTS_ENABLED if you set it
  - the environment "azure"
  - the three payledger images in GitHub Packages
TEXT
