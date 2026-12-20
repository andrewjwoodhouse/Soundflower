param(
    [ValidateSet('win-x64', 'win-arm64', 'all')]
    [string]$Runtime = 'win-x64'
)

$ErrorActionPreference = 'Stop'

function Build-Target {
    param(
        [string]$Rid,
        [string]$AppProfile,
        [string]$InstallerProfile,
        [string]$OutExeRelative
    )

    Write-Host "1/2 Publishing Soundflower (Release $Rid single-file)..." -ForegroundColor Cyan
    dotnet publish "$PSScriptRoot\Soundflower.csproj" -p:PublishProfile=$AppProfile

    Write-Host "2/2 Building SoundflowerSetup.exe installer ($Rid)..." -ForegroundColor Cyan
    $staleBundle = Join-Path $PSScriptRoot "Installer\obj\Release\net10.0-windows\$Rid\singlefilehost\SoundflowerSetup.exe"
    if (Test-Path $staleBundle) { Remove-Item $staleBundle -Force }
    $outExe = Join-Path $PSScriptRoot $OutExeRelative
    if (Test-Path $outExe) { Remove-Item $outExe -Force }

    dotnet publish "$PSScriptRoot\Installer\SoundflowerSetup.csproj" -p:PublishProfile=$InstallerProfile

    $sizeKb = [Math]::Round((Get-Item $outExe).Length / 1KB, 1)
    Write-Host "Done! Installer ($Rid) ready at: $outExe ($sizeKb KB)" -ForegroundColor Green
}

if ($Runtime -eq 'win-x64' -or $Runtime -eq 'all') {
    Build-Target -Rid 'win-x64' -AppProfile 'FolderProfile' -InstallerProfile 'InstallerProfile' -OutExeRelative 'publish\SoundflowerSetup.exe'
}

if ($Runtime -eq 'win-arm64' -or $Runtime -eq 'all') {
    Build-Target -Rid 'win-arm64' -AppProfile 'FolderProfileArm64' -InstallerProfile 'InstallerProfileArm64' -OutExeRelative 'publish\win-arm64\SoundflowerSetup.exe'
}
