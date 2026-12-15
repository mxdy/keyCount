#requires -Version 7.0
param(
    [Parameter(Mandatory=$true)][string]$Sdk
)
$ErrorActionPreference = 'Stop'
$sdk = [IO.Path]::GetFullPath($Sdk)
if (!(Test-Path -LiteralPath (Join-Path $sdk 'sdk.json') -PathType Leaf)) {
    throw "BrimDeckSdk must point to an extracted BrimDeck module SDK (sdk.json missing): $sdk"
}
$artifacts = Join-Path $PSScriptRoot '.build'
& dotnet msbuild (Join-Path $PSScriptRoot 'BrimDeck.KeyCount.csproj') -restore -t:GetModulePackage -p:Configuration=Release "-p:BrimDeckSdk=$sdk" "-p:ArtifactsPath=$artifacts" -nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet msbuild failed with exit code $LASTEXITCODE." }
$package = Join-Path $artifacts 'bin/BrimDeck.KeyCount/release/package/keycount'
$dist = Join-Path $PSScriptRoot 'dist/keycount'
New-Item -ItemType Directory -Force -Path $dist | Out-Null
Copy-Item -Path (Join-Path $package '*') -Destination $dist -Force
Write-Host "Packaged into $dist"
