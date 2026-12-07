@description('Short name used in resource names')
param workload string = 'glennsite'

@description('Which environment this is: sandbox, dev or prod')
param environmentName string = 'sandbox'

param location string = resourceGroup().location

@description('Container image to run. Starts as a public sample, later our own image.')
param image string = 'mcr.microsoft.com/k8se/quickstart:latest'

@description('Port the container listens on. 80 for the sample, 8080 for our site.')
param targetPort int = 80

@description('Custom domain for this environment (for example glennhostetler.com), or empty for none.')
param customDomain string = ''

@description('Two-step switch. false: add the hostname unbound so Azure can issue its free certificate. true: bind the hostname to that certificate. Set true only after the certificate shows Succeeded.')
param bindCustomDomain bool = false

@description('Turn on the availability test: Azure checks the site from five regions every five minutes. Its response times feed the public status chart.')
param enableAvailabilityTest bool = false

var suffix = uniqueString(resourceGroup().id)

// Name of the free managed certificate, and its resource ID (built as text so the app can refer to
// it without creating a circular dependency: the certificate can only be requested after the app
// already has the hostname, and the bound hostname needs the certificate).
var certName = 'cert-${replace(customDomain, '.', '-')}'
var certId = resourceId('Microsoft.App/managedEnvironments/managedCertificates', 'cae-${workload}-${environmentName}', certName)
var registryName = 'acr${workload}${suffix}'

// Built-in Azure role: "AcrPull" (can pull images, nothing else).
var acrPullRoleId = '7f951dda-4ed3-4680-a7ca-43fe172d538d'

// Built-in Azure role: "Log Analytics Reader" (can run queries, cannot change anything or read keys).
var logAnalyticsReaderRoleId = '73c42c96-874c-492b-b04d-ab87d138a893'

// Where the availability test runs from, spread across the world so the response times differ.
// Names are Azure's "population tags": West US, East US, West Europe, Southeast Asia, Australia East.
var testLocations = [
  'us-ca-sjc-azr'
  'us-va-ash-azr'
  'emea-nl-ams-azr'
  'apac-sg-sin-azr'
  'emea-au-syd-edge'
]

// ---------- Registry ----------
resource registry 'Microsoft.ContainerRegistry/registries@2023-07-01' = {
  name: registryName
  location: location
  sku: {
    name: 'Basic'
  }
  properties: {
    adminUserEnabled: false
  }
}

// ---------- Logs ----------
resource logs 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: 'log-${workload}-${environmentName}'
  location: location
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
  }
}

// ---------- Application Insights ----------
// Workspace-based: results are stored in the Log Analytics workspace above (table
// AppAvailabilityResults), so there is no second data store and no second bill.
resource appInsights 'Microsoft.Insights/components@2020-02-02' = {
  name: 'appi-${workload}-${environmentName}'
  location: location
  kind: 'web'
  properties: {
    Application_Type: 'web'
    WorkspaceResourceId: logs.id
    IngestionMode: 'LogAnalytics'
  }
}

// Availability test, using the free "URL ping" kind (supported until September 2028; the newer
// "standard" kind is billed per run). It targets the app's own Azure address, which works even
// while the custom domain is switched off in DNS.
var testName = 'webtest-home-${workload}-${environmentName}'
resource availabilityTest 'Microsoft.Insights/webtests@2022-06-15' = if (enableAvailabilityTest) {
  name: testName
  location: location
  kind: 'ping'
  tags: {
    // Required: links the test to the Application Insights resource.
    'hidden-link:${appInsights.id}': 'Resource'
  }
  properties: {
    SyntheticMonitorId: testName
    Name: 'Home page'
    Enabled: true
    Kind: 'ping'
    Frequency: 300
    Timeout: 30
    RetryEnabled: true
    Locations: [for loc in testLocations: { Id: loc }]
    Configuration: {
      WebTest: '<WebTest Name="Home page" Enabled="True" Timeout="30" xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><Items><Request Method="GET" Version="1.1" Url="https://${app.properties.configuration.ingress.fqdn}/" ThinkTime="0" Timeout="30" ParseDependentRequests="False" FollowRedirects="True" RecordResult="True" Cache="False" ResponseTimeGoal="0" Encoding="utf-8" ExpectedHttpStatusCode="200" IgnoreHttpStatusCode="False" /></Items></WebTest>'
    }
  }
}

// ---------- Identity, and permission to pull from the registry ----------
resource identity 'Microsoft.ManagedIdentity/userAssignedIdentities@2023-01-31' = {
  name: 'id-${workload}-${environmentName}'
  location: location
}

resource acrPull 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: registry
  name: guid(registry.id, identity.id, acrPullRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', acrPullRoleId)
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// The app's identity may read (query) the logs, so the status page can fetch its numbers without
// any key or connection string.
resource logsReader 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
  scope: logs
  name: guid(logs.id, identity.id, logAnalyticsReaderRoleId)
  properties: {
    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', logAnalyticsReaderRoleId)
    principalId: identity.properties.principalId
    principalType: 'ServicePrincipal'
  }
}

// ---------- Container Apps environment ----------
resource environment 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: 'cae-${workload}-${environmentName}'
  location: location
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logs.properties.customerId
        sharedKey: logs.listKeys().primarySharedKey
      }
    }
  }
}

// ---------- The app ----------
resource app 'Microsoft.App/containerApps@2024-03-01' = {
  name: 'ca-${workload}-${environmentName}'
  location: location
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${identity.id}': {}
    }
  }
  properties: {
    managedEnvironmentId: environment.id
    configuration: {
      ingress: {
        external: true
        targetPort: targetPort
        customDomains: empty(customDomain) ? [] : [
          {
            name: customDomain
            bindingType: bindCustomDomain ? 'SniEnabled' : 'Disabled'
            certificateId: bindCustomDomain ? certId : null
          }
        ]
      }
      registries: [
        {
          server: registry.properties.loginServer
          identity: identity.id
        }
      ]
    }
    template: {
      containers: [
        {
          name: 'web'
          image: image
          resources: {
            cpu: json('0.25')
            memory: '0.5Gi'
          }
          // For the /api/status endpoint. Neither value is a secret: the workspace ID only says
          // which workspace to query, and the client ID only says which identity to sign in as.
          // Access itself comes from the Log Analytics Reader role assignment above.
          env: [
            {
              name: 'Status__WorkspaceId'
              value: logs.properties.customerId
            }
            {
              name: 'AZURE_CLIENT_ID'
              value: identity.properties.clientId
            }
          ]
        }
      ]
      scale: {
        minReplicas: 0
        maxReplicas: 2
      }
    }
  }
  dependsOn: [
    acrPull
  ]
}

// ---------- Free managed certificate for the custom domain ----------
// Requires DNS to be in place: an A record for the domain pointing at the environment's static IP,
// and an "asuid" TXT record holding the environment's verification code.
resource managedCert 'Microsoft.App/managedEnvironments/managedCertificates@2024-03-01' = if (!empty(customDomain)) {
  parent: environment
  name: certName
  location: location
  properties: {
    subjectName: customDomain
    domainControlValidation: 'HTTP'
  }
  dependsOn: [
    app
  ]
}

output registryName string = registry.name
output registryLoginServer string = registry.properties.loginServer
output appInsightsName string = appInsights.name
output appUrl string = 'https://${app.properties.configuration.ingress.fqdn}'
