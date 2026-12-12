#!/usr/bin/env bash
# Run once by hand, before the first deploy. Creates what the deploy workflow needs and may not create itself: the
# resource group, the vault and its secrets, the identities and their roles, the email alerts and the budget.
#
# It asks before every change, prints no secret, and can be run again: what exists stays as it is. It needs Owner on the
# subscription and permission to create Entra apps. Sign in first with az login and gh auth login.
#
# Usage: infra/bootstrap.sh <alert-email> [location]
set -euo pipefail
cd "$(dirname "$0")"
. ./common.sh

email="${1:?usage: infra/bootstrap.sh <alert-email> [location]}"
location="${2:-northeurope}"

step() { printf '\n== %s\n' "$1"; }
proceed() { confirm "$1" || { echo "Stopped. Nothing after this point was changed."; exit 1; }; }

require_login
step "Subscription"
echo "$subscription_name ($subscription_id)"
proceed "Use this subscription, with everything in $location?"

step "Resource providers"
for provider in Microsoft.App Microsoft.Sql Microsoft.KeyVault Microsoft.ManagedIdentity Microsoft.OperationalInsights \
  Microsoft.Insights Microsoft.AlertsManagement Microsoft.Consumption; do
  state=$(azv provider show --namespace "$provider" --query registrationState)
  echo "$provider: $state"
  [ "$state" = Registered ] || missing="${missing:-} $provider"
done
if [ -n "${missing:-}" ]; then
  proceed "Register$missing? Registering is free."
  for provider in $missing; do az provider register --namespace "$provider" --wait; done
fi

step "Azure SQL in $location"
tiers=$(azv sql db list-editions --location "$location" --edition GeneralPurpose --service-objective GP_S_Gen5_1 \
  --available --query "length([].supportedServiceLevelObjectives[])" || true)
if [ "${tiers:-0}" -lt 1 ]; then
  echo "This subscription can't create a serverless General Purpose database in $location, which the free offer needs."
  echo "Try another region as the second argument. Nothing has been created."
  exit 1
fi
echo "Serverless General Purpose is available."

step "GitHub's sign-in subject"
echo "From: gh api repos/$repository/actions/oidc/customization/sub"
gh api "repos/$repository/actions/oidc/customization/sub"
echo
prefix=$(gh api "repos/$repository/actions/oidc/customization/sub" --jq '.sub_claim_prefix // empty' | tr -d '\r')
subject="${prefix:-repo:$repository}:environment:azure"
echo "Azure will accept a token only when its subject is exactly: $subject"
proceed "Is that the subject you expect?"

step "Resource group $RESOURCE_GROUP"
if [ "$(azv group exists --name "$RESOURCE_GROUP")" = true ]; then
  echo "Exists."
else
  proceed "Create resource group $RESOURCE_GROUP in $location?"
  az group create --name "$RESOURCE_GROUP" --location "$location" --output none
fi

step "Entra app $deploy_app_name"
client_id=$(azv ad app list --display-name "$deploy_app_name" --query "[0].appId")
if [ -z "$client_id" ]; then
  proceed "Create it? It has no password. Only GitHub's azure environment can sign in as it."
  client_id=$(azv ad app create --display-name "$deploy_app_name" --query appId)
fi
deploy_object_id=$(azv ad sp list --filter "appId eq '$client_id'" --query "[0].id")
if [ -z "$deploy_object_id" ]; then
  deploy_object_id=$(azv ad sp create --id "$client_id" --query id)
fi

credential_file=$(mktemp)
trap 'rm -f "$credential_file"' EXIT
cat > "$credential_file" << JSON
{
  "name": "github-azure-environment",
  "issuer": "https://token.actions.githubusercontent.com",
  "subject": "$subject",
  "audiences": ["api://AzureADTokenExchange"]
}
JSON
current=$(azv ad app federated-credential list --id "$client_id" --query "[?name=='github-azure-environment'].subject | [0]")
if [ -z "$current" ]; then
  az ad app federated-credential create --id "$client_id" --parameters "$(native_path "$credential_file")" --output none
  echo "Added the federated credential."
elif [ "$current" != "$subject" ]; then
  proceed "The credential's subject is $current. Replace it?"
  az ad app federated-credential update --id "$client_id" --federated-credential-id github-azure-environment \
    --parameters "$(native_path "$credential_file")" --output none
else
  echo "The federated credential exists."
fi

step "Identities, vault, roles, alert email and budget"
operator_object_id=$(azv ad signed-in-user show --query id)
echo "This gives:"
echo "  - you, the signed-in user: Key Vault Secrets Officer on the vault. Owner alone can't read or write secrets in it."
echo "  - $deploy_app_name: Contributor on the resource group $RESOURCE_GROUP only. It can't assign roles."
echo "It also creates four managed identities, an empty vault, an email action group and a 1 EUR budget."
proceed "Create them?"
vault=$(azv deployment group create --resource-group "$RESOURCE_GROUP" --name bootstrap --template-file bootstrap.bicep \
  --parameters location="$location" alertEmail="$email" operatorObjectId="$operator_object_id" deployObjectId="$deploy_object_id" \
  --query properties.outputs.vaultName.value)
echo "Vault: $vault"

step "Secrets"
echo "Waiting until your role on the vault works. That can take a few minutes."
for attempt in $(seq 1 40); do
  if existing=$(azv keyvault secret list --vault-name "$vault" --query "[].name" 2> /dev/null); then break; fi
  [ "$attempt" -lt 40 ] || { echo "Still no access after 10 minutes. Run this script again later."; exit 1; }
  sleep 15
done
for secret in jwt-signing-key provider-webhook-secret subscriber-secret demo-password; do
  if grep -qx "$secret" <<< "$existing"; then
    echo "$secret exists and stays as it is."
  else
    az keyvault secret set --vault-name "$vault" --name "$secret" --value "$(openssl rand -base64 48 | tr -d '\r\n')" --output none
    echo "$secret created from 48 random bytes."
  fi
done

step "Who may read which secret"
vault_id=$(azv keyvault show --name "$vault" --query id)
allow() {
  local identity="$1" principal_id secret
  shift
  principal_id=$(azv identity show --resource-group "$RESOURCE_GROUP" --name "$identity" --query principalId)
  for secret in "$@"; do
    az role assignment create --assignee-object-id "$principal_id" --assignee-principal-type ServicePrincipal \
      --role "Key Vault Secrets User" --scope "$vault_id/secrets/$secret" --output none
    echo "$identity -> $secret"
  done
}
allow payledger-api jwt-signing-key provider-webhook-secret
allow payledger-fakeprovider provider-webhook-secret subscriber-secret
allow payledger-migrate demo-password subscriber-secret
allow payledger-smoke demo-password

step "Done. What is left to do by hand"
cat << TEXT
1. In GitHub, create the environment "azure": deployments from main only, with you as required reviewer.
2. Set three repository variables. They are identifiers, not secrets:
     gh variable set AZURE_TENANT_ID --body "$(azv account show --query tenantId)"
     gh variable set AZURE_SUBSCRIPTION_ID --body "$subscription_id"
     gh variable set AZURE_CLIENT_ID --body "$client_id"
   Set AZURE_CLIENT_ID last: the deploy workflow is skipped until it exists.
3. Run infra/what-if.sh and read what it would create.
TEXT
