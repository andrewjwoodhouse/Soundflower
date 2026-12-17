$ErrorActionPreference = 'Stop'

Write-Host "1/2 Publishing Soundflower (Release win-x64 single-file)..." -ForegroundColor Cyan
dotnet publish "$PSScriptRoot\Soundflower.csproj" -p:PublishProfile=FolderProfile

Write-Host "2/2 Building SoundflowerSetup.exe installer..." -ForegroundColor Cyan
dotnet publish "$PSScriptRoot\Installer\SoundflowerSetup.csproj" -p:PublishProfile=InstallerProfile

$outExe = Join-Path $PSScriptRoot "publish\SoundflowerSetup.exe"
$sizeKb = [Math]::Round((Get-Item $outExe).Length / 1KB, 1)
Write-Host "Done! Installer ready at: $outExe ($sizeKb KB)" -ForegroundColor Green

