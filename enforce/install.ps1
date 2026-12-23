# Makes Lock In non-removable, using Firefox's enterprise policies.
# Run from an administrator PowerShell:
#   .\enforce\install.ps1 -Xpi .\lockin.xpi
param(
    [Parameter(Mandatory)] [string] $Xpi,
    # Leaves F12 and about:debugging available. They can be used to tamper with the extension.
    [switch] $KeepDevTools
)
$ErrorActionPreference = 'Stop'

$id = 'lock-in-7f3c9e21@study.local'
$policyKey = 'HKLM:\SOFTWARE\Policies\Mozilla\Firefox'
$installDir = Join-Path $env:ProgramFiles 'LockIn'

$user = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if (-not $user.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Run this from an administrator PowerShell.'
}

# Firefox refuses unsigned extensions, so check before changing anything.
$Xpi = (Resolve-Path -LiteralPath $Xpi).Path
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($Xpi)
$signed = @($zip.Entries | Where-Object { $_.FullName -match '^META-INF/(mozilla\.rsa|cose\.sig)$' }).Count -gt 0
$zip.Dispose()
if (-not $signed) { throw "$Xpi isn't signed by Mozilla. See 'Sign it' in README.md." }

New-Item -ItemType Directory -Force $installDir | Out-Null
$target = Join-Path $installDir 'lockin.xpi'
Copy-Item -LiteralPath $Xpi $target -Force

if (-not (Test-Path $policyKey)) { New-Item -Path $policyKey -Force | Out-Null }
$current = Get-ItemProperty $policyKey

# Keep settings for any other extension that is already managed.
$extensions = [pscustomobject]@{}
if ($current.PSObject.Properties['ExtensionSettings']) {
    $extensions = ($current.ExtensionSettings -join "`n") | ConvertFrom-Json
}
$extensions | Add-Member -Force -NotePropertyName $id -NotePropertyValue ([pscustomobject]@{
    installation_mode = 'force_installed'
    install_url       = ([Uri]$target).AbsoluteUri
    updates_disabled  = $true
    private_browsing  = $true
    default_area      = 'navbar'
})
$json = $extensions | ConvertTo-Json -Depth 10 -Compress
New-ItemProperty $policyKey -Name ExtensionSettings -PropertyType MultiString -Value @($json) -Force | Out-Null

$switches = @('BlockAboutConfig', 'BlockAboutProfiles', 'DisableSafeMode', 'DisableProfileRefresh')
if (-not $KeepDevTools) { $switches += 'DisableDeveloperTools' }

# Remember which switches were added here, so uninstall.ps1 removes only those.
$record = Join-Path $installDir 'added-policies.txt'
$added = @(if (Test-Path $record) { Get-Content $record })
foreach ($name in $switches) {
    if (-not $current.PSObject.Properties[$name]) {
        New-ItemProperty $policyKey -Name $name -PropertyType DWord -Value 1 | Out-Null
        $added += $name
    }
}
$added | Set-Content $record -Encoding ascii

Write-Host 'Done. Fully quit Firefox and reopen it. about:policies should list the new policies.'
