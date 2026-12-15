@description('Azure region for enterprise demo deployment')
param location string = resourceGroup().location

@description('Base prefix for SyncDev resources')
param namePrefix string = 'syncdev'

@description('Container image registry login server (e.g. ghcr.io)')
param containerRegistry string = 'ghcr.io'

@description('Container image tag or digest')
param imageTag string = 'latest'

@secure()
@description('PostgreSQL connection string stored securely in deployment parameters/Key Vault')
param postgresConnectionString string

@description('Kafka/Event Hubs bootstrap server endpoint (SASL/SSL)')
param kafkaBootstrapServers string

@secure()
@description('Shared internal JWT signing key (minimum 32 bytes) for service-to-service gRPC auth')
param internalAuthKey string

resource logAnalytics 'Microsoft.OperationalInsights/workspaces@2023-09-01' = {
  name: '${namePrefix}-logs'
  location: location
  properties: {
    sku: {
      name: 'PerGB2018'
    }
    retentionInDays: 30
  }
}

resource containerAppEnv 'Microsoft.App/managedEnvironments@2024-03-01' = {
  name: '${namePrefix}-env'
  location: location
  properties: {
    appLogsConfiguration: {
      destination: 'log-analytics'
      logAnalyticsConfiguration: {
        customerId: logAnalytics.properties.customerId
        sharedKey: logAnalytics.listKeys().primarySharedKey
      }
    }
  }
}

resource executionApp 'Microsoft.App/containerApps@2024-03-01' = {
  name: '${namePrefix}-execution'
  location: location
  properties: {
    managedEnvironmentId: containerAppEnv.id
    configuration: {
      ingress: {
        external: false
        targetPort: 8080
        transport: 'http2'
      }
      secrets: [
        {
          name: 'syncdev-pg'
          value: postgresConnectionString
        }
        {
          name: 'internal-auth-key'
          value: internalAuthKey
        }
      ]
    }
    template: {
      containers: [
        {
          name: 'execution'
          image: '${containerRegistry}/${namePrefix}-execution:${imageTag}'
          env: [
            { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
            { name: 'Database__MigrateOnStartup', value: 'false' }
            { name: 'ConnectionStrings__syncdev', secretRef: 'syncdev-pg' }
            { name: 'Messaging__Transport', value: 'Kafka' }
            { name: 'Messaging__BootstrapServers', value: kafkaBootstrapServers }
            { name: 'Services__InternalAuthKey', secretRef: 'internal-auth-key' }
          ]
          resources: {
            cpu: json('0.5')
            memory: '1Gi'
          }
        }
      ]
      scale: {
        minReplicas: 1
        maxReplicas: 3
      }
    }
  }
}

resource gatewayApp 'Microsoft.App/containerApps@2024-03-01' = {
  name: '${namePrefix}-gateway'
  location: location
  properties: {
    managedEnvironmentId: containerAppEnv.id
    configuration: {
      ingress: {
        external: true
        targetPort: 8080
        transport: 'auto'
      }
      secrets: [
        {
          name: 'syncdev-pg'
          value: postgresConnectionString
        }
        {
          name: 'internal-auth-key'
          value: internalAuthKey
        }
      ]
    }
    template: {
      containers: [
        {
          name: 'gateway'
          image: '${containerRegistry}/${namePrefix}-gateway:${imageTag}'
          env: [
            { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
            { name: 'Database__MigrateOnStartup', value: 'false' }
            { name: 'ConnectionStrings__syncdev', secretRef: 'syncdev-pg' }
            { name: 'Messaging__Transport', value: 'Kafka' }
            { name: 'Messaging__BootstrapServers', value: kafkaBootstrapServers }
            { name: 'Services__ExecutionUrl', value: 'https://${executionApp.properties.configuration.ingress.fqdn}' }
            { name: 'Services__InternalAuthKey', secretRef: 'internal-auth-key' }
          ]
          resources: {
            cpu: json('0.5')
            memory: '1Gi'
          }
        }
      ]
      scale: {
        minReplicas: 1
        maxReplicas: 4
      }
    }
  }
}

output gatewayUrl string = 'https://${gatewayApp.properties.configuration.ingress.fqdn}'
