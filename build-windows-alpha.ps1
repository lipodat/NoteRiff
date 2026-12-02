#requires -Version 7.0
param(
    [string] $Version,
    [string] $CertificateThumbprint,
    [string] $SignToolPath,
    [string] $TimestampUrl = 'https://timestamp.digicert.com'
)

$ErrorActionPreference = 'Stop'
$repository = $PSScriptRoot
$project = Join-Path $repository 'src/Noteriff.App/Noteriff.App.csproj'
if (!$Version) {
    $androidProject = [xml][IO.File]::ReadAllText((Join-Path $repository 'src/Noteriff.Android/Noteriff.Android.csproj'))
    $Version = $androidProject.Project.PropertyGroup.ApplicationDisplayVersion
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    throw 'Set the release version to major.minor.patch.'
}

if ($CertificateThumbprint) {
    $CertificateThumbprint = $CertificateThumbprint -replace '\s', ''
    $certificate = Get-Item -LiteralPath "Cert:/CurrentUser/My/$CertificateThumbprint" -ErrorAction SilentlyContinue
    if (!$certificate -or !$certificate.HasPrivateKey) {
        throw 'The Windows signing certificate and its private key must be available in Cert:/CurrentUser/My.'
    }

    if (!$SignToolPath) {
        $SignToolPath = (Get-Command signtool.exe -ErrorAction SilentlyContinue).Source
    }
    if (!$SignToolPath) {
        $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits/10/bin'
        $SignToolPath = (Get-ChildItem -Path (Join-Path $kits '*/x64/signtool.exe') -ErrorAction SilentlyContinue |
            Sort-Object { [version]$_.Directory.Parent.Name } -Descending | Select-Object -First 1).FullName
    }
    if (!$SignToolPath -or !(Test-Path -LiteralPath $SignToolPath -PathType Leaf)) {
        throw 'Install Windows SDK SignTool or supply -SignToolPath to sign the EXE.'
    }
    $SignToolPath = (Resolve-Path -LiteralPath $SignToolPath).Path
}

$name = "Noteriff-Windows-alpha-$Version"
$buildRoot = Join-Path $repository 'src/Noteriff.App/bin/windows-releases'
$staging = Join-Path $buildRoot ([guid]::NewGuid().ToString('N'))
$publish = Join-Path $staging $name
$releases = Join-Path $repository 'releases'
$zip = Join-Path $releases "$name.zip"
$stagedZip = Join-Path $releases ".$([guid]::NewGuid().ToString('N')).zip"
$null = New-Item -ItemType Directory -Force -Path $staging, $releases

Push-Location -LiteralPath $repository
try {
    dotnet publish $project -c Release -r win-x64 --self-contained true "-p:Version=$Version" `
        '-p:DebugType=None' '-p:DebugSymbols=false' "-p:PathMap=$repository=/_/Noteriff" `
        --artifacts-path (Join-Path $staging 'artifacts') -o $publish
    if ($LASTEXITCODE -ne 0) { throw 'Windows publish failed.' }

    $exe = Join-Path $publish 'Noteriff.App.exe'
    if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw "Windows EXE not found: $exe" }
    if ($CertificateThumbprint) {
        & $SignToolPath sign /sha1 $CertificateThumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 $exe
        if ($LASTEXITCODE -ne 0) { throw 'Windows signing failed.' }
        & $SignToolPath verify /pa $exe
        if ($LASTEXITCODE -ne 0) { throw 'Windows signature verification failed.' }
    } else {
        Write-Warning 'Windows EXE is unsigned. Supply -CertificateThumbprint to sign it.'
    }

    [IO.Compression.ZipFile]::CreateFromDirectory($publish, $stagedZip, 'Optimal', $true)
    [IO.File]::Move($stagedZip, $zip, $true)
} finally {
    Pop-Location
    if (Test-Path -LiteralPath $stagedZip) { Remove-Item -LiteralPath $stagedZip }
    $resolvedStaging = (Resolve-Path -LiteralPath $staging).Path
    if ($resolvedStaging.StartsWith($buildRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -and
        $resolvedStaging -eq [IO.Path]::GetFullPath($staging)) {
        Remove-Item -LiteralPath $resolvedStaging -Recurse
    }
}

Write-Output $zip
