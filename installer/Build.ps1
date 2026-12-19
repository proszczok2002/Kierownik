param([string]$Compiler, [string]$DotNet = 'dotnet', [string]$WorkDirectory)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if (-not $Compiler) {
    $localCompiler = Join-Path $root 'tools\inno\ISCC.exe'
    if (Test-Path -LiteralPath $localCompiler) {
        $Compiler = $localCompiler
    } else {
        $Compiler = (Get-Command ISCC.exe -ErrorAction Stop).Source
    }
}

& (Join-Path $PSScriptRoot 'Prepare-BotApi.ps1')

if (-not $WorkDirectory) { $WorkDirectory = Join-Path $root 'build' }
$staging = Join-Path ([IO.Path]::GetFullPath($WorkDirectory)) ('setup-' + [Guid]::NewGuid().ToString('N'))
$publication = Join-Path $staging 'publish'
New-Item -ItemType Directory -Force -Path $publication | Out-Null
$project = Join-Path $root 'src\Kierownik.csproj'
$publishArgs = @('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained',
    '--artifacts-path', (Join-Path $staging 'dotnet'),
    '-p:PublishSingleFile=true',
    '-p:DebugType=None', '-p:DebugSymbols=false', '-o', $publication, '--nologo')
& $DotNet @publishArgs
if ($LASTEXITCODE -ne 0) { throw 'Nie udało się opublikować aplikacji.' }

$version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
& $Compiler "/DBuildVersion=$version" "/DPayloadDir=$publication" "/O$staging" (Join-Path $PSScriptRoot 'Kierownik.iss')
if ($LASTEXITCODE -ne 0) { throw 'Nie udało się zbudować instalatora.' }

$builtInstaller = Join-Path $staging "Kierownik-$version-Setup-x64.exe"
$hash = Get-FileHash -LiteralPath $builtInstaller
New-Item -ItemType Directory -Force -Path (Join-Path $root 'dist') | Out-Null
$installer = Join-Path $root "dist\Kierownik-$version-Setup-x64.exe"
Copy-Item -LiteralPath $builtInstaller -Destination $installer -Force
"$($hash.Hash)  $([IO.Path]::GetFileName($installer))" |
    Set-Content -LiteralPath (Join-Path $root "dist\Kierownik-$version-Setup-x64.sha256") -Encoding ASCII
Get-FileHash -LiteralPath $installer
