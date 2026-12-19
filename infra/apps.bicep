// The three apps and their alerts. Deployed after the migrate job has succeeded.

import * as names from 'names.bicep'

@description('Commit sha of the images to run.')
param imageTag string

param imageRegistry string = 'ghcr.io/fotislaz'

@description('Turns on the log alert rule, the only part of this deployment that costs money: about 0.55 EUR a month.')
param alertsEnabled bool = false

@description('Only X-Forwarded headers from this network are believed. It has to hold the ingress and the Web app replica, or the API stops at the address of the Web app. This range is an assumption: Microsoft lists it as reserved by Container Apps, but does not say that requests come from it. docs/deploy.md has the check for the first deploy.')
param trustedProxyNetwork string = '100.100.0.0/16'

param location string = resourceGroup().location

var internalDomain = 'internal.${environment.properties.defaultDomain}'
var apiUrl = 'https://${names.apiName}.${internalDomain}'
var fakeProviderHost = '${names.fakeProviderName}.${internalDomain}'
var resources = { cpu: json('0.25'), memory: '0.5Gi' }

// An app stops 5 minutes after its last request. One replica at most: the Web app keeps sessions in memory, and it also
// caps what an app that never sleeps can cost (ADR 0016).
var scale = { minReplicas: 0, maxReplicas: 1 }

// Liveness only, for all three. Readiness must not depend on SQL: with one replica there is nowhere else to send a
// request, and a replica taken out of rotation would turn the API's own 503 into the ingress's.
var probes = [
  { type: 'Startup', httpGet: { path: '/health/live', port: 8080 }, periodSeconds: 10, failureThreshold: 10 }
  { type: 'Liveness', httpGet: { path: '/health/live', port: 8080 }, periodSeconds: 30 }
  { type: 'Readiness', httpGet: { path: '/health/live', port: 8080 }, periodSeconds: 10 }
]

resource environment 'Microsoft.App/managedEnvironments@2025-01-01' existing = {
  name: names.environmentName
}

resource vault 'Microsoft.KeyVault/vaults@2024-11-01' existing = {
  name: names.vaultName(resourceGroup().id)
}

resource sqlServer 'Microsoft.Sql/servers@2023-08-01' existing = {
  name: names.sqlServerName(resourceGroup().id)
}

resource apiIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' existing = {
  name: names.apiName
}

resource fakeProviderIdentity 'Microsoft.ManagedIdentity/userAssignedIdentities@2024-11-30' existing = {
  name: names.fakeProviderName
}

resource workspace 'Microsoft.OperationalInsights/workspaces@2023-09-01' existing = {
  name: names.workspaceName
}

resource actionGroup 'Microsoft.Insights/actionGroups@2023-01-01' existing = {
  name: names.actionGroupName
}

resource api 'Microsoft.App/containerApps@2025-01-01' = {
  name: names.apiName
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${apiIdentity.id}': {} }
  }
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: { external: false, targetPort: 8080, allowInsecure: false }
      secrets: [
        {
          name: names.secretNames.jwtSigningKey
          keyVaultUrl: '${vault.properties.vaultUri}secrets/${names.secretNames.jwtSigningKey}'
          identity: apiIdentity.id
        }
        {
          name: names.secretNames.providerWebhookSecret
          keyVaultUrl: '${vault.properties.vaultUri}secrets/${names.secretNames.providerWebhookSecret}'
          identity: apiIdentity.id
        }
      ]
    }
    template: {
      scale: scale
      containers: [
        {
          name: 'api'
          image: '${imageRegistry}/payledger-api:${imageTag}'
          resources: resources
          probes: probes
          env: [
            { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
            {
              name: 'Database__ConnectionString'
              value: 'Server=tcp:${sqlServer.properties.fullyQualifiedDomainName},1433;Database=payledger;Authentication=Active Directory Managed Identity;User Id=${apiIdentity.properties.clientId};Encrypt=True;Connect Timeout=${names.sqlConnectTimeoutSeconds}'
            }
            { name: 'Jwt__SigningKey', secretRef: names.secretNames.jwtSigningKey }
            // The trailing slash matters: paths are resolved relative to it.
            { name: 'Provider__BaseUrl', value: 'https://${fakeProviderHost}/' }
            { name: 'Provider__WebhookSecret', secretRef: names.secretNames.providerWebhookSecret }
            // The FakeProvider's subscriber endpoint has a private address, which webhooks may not reach otherwise.
            { name: 'Webhooks__InsecureHostAllowlist__0', value: fakeProviderHost }
            { name: 'ReverseProxy__TrustedNetworks__0', value: trustedProxyNetwork }
          ]
        }
      ]
    }
  }
}

resource fakeProvider 'Microsoft.App/containerApps@2025-01-01' = {
  name: names.fakeProviderName
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: { '${fakeProviderIdentity.id}': {} }
  }
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: { external: false, targetPort: 8080, allowInsecure: false }
      secrets: [
        {
          name: names.secretNames.providerWebhookSecret
          keyVaultUrl: '${vault.properties.vaultUri}secrets/${names.secretNames.providerWebhookSecret}'
          identity: fakeProviderIdentity.id
        }
        {
          name: names.secretNames.subscriberSecret
          keyVaultUrl: '${vault.properties.vaultUri}secrets/${names.secretNames.subscriberSecret}'
          identity: fakeProviderIdentity.id
        }
      ]
    }
    template: {
      scale: scale
      containers: [
        {
          name: 'fakeprovider'
          image: '${imageRegistry}/payledger-fakeprovider:${imageTag}'
          resources: resources
          probes: probes
          env: [
            { name: 'Webhook__Url', value: '${apiUrl}/api/v1/webhooks/provider' }
            { name: 'Webhook__Secret', secretRef: names.secretNames.providerWebhookSecret }
            { name: 'Subscriber__Secret', secretRef: names.secretNames.subscriberSecret }
          ]
        }
      ]
    }
  }
}

// The only app with a public address. It has no identity and no secret.
resource web 'Microsoft.App/containerApps@2025-01-01' = {
  name: names.webName
  location: location
  properties: {
    environmentId: environment.id
    workloadProfileName: 'Consumption'
    configuration: {
      activeRevisionsMode: 'Single'
      ingress: { external: true, targetPort: 8080, allowInsecure: false }
    }
    template: {
      scale: scale
      containers: [
        {
          name: 'web'
          image: '${imageRegistry}/payledger-web:${imageTag}'
          resources: resources
          probes: probes
          env: [
            { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
            { name: 'Api__BaseUrl', value: apiUrl }
            // Longer than the API needs to start and then wait for a resuming database (ADR 0022).
            { name: 'Api__LoginTimeout', value: '00:03:00' }
            { name: 'ReverseProxy__TrustedNetworks__0', value: trustedProxyNetwork }
          ]
        }
      ]
    }
  }
}

// Free: the first 10 metric time series cost nothing.
resource serverErrors 'Microsoft.Insights/metricAlerts@2018-03-01' = [
  for (app, i) in [names.apiName, names.webName]: {
    name: '${app}-5xx'
    location: 'global'
    properties: {
      description: '${app} answered with a 5xx. See "5xx answers" in docs/runbook.md.'
      severity: 2
      enabled: true
      scopes: [i == 0 ? api.id : web.id]
      evaluationFrequency: 'PT5M'
      windowSize: 'PT5M'
      criteria: {
        'odata.type': 'Microsoft.Azure.Monitor.SingleResourceMultipleMetricCriteria'
        allOf: [
          {
            name: 'server errors'
            criterionType: 'StaticThresholdCriterion'
            metricNamespace: 'Microsoft.App/containerApps'
            metricName: 'Requests'
            dimensions: [{ name: 'statusCodeCategory', operator: 'Include', values: ['5xx'] }]
            timeAggregation: 'Total'
            operator: 'GreaterThan'
            threshold: 0
          }
        ]
      }
      actions: [{ actionGroupId: actionGroup.id }]
    }
  }
]

// Setting alertsEnabled back to false leaves an existing rule in place. docs/runbook.md has the command to delete it.
resource logAlerts 'Microsoft.Insights/scheduledQueryRules@2023-12-01' = if (alertsEnabled) {
  name: 'payledger-log-alerts'
  location: location
  kind: 'LogAlert'
  properties: {
    displayName: 'PayLedger outbox and deposits'
    description: 'One alert per name: dead-lettered deliveries, a growing outbox backlog, overdue deposits. See docs/runbook.md.'
    severity: 2
    enabled: true
    scopes: [workspace.id]
    evaluationFrequency: 'PT15M'
    windowSize: 'P1D'
    autoMitigate: true
    criteria: {
      allOf: [
        {
          query: loadTextContent('alerts.kql')
          timeAggregation: 'Count'
          operator: 'GreaterThan'
          threshold: 0
          dimensions: [{ name: 'AlertName', operator: 'Include', values: ['*'] }]
          failingPeriods: { numberOfEvaluationPeriods: 1, minFailingPeriodsToAlert: 1 }
        }
      ]
    }
    actions: { actionGroups: [actionGroup.id] }
  }
}

output webUrl string = 'https://${web.properties.configuration.ingress.fqdn}'
