// What the deploy workflow needs to exist first and may not create itself: identities, the vault, role assignments, and
// the resources that hold an email address. Deployed by bootstrap.sh, by hand.

import * as names from 'names.bicep'

@description('Object id of the person running the bootstrap. Gets Key Vault Secrets Officer on the vault.')
param operatorObjectId string

@description('Object id of the service principal the deploy workflow signs in as. Gets Contributor on this resource group.')
param deployObjectId string

@secure()
@description('Receives the budget and alert emails.')
param alertEmail string

@description('First day of the month the budget starts in. Azure does not let it change later.')
param budgetStart string = '2026-12-01'

param location string = resourceGroup().location

var contributorRoleId = 'b24988ac-6180-42a0-ab88-20f7382dd24c'
var secretsOfficerRoleId = 'b86a8fe4-44ce-4948-aee5-eccb2c155cd7'

resource identities 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' = [
  for name in [names.apiName, names.fakeProviderName, names.migrateName, names.smokeName]: {
    name: name
    location: location
  }
]

resource vault 'Microsoft.KeyVault/vaults@2024-11-01' = {
  name: names.vaultName(resourceGroup().id)
  location: location
  properties: {
    tenantId: tenant().tenantId
    sku: { family: 'A', name: 'standard' }
    enableRbacAuthorization: true
    enableSoftDelete: true
    softDeleteRetentionInDays: 7
    // Container Apps reads the secrets from addresses that aren't ours. Access is by role only.
    publicNetworkAccess: 'Enabled'
  }
}

resource operatorAccess 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: vault
  name: guid(vault.id, operatorObjectId, secretsOfficerRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', secretsOfficerRoleId)
    principalId: operatorObjectId
    principalType: 'User'
  }
}

// Contributor can't assign roles or change the vault's permission model, and it ends at this group. Inside the group it
// can do almost anything: it deploys the code that runs as the api and migrate identities, so it can read their secrets.
// What limits the workflow is who can sign in: only a run on main that a person approved (ADR 0015).
resource deployAccess 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  name: guid(resourceGroup().id, deployObjectId, contributorRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', contributorRoleId)
    principalId: deployObjectId
    principalType: 'ServicePrincipal'
  }
}

resource actionGroup 'Microsoft.Insights/actionGroups@2023-01-01' = {
  name: names.actionGroupName
  location: 'global'
  properties: {
    enabled: true
    groupShortName: 'payledger'
    emailReceivers: [
      { name: 'owner', emailAddress: alertEmail, useCommonAlertSchema: true }
    ]
  }
}

// It only sends email, about once a day. It stops nothing (docs/runbook.md).
resource budget 'Microsoft.Consumption/budgets@2023-11-01' = {
  name: 'payledger'
  properties: {
    category: 'Cost'
    amount: 1
    timeGrain: 'Monthly'
    timePeriod: { startDate: budgetStart }
    notifications: {
      halfSpent: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 50
        thresholdType: 'Actual'
        contactEmails: [alertEmail]
      }
      spent: {
        enabled: true
        operator: 'GreaterThanOrEqualTo'
        threshold: 100
        thresholdType: 'Actual'
        contactEmails: [alertEmail]
      }
    }
  }
}

output vaultName string = vault.name
