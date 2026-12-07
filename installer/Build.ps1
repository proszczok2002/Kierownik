param([string]$Compiler, [string]$DotNet = 'dotnet')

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

$project = Join-Path $root 'src\Kierownik.csproj'
$publication = Join-Path $root 'build\publish'
$publishArgs = @('publish', $project, '-c', 'Release', '-r', 'win-x64', '--self-contained',
    '-p:PublishSingleFile=true',
    '-p:DebugType=None', '-p:DebugSymbols=false', '-o', $publication, '--nologo')
& $DotNet @publishArgs
if ($LASTEXITCODE -ne 0) { throw 'Nie udało się opublikować aplikacji.' }

$version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
$staging = Join-Path $root ('build\setup-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $staging | Out-Null
& $Compiler "/DBuildVersion=$version" "/O$staging" (Join-Path $PSScriptRoot 'Kierownik.iss')
if ($LASTEXITCODE -ne 0) { throw 'Nie udało się zbudować instalatora.' }

$builtInstaller = Join-Path $staging "Kierownik-$version-Setup-x64.exe"
$hash = Get-FileHash -LiteralPath $builtInstaller
New-Item -ItemType Directory -Force -Path (Join-Path $root 'dist') | Out-Null
$installer = Join-Path $root "dist\Kierownik-$version-Setup-x64.exe"
Copy-Item -LiteralPath $builtInstaller -Destination $installer -Force
"$($hash.Hash)  $([IO.Path]::GetFileName($installer))" |
    Set-Content -LiteralPath (Join-Path $root "dist\Kierownik-$version-Setup-x64.sha256") -Encoding ASCII
Get-FileHash -LiteralPath $installer
