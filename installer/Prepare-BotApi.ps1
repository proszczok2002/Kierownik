param([string]$Archive)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$runtime = Join-Path $root 'vendor\telegram-api'
$versionFile = Join-Path $runtime 'runtime-version.txt'
$version = '10.5.1'
$expectedHash = '5F6C433491A0124565739B0DB53137B6BD7035F18C04803D531354E017E7F50F'
$files = @('telegram-bot-api.exe', 'libcrypto-3-x64.dll', 'libssl-3-x64.dll', 'msvcp140.dll',
    'vcruntime140.dll', 'vcruntime140_1.dll', 'OpenSSL-LICENSE.txt', 'Telegram-TDLib-LICENSE.txt',
    'zlib-LICENSE.txt', 'runtime-id.txt', 'runtime-version.txt')

if (Test-Path -LiteralPath $runtime) {
    $missing = @($files | Where-Object { -not (Test-Path -LiteralPath (Join-Path $runtime $_) -PathType Leaf) })
    if ($missing.Count -eq 0 -and (Get-Content -LiteralPath $versionFile -Raw).Trim() -eq $version) { return }
    throw "Incomplete or incompatible Bot API package in $runtime. Move it away before preparing this version."
}

$work = Join-Path $root ('build\bot-api-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $work | Out-Null
if (-not $Archive) {
    $name = "telegram-bot-api-windows-x64-$version.zip"
    $Archive = Join-Path $work $name
    Invoke-WebRequest -UseBasicParsing -Uri "https://proszczok.pl/tgbot/$name" -OutFile $Archive
}

if ((Get-FileHash -LiteralPath $Archive -Algorithm SHA256).Hash -ne $expectedHash) {
    throw "Unexpected SHA-256 for $Archive."
}

$unpacked = Join-Path $work 'telegram-api'
Expand-Archive -LiteralPath $Archive -DestinationPath $unpacked
foreach ($file in $files) {
    if (-not (Test-Path -LiteralPath (Join-Path $unpacked $file) -PathType Leaf)) {
        throw "Missing file in the Bot API package: $file."
    }
}
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $runtime) | Out-Null
New-Item -ItemType Directory -Path $runtime | Out-Null
foreach ($file in $files) {
    Copy-Item -LiteralPath (Join-Path $unpacked $file) -Destination (Join-Path $runtime $file)
}
