// Names shared by the three templates. Vault and SQL server names are global, so they end in a hash of the resource
// group's id.

@export()
var environmentName = 'payledger'

@export()
var apiName = 'payledger-api'

@export()
var webName = 'payledger-web'

@export()
var fakeProviderName = 'payledger-fakeprovider'

@export()
var migrateName = 'payledger-migrate'

@export()
var smokeName = 'payledger-smoke'

@export()
var workspaceName = 'payledger-logs'

@export()
var actionGroupName = 'payledger-email'

@export()
func vaultName(resourceGroupId string) string => 'payledger-${uniqueString(resourceGroupId)}'

@export()
func sqlServerName(resourceGroupId string) string => 'payledger-${uniqueString(resourceGroupId)}'

// The four secrets in the vault. bootstrap.sh creates them.
@export()
var secretNames = {
  jwtSigningKey: 'jwt-signing-key'
  providerWebhookSecret: 'provider-webhook-secret'
  subscriberSecret: 'subscriber-secret'
  demoPassword: 'demo-password'
}

// How long SqlClient keeps trying to open one connection. A paused free database answers its first query about 61
// seconds after the first try (two runs, docs/deploy.md), and this has to cover that one and a half times (ADR 0022).
@export()
var sqlConnectTimeoutSeconds = 100
