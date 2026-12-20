# Checks every flow in a seed file against a running DevEcho, with the same rules save, import and seeding use.
# Usage: ./validate-flows.ps1 -File ./flows.json -BaseUrl http://localhost:5080 [-AdminPath /admin]
param(
    [string] $File = "./flows.json",
    [string] $BaseUrl = "http://localhost:5080",
    [string] $AdminPath = "/admin"
)

$flows = @(Get-Content -Path $File -Raw | ConvertFrom-Json)
$failed = 0
foreach ($flow in $flows) {
    $body = $flow | ConvertTo-Json -Depth 64
    $result = Invoke-RestMethod -Method Post -Uri "$BaseUrl$AdminPath/api/flows/validate" -ContentType "application/json" -Body $body
    if ($result.valid) {
        Write-Host "OK    $($flow.method) $($flow.pathTemplate)  ($($flow.name))"
        continue
    }

    $failed++
    Write-Host "FAIL  $($flow.method) $($flow.pathTemplate)  ($($flow.name)): $($result.errorMessage)" -ForegroundColor Red
    foreach ($field in $result.errors.PSObject.Properties) {
        Write-Host "      $($field.Name): $($field.Value -join ' ')" -ForegroundColor Red
    }
}

if ($failed -gt 0) {
    exit 1
}
