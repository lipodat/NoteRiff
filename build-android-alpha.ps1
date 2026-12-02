#requires -Version 7.0
param(
    [string] $AndroidSdk,
    [string] $JavaSdk,
    [string] $OutputPath = ''
)

$ErrorActionPreference = 'Stop'
$repository = $PSScriptRoot
$project = Join-Path $repository 'src/Noteriff.Android/Noteriff.Android.csproj'
$buildOutput = Join-Path $repository 'src/Noteriff.Android/bin/Release/net10.0-android36.0'
if (!$OutputPath) {
    $OutputPath = Join-Path $repository 'releases/Noteriff-Android-alpha.apk'
}
$OutputPath = [IO.Path]::GetFullPath($OutputPath)

if (!$AndroidSdk) {
    $AndroidSdk = @(
        $env:ANDROID_HOME
        $env:ANDROID_SDK_ROOT
        (Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Android/Sdk')
        (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Android/android-sdk')
    ) | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Container) } | Select-Object -First 1
}
if (!$AndroidSdk) { throw 'Set ANDROID_HOME or pass -AndroidSdk with the Android SDK path.' }

if (!$JavaSdk) {
    $programFiles = [Environment]::GetFolderPath('ProgramFiles')
    $javaCommand = Get-Command java.exe -CommandType Application -ErrorAction SilentlyContinue
    $JavaSdk = @(
        $env:JAVA_HOME
        if ($javaCommand) { Split-Path -Parent (Split-Path -Parent $javaCommand.Source) }
        (Join-Path $programFiles 'Android/Android Studio/jbr')
        Get-ChildItem -LiteralPath (Join-Path $programFiles 'Android/openjdk') -Directory -Filter 'jdk-21*' -ErrorAction SilentlyContinue |
            Sort-Object Name -Descending | Select-Object -ExpandProperty FullName
    ) | Where-Object { $_ -and (Test-Path -LiteralPath (Join-Path $_ 'bin/keytool.exe') -PathType Leaf) } | Select-Object -First 1
}
if (!$JavaSdk) { throw 'Set JAVA_HOME or pass -JavaSdk with the JDK path.' }

$java = Join-Path $JavaSdk 'bin/java.exe'
$keytool = Join-Path $JavaSdk 'bin/keytool.exe'
$signer = Join-Path $AndroidSdk 'build-tools/36.0.0/lib/apksigner.jar'
$zipalign = Join-Path $AndroidSdk 'build-tools/36.0.0/zipalign.exe'
$aapt = Join-Path $AndroidSdk 'build-tools/36.0.0/aapt.exe'
foreach ($tool in @($java, $keytool, $signer, $zipalign, $aapt)) {
    if (!(Test-Path -LiteralPath $tool -PathType Leaf)) {
        throw "Required Android build tool not found: $tool"
    }
}

$signingDir = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'NoteriffSigning'
$keystore = Join-Path $signingDir 'android-alpha.p12'
$passwordFile = Join-Path $signingDir 'android-alpha-password.dpapi'
if ((Test-Path -LiteralPath $keystore) -and !(Test-Path -LiteralPath $passwordFile)) {
    throw "Restore the signing password file before using the existing key: $keystore"
}

$null = New-Item -ItemType Directory -Force -Path $buildOutput
$releaseLock = [IO.File]::Open((Join-Path $buildOutput 'release.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
$stagedApk = $null
$stagedProject = $null
try {
    $projectText = [IO.File]::ReadAllText($project)
    $displayPattern = '(?<=<ApplicationDisplayVersion>)\d+\.\d+\.\d+(?=</ApplicationDisplayVersion>)'
    $codePattern = '(?<=<ApplicationVersion>)\d+(?=</ApplicationVersion>)'
    $displayMatches = [regex]::Matches($projectText, $displayPattern)
    $codeMatches = [regex]::Matches($projectText, $codePattern)
    if ($displayMatches.Count -ne 1 -or $codeMatches.Count -ne 1) {
        throw 'Set one numeric ApplicationDisplayVersion (major.minor.patch) and ApplicationVersion in the Android project.'
    }

    $currentVersion = [version] $displayMatches[0].Value
    $nextVersion = [version]::new($currentVersion.Major, $currentVersion.Minor, $currentVersion.Build + 1)
    $nextCode = [int] $codeMatches[0].Value + 1
    $updatedProject = [regex]::Replace($projectText, $displayPattern, $nextVersion.ToString())
    $updatedProject = [regex]::Replace($updatedProject, $codePattern, $nextCode.ToString())
    Write-Output "Building Noteriff $nextVersion (Android version code $nextCode)"

    Push-Location -LiteralPath $repository
    try {
        dotnet build $project -c Release -m:1 "-p:AndroidSdkDirectory=$AndroidSdk" "-p:JavaSdkDirectory=$JavaSdk" `
            "-p:ApplicationDisplayVersion=$nextVersion" "-p:ApplicationVersion=$nextCode" "-p:PathMap=$repository=/_/Noteriff"
        if ($LASTEXITCODE -ne 0) { throw 'Android build failed.' }
    } finally {
        Pop-Location
    }

    $unsigned = Join-Path $buildOutput 'com.noteriff.app.apk'
    if (!(Test-Path -LiteralPath $unsigned -PathType Leaf)) { throw "APK not found: $unsigned" }
    $aligned = Join-Path $buildOutput 'com.noteriff.app-aligned.apk'
    & $zipalign -f -P 16 4 $unsigned $aligned
    if ($LASTEXITCODE -ne 0) { throw 'Could not align the APK.' }

    $null = New-Item -ItemType Directory -Force -Path $signingDir
    if (!(Test-Path -LiteralPath $passwordFile)) {
        $password = ConvertTo-SecureString ([Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))) -AsPlainText -Force
        ConvertFrom-SecureString $password | Set-Content -LiteralPath $passwordFile -Encoding ascii
    }
    $password = ConvertTo-SecureString (Get-Content -LiteralPath $passwordFile -Raw).Trim()
    $env:NOTERIFF_ANDROID_SIGNING_PASSWORD = [Net.NetworkCredential]::new('', $password).Password
    try {
        if (!(Test-Path -LiteralPath $keystore)) {
            & $keytool -genkeypair -storetype PKCS12 -keyalg RSA -keysize 3072 -validity 10000 -dname 'CN=Noteriff Alpha' `
                -keystore $keystore -alias noteriff-alpha -storepass:env NOTERIFF_ANDROID_SIGNING_PASSWORD -noprompt
            if ($LASTEXITCODE -ne 0) { throw 'Could not generate the Noteriff signing key.' }
        }

        $outputDir = Split-Path -Parent $OutputPath
        $null = New-Item -ItemType Directory -Force -Path $outputDir
        $stagedApk = Join-Path $outputDir ".$([guid]::NewGuid().ToString('N')).apk"
        & $java -jar $signer sign --ks $keystore --ks-key-alias noteriff-alpha --v4-signing-enabled false `
            --ks-pass env:NOTERIFF_ANDROID_SIGNING_PASSWORD --out $stagedApk $aligned
        if ($LASTEXITCODE -ne 0) { throw 'Could not sign the APK.' }
    } finally {
        Remove-Item -LiteralPath Env:NOTERIFF_ANDROID_SIGNING_PASSWORD
    }

    & $java -jar $signer verify --verbose $stagedApk
    if ($LASTEXITCODE -ne 0) { throw 'APK signature verification failed.' }
    & $zipalign -c -P 16 4 $stagedApk
    if ($LASTEXITCODE -ne 0) { throw 'APK alignment verification failed.' }
    $metadata = & $aapt dump badging $stagedApk
    if ($LASTEXITCODE -ne 0 -or -not ($metadata | Select-String -SimpleMatch "versionCode='$nextCode' versionName='$nextVersion'")) {
        throw "The signed APK does not contain version $nextVersion with version code $nextCode."
    }

    if ([IO.File]::ReadAllText($project) -cne $projectText) {
        throw 'The Android project changed during the release build. Run the script again.'
    }
    $stagedProject = "$project.$([guid]::NewGuid().ToString('N')).tmp"
    [IO.File]::WriteAllText($stagedProject, $updatedProject)
    [IO.File]::Move($stagedProject, $project, $true)
    try {
        [IO.File]::Move($stagedApk, $OutputPath, $true)
    } catch {
        [IO.File]::WriteAllText($stagedProject, $projectText)
        [IO.File]::Move($stagedProject, $project, $true)
        throw
    }
} finally {
    $releaseLock.Dispose()
    foreach ($stagedFile in @($stagedApk, $stagedProject)) {
        if ($stagedFile -and (Test-Path -LiteralPath $stagedFile)) {
            Remove-Item -LiteralPath $stagedFile
        }
    }
}

Write-Output $OutputPath
