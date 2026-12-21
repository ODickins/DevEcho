#!/usr/bin/env pwsh
#Requires -Version 7.3
<#
.SYNOPSIS
  helm lint (strict) and kubeconform validation of charts/devecho for every value combination that changes
  which objects render. The Singleton is checked against the Singleton Operator's own CRD, and the HTTPRoute
  against the Gateway API's standard-channel CRD.
.EXAMPLE
  ./build/lint-chart.ps1
#>
[CmdletBinding()]
param(
    [string] $KubernetesVersion = '1.33.0',
    # Where the Singleton CRD comes from (raw file in ODickins/SingletonOperator).
    [string] $SingletonCrdUrl = 'https://raw.githubusercontent.com/ODickins/SingletonOperator/main/charts/singleton-operator/templates/crd-singletons.yaml',
    # Where the HTTPRoute CRD comes from (Gateway API standard channel, pinned to a release).
    [string] $HttpRouteCrdUrl = 'https://raw.githubusercontent.com/kubernetes-sigs/gateway-api/v1.7.1/config/crd/standard/gateway.networking.k8s.io_httproutes.yaml'
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$chart = Join-Path $PSScriptRoot '..' 'charts' 'devecho'

foreach ($tool in 'helm', 'kubeconform', 'python3') {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { throw "$tool is not on PATH." }
}

$schemas = Join-Path ([IO.Path]::GetTempPath()) "devecho-schemas-$PID"
New-Item -ItemType Directory -Force -Path $schemas | Out-Null
$crd = Join-Path $schemas 'crd-singletons.yaml'
Invoke-WebRequest -Uri $SingletonCrdUrl -OutFile $crd
python3 (Join-Path $PSScriptRoot 'crd-to-schema.py') $crd $schemas | Out-Host
$routeCrd = Join-Path $schemas 'crd-httproutes.yaml'
Invoke-WebRequest -Uri $HttpRouteCrdUrl -OutFile $routeCrd
python3 (Join-Path $PSScriptRoot 'crd-to-schema.py') $routeCrd $schemas | Out-Host

$variants = [ordered]@{
    'defaults (StatefulSet)' = @()
    'singleton'              = @('--set', 'workload.kind=Singleton')
    'everything-on'          = @(
        '--set', 'workload.kind=Singleton',
        '--set', 'workload.singleton.nodeLossRecovery.enabled=true',
        '--set', 'persistence.storageClassName=fast',
        '--set', 'loadBalancer.enabled=true', '--set', 'loadBalancer.publicHost=devecho.example.test', '--set', 'loadBalancer.ports.smtp=25',
        '--set', 'ingress.enabled=true', '--set', 'ingress.className=nginx',
        '--set-json', 'ingress.tls=[{"secretName":"devecho-tls","hosts":["devecho.local"]}]',
        '--set', 'httpRoute.enabled=true',
        '--set-json', 'httpRoute.parentRefs=[{"name":"shared-gateway","namespace":"gateway-system","sectionName":"https"}]',
        '--set-json', 'httpRoute.hostnames=["devecho.example.test","*.devecho.example.test"]',
        '--set-json', 'httpRoute.annotations={"example.com/owner":"dev"}',
        '--set-json', 'httpRoute.rules=[{"name":"mocks","matches":[{"path":{"type":"PathPrefix","value":"/api"}},{"headers":[{"name":"x-env","value":"dev"}]}],"timeouts":{"request":"60s"}},{"filters":[{"type":"RequestHeaderModifier","requestHeaderModifier":{"set":[{"name":"x-via","value":"gateway"}]}}]}]',
        '--set-json', 'config.adminHosts=["devecho.example.test"]',
        '--set-json', 'config.httpProxy.allowedClients=["10.0.0.0/8"]',
        '--set-json', 'seed.flows=[{"name":"Hello","method":"GET","path":"/hello"}]',
        '--set-json', 'extraEnv=[{"name":"DevEcho__DiagnosticHeaders","value":"false"}]',
        '--set', 'networkPolicy.enabled=true',
        '--set-json', 'networkPolicy.from.http=[{"namespaceSelector":{"matchLabels":{"devecho-client":"true"}}}]',
        '--set', 'tmp.medium=Memory',
        '--set', 'openTelemetry.autoInstrumentation.enabled=true', '--set', 'openTelemetry.autoInstrumentation.instrumentation=observability/dotnet',
        '--set-json', 'podAnnotations={"example.com/owner":"dev"}',
        '--set', 'image.digest=sha256:0000000000000000000000000000000000000000000000000000000000000000')
    'statefulset-everything' = @(
        '--set', 'loadBalancer.enabled=true', '--set', 'loadBalancer.ports.http=0',
        '--set', 'ingress.enabled=true',
        '--set', 'httpRoute.enabled=true', '--set-json', 'httpRoute.parentRefs=[{"name":"gateway"}]',
        '--set', 'seed.existingConfigMap=my-flows',
        '--set', 'persistence.whenDeleted=Delete',
        '--set', 'openTelemetry.autoInstrumentation.enabled=true', '--set', 'openTelemetry.serviceName=mocks',
        '--set', 'networkPolicy.enabled=true', '--set', 'config.smtp.enabled=false')
    'everything-off'         = @(
        '--set', 'persistence.enabled=false',
        '--set', 'config.smtp.enabled=false', '--set', 'config.httpProxy.enabled=false',
        '--set', 'serviceAccount.create=false',
        '--set', 'probes.startup.enabled=false', '--set', 'probes.readiness.enabled=false', '--set', 'probes.liveness.enabled=false')
    'singleton-no-storage'   = @('--set', 'workload.kind=Singleton', '--set', 'persistence.enabled=false', '--set', 'config.adminPath=tools/')
}

foreach ($name in $variants.Keys) {
    $values = $variants[$name]
    Write-Host "==> helm lint --strict ($name)" -ForegroundColor Cyan
    helm lint $chart --strict --kube-version $KubernetesVersion @values | Out-Host

    Write-Host "==> helm template | kubeconform ($name)" -ForegroundColor Cyan
    helm template devecho $chart --namespace devecho --kube-version $KubernetesVersion @values |
        kubeconform -strict -summary -kubernetes-version $KubernetesVersion `
            -schema-location default `
            -schema-location (Join-Path $schemas '{{ .ResourceKind }}_{{ .ResourceAPIVersion }}.json') |
        Out-Host
}

# A wrong workload.kind must fail loudly, not render nothing.
Write-Host '==> workload.kind is checked' -ForegroundColor Cyan
$PSNativeCommandUseErrorActionPreference = $false
$out = helm template devecho $chart --kube-version $KubernetesVersion --set workload.kind=Deployment 2>&1
if ($LASTEXITCODE -eq 0) { throw 'workload.kind=Deployment rendered; it should fail.' }
if (-not ($out -match 'workload.kind must be StatefulSet or Singleton')) { throw "Unexpected error: $out" }

# httpRoute.enabled without a Gateway to attach to must fail too.
Write-Host '==> httpRoute.parentRefs is checked' -ForegroundColor Cyan
$out = helm template devecho $chart --kube-version $KubernetesVersion --set httpRoute.enabled=true 2>&1
if ($LASTEXITCODE -eq 0) { throw 'httpRoute.enabled without parentRefs rendered; it should fail.' }
if (-not ($out -match 'httpRoute.parentRefs must name at least one Gateway')) { throw "Unexpected error: $out" }
$PSNativeCommandUseErrorActionPreference = $true

Remove-Item -Recurse -Force $schemas
Write-Host 'Chart OK.' -ForegroundColor Green
# The expected failure above left LASTEXITCODE at 1; the GitHub Actions pwsh wrapper exits with it.
exit 0
