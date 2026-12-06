targetScope = 'subscription'

param resourceGroupName string
param functionAppName string
param storageAccountName string
param deploymentContainerName string
param applicationInsightsName string
param functionIdentityPrincipalId string
param deploymentPrincipalObjectId string
param budgetContactEmail string
param budgetStartDate string
param budgetEndDate string
param monthlyBudgetAmount int = 5

module access './rbac.bicep' = {
  name: 'nagi-resource-access'
  scope: resourceGroup(resourceGroupName)
  params: {
    functionAppName: functionAppName
    storageAccountName: storageAccountName
    deploymentContainerName: deploymentContainerName
    applicationInsightsName: applicationInsightsName
    functionIdentityPrincipalId: functionIdentityPrincipalId
    deploymentPrincipalObjectId: deploymentPrincipalObjectId
  }
}

resource monthlyBudget 'Microsoft.Consumption/budgets@2023-11-01' = {
  name: 'Nagi-monthly-cost-alert'
  properties: {
    category: 'Cost'
    amount: monthlyBudgetAmount
    timeGrain: 'Monthly'
    timePeriod: {
      startDate: budgetStartDate
      endDate: budgetEndDate
    }
    notifications: {
      Actual80Percent: {
        enabled: true
        operator: 'GreaterThan'
        threshold: 80
        thresholdType: 'Actual'
        contactEmails: [
          budgetContactEmail
        ]
      }
      Forecasted100Percent: {
        enabled: true
        operator: 'GreaterThan'
        threshold: 100
        thresholdType: 'Forecasted'
        contactEmails: [
          budgetContactEmail
        ]
      }
    }
  }
}
