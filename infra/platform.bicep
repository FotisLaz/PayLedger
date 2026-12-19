// Everything the apps run on, and the two jobs: migrate runs before the apps are updated, smoke after.

import * as names from 'names.bicep'

@description('Commit sha of the images to run.')
param imageTag string

param imageRegistry string = 'ghcr.io/fotislaz'

param location string = resourceGroup().location

var databaseName = 'payledger'
var internalDomain = 'internal.${environment.properties.defaultDomain}'

resource vault 'Microsoft.KeyVault/vaults@2024-11-01' existing = {
  name: names.vaultName(resourceGroup().id)
}

resource apiIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' existing = {
  name: names.apiName
}

resource migrateIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' existing = {
  name: names.migrateName
}

resource smokeIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' existing = {
  name: names.smokeName
}

// 31 days are free. The daily cap keeps a log loop from using up the free 5 GB.
resource workspace 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: names.workspaceName
  location: location
  properties: {
    sku: { name: 'PerGB2018' }
    retentionInDays: 31
    workspaceCapping: { dailyQuotaGb: json('0.1') }
  }
}

resource appInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: 'payledger-telemetry'
  location: location
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: workspace.id
  }
}

// Consumption only. The apps send OTLP to the environment's own agent, which takes traces and logs but no metrics.
// 2026-07-01 is the first stable version of this API with the agent.
resource environment 'Microsoft.App/managedEnvironments@2026-07-01' = {
  name: names.environmentName
  location: location
  properties: {
    workloadProfiles: [
      { name: 'Consumption', workloadProfileType: 'Consumption' }
    ]
    appLogsConfiguration: { destination: 'azure-monitor' }
    appInsightsConfiguration: { connectionString: appInsights.properties.ConnectionString }
    openTelemetryConfiguration: {
      tracesConfiguration: { destinations: ['appInsights'] }
      logsConfiguration: { destinations: ['appInsights'] }
    }
  }
}

resource environmentLogs 'Microsoft.Insights/diagnosticSettings@2021-05-01-preview' = {
  scope: environment
  name: 'logs'
  properties: {
    workspaceId: workspace.id
    logs: [
      { category: 'ContainerAppConsoleLogs', enabled: true }
      { category: 'ContainerAppSystemLogs', enabled: true }
    ]
  }
}

// Entra sign-in only, so there is no SQL password anywhere. The migrate identity is the admin. Its sid is the client id,
// which is what Azure SQL compares for an application.
resource sqlServer 'Microsoft.Sql/servers@2023-08-01' = {
  name: names.sqlServerName(resourceGroup().id)
  location: location
  properties: {
    minimalTlsVersion: '1.2'
    publicNetworkAccess: 'Enabled'
    administrators: {
      administratorType: 'ActiveDirectory'
      azureADOnlyAuthentication: true
      principalType: 'Application'
      login: migrateIdentity.name
      sid: migrateIdentity.properties.clientId
      tenantId: tenant().tenantId
    }
  }

  // 0.0.0.0 means "any Azure service". A private endpoint would cost money every month (ADR 0015).
  resource allowAzure 'firewallRules' = {
    name: 'AllowAllWindowsAzureIps'
    properties: { startIpAddress: '0.0.0.0', endIpAddress: '0.0.0.0' }
  }

  // The free offer. When the month's allowance runs out, the database pauses until the 1st and never costs anything.
  // Without useFreeLimit the same database is a paid one, so both lines stay explicit. The free offer refuses some
  // values that a paid database accepts, so only what Microsoft's own sample sets is set here (ADR 0020).
  resource database 'databases' = {
    name: databaseName
    location: location
    sku: { name: 'GP_S_Gen5', tier: 'GeneralPurpose', family: 'Gen5', capacity: 1 }
    properties: {
      useFreeLimit: true
      freeLimitExhaustionBehavior: 'AutoPause'
      maxSizeBytes: 34359738368
      requestedBackupStorageRedundancy: 'Local'
    }
  }
}

resource migrateJob 'Microsoft.App/jobs@2025-01-01' = {
  name: names.migrateName
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${migrateIdentity.id}': {} }
  }
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      triggerType: 'Manual'
      manualTriggerConfig: { parallelism: 1, replicaCompletionCount: 1 }
      replicaTimeout: 900
      replicaRetryLimit: 0
      secrets: [
        {
          name: names.secretNames.demoPassword
          keyVaultUrl: '${vault.properties.vaultUri}secrets/${names.secretNames.demoPassword}'
          identity: migrateIdentity.id
        }
        {
          name: names.secretNames.subscriberSecret
          keyVaultUrl: '${vault.properties.vaultUri}secrets/${names.secretNames.subscriberSecret}'
          identity: migrateIdentity.id
        }
      ]
    }
    template: {
      containers: [
        {
          name: 'migrate'
          image: '${imageRegistry}/payledger-api:${imageTag}'
          args: ['migrate']
          resources: { cpu: json('0.25'), memory: '0.5Gi' }
          env: [
            {
              name: 'Database__ConnectionString'
              value: 'Server=tcp:${sqlServer.properties.fullyQualifiedDomainName},1433;Database=${databaseName};Authentication=Active Directory Managed Identity;User Id=${migrateIdentity.properties.clientId};Encrypt=True;Connect Timeout=${names.sqlConnectTimeoutSeconds}'
            }
            { name: 'Database__ApiUserName', value: apiIdentity.name }
            { name: 'Database__ApiUserClientId', value: apiIdentity.properties.clientId }
            { name: 'Database__SeedDemoData', value: 'true' }
            { name: 'Database__DemoUserPassword', secretRef: names.secretNames.demoPassword }
            { name: 'Webhooks__InsecureHostAllowlist__0', value: '${names.fakeProviderName}.${internalDomain}' }
            { name: 'Webhooks__DemoSubscriber__Url', value: 'https://${names.fakeProviderName}.${internalDomain}/subscriber' }
            { name: 'Webhooks__DemoSubscriber__Secret', secretRef: names.secretNames.subscriberSecret }
          ]
        }
      ]
    }
  }
}

// The API has no public address, so its smoke run starts inside the environment.
resource smokeJob 'Microsoft.App/jobs@2025-01-01' = {
  name: names.smokeName
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${smokeIdentity.id}': {} }
  }
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      triggerType: 'Manual'
      manualTriggerConfig: { parallelism: 1, replicaCompletionCount: 1 }
      replicaTimeout: 900
      replicaRetryLimit: 0
      secrets: [
        {
          name: names.secretNames.demoPassword
          keyVaultUrl: '${vault.properties.vaultUri}secrets/${names.secretNames.demoPassword}'
          identity: smokeIdentity.id
        }
      ]
    }
    template: {
      containers: [
        {
          name: 'smoke'
          image: 'mcr.microsoft.com/azurelinux/base/core:3.0'
          command: ['bash', '-c', loadTextContent('../tools/smoke/api-smoke.sh')]
          resources: { cpu: json('0.25'), memory: '0.5Gi' }
          env: [
            { name: 'API_URL', value: 'https://${names.apiName}.${internalDomain}' }
            { name: 'DEMO_PASSWORD', secretRef: names.secretNames.demoPassword }
          ]
        }
      ]
    }
  }
}
