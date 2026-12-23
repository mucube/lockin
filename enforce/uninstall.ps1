# Undoes install.ps1. Run from an administrator PowerShell.
$ErrorActionPreference = 'Stop'

$id = 'lock-in-7f3c9e21@study.local'
$policyKey = 'HKLM:\SOFTWARE\Policies\Mozilla\Firefox'
$installDir = Join-Path $env:ProgramFiles 'LockIn'

$user = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $user.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this from an administrator PowerShell.'
}

if (Test-Path $policyKey) {
    $current = Get-ItemProperty $policyKey
    if ($current.PSObject.Properties['ExtensionSettings']) {
        $extensions = ($current.ExtensionSettings -join "`n") | ConvertFrom-Json
        $extensions.PSObject.Properties.Remove($id)
        if (@($extensions.PSObject.Properties).Count) {
            $json = $extensions | ConvertTo-Json -Depth 10 -Compress
            New-ItemProperty $policyKey -Name ExtensionSettings -PropertyType MultiString -Value @($json) -Force | Out-Null
        } else {
            Remove-ItemProperty $policyKey -Name ExtensionSettings
        }
    }
    $record = Join-Path $installDir 'added-policies.txt'
    if (Test-Path $record) {
        foreach ($name in Get-Content $record) {
            Remove-ItemProperty $policyKey -Name $name -ErrorAction SilentlyContinue
        }
    }
}
foreach ($file in 'lockin.xpi', 'added-policies.txt') {
    $path = Join-Path $installDir $file
    if (Test-Path $path) { Remove-Item $path }
}
Write-Host 'Done. Restart Firefox, then remove Lock In from about:addons.'
