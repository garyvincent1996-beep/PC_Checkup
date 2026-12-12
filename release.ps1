# Prepares a new version for everyone who has PC Checkup, and publishes it when asked.
#
#   .\release.ps1 -CreateKey                       Once ever: makes the signing key.
#   .\release.ps1 -Notes "What's new, in plain words."           Builds, tests, and signs into release\.
#   .\release.ps1 -Notes "What's new, in plain words." -Publish  Also puts it on GitHub. Installed copies find it within a day.
#
# Before a release, raise the version in src\Core\AppInfo.cs and app.manifest, then commit and push.
[CmdletBinding(DefaultParameterSetName = 'Release')]
param(
    [Parameter(ParameterSetName = 'Key', Mandatory)][switch]$CreateKey,
    [Parameter(ParameterSetName = 'Release', Mandatory)][ValidateLength(1, 500)][string]$Notes,
    [Parameter(ParameterSetName = 'Release')][switch]$Publish,
    # Keep this file private and backed up. Without it, installed copies can't be updated.
    [string]$KeyPath = (Join-Path $env:USERPROFILE '.pccheckup-signing\update-key.xml')
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$repo = 'garyvincent1996-beep/PC_Checkup'
$editions = @('Personal') # Only what may be public. A published .exe can easily be turned back into readable source.
$utf8 = New-Object Text.UTF8Encoding $false

if ($CreateKey) {
    if (Test-Path -LiteralPath $KeyPath) { throw "A signing key already exists at $KeyPath. Replacing it would cut off every installed copy from updates." }
    $folder = Split-Path $KeyPath
    New-Item -ItemType Directory -Force $folder | Out-Null
    # Only this Windows account may read it.
    $me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    & icacls $folder /inheritance:r /grant:r "*${me}:(OI)(CI)F" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not protect the key folder' }

    $rsa = New-Object Security.Cryptography.RSACryptoServiceProvider 3072
    $rsa.PersistKeyInCsp = $false
    [IO.File]::WriteAllText($KeyPath, $rsa.ToXmlString($true), $utf8)
    $code = @"
namespace PCCheckup.Core
{
    /// <summary>
    /// The public half of the update signing key, made by release.ps1 -CreateKey. It's safe to share.
    /// Changing it cuts off every installed copy from updates.
    /// </summary>
    public static class UpdateKey
    {
        public const string Public = "$($rsa.ToXmlString($false))";
    }
}

"@
    [IO.File]::WriteAllText((Join-Path $root 'src\Core\UpdateKey.cs'), $code.Replace("`r`n", "`n"), $utf8)
    $rsa.Dispose()
    Write-Host "Made the signing key: $KeyPath"
    Write-Host 'Back it up somewhere private, such as a password manager. Never put it in this folder or on GitHub.'
    return
}

if (-not (Test-Path -LiteralPath $KeyPath)) { throw "No signing key at $KeyPath. Restore it from your backup." }
$source = [IO.File]::ReadAllText((Join-Path $root 'src\Core\AppInfo.cs'))
if ($source -notmatch 'const string Version = "(\d+\.\d+\.\d+)"') { throw 'No version found in AppInfo.cs' }
$version = $Matches[1]
$tag = "v$version"

if ($Publish) {
    # What's published must be exactly what's on GitHub. The build rewrites dist and build, so they don't count.
    if (& git -C $root status --porcelain -- . ':!dist' ':!build') { throw 'Commit your changes before publishing.' }
    & git -C $root fetch --quiet origin main
    if ($LASTEXITCODE -ne 0) { throw 'Could not reach GitHub' }
    $commit = & git -C $root rev-parse HEAD
    if ($commit -ne (& git -C $root rev-parse origin/main)) { throw 'Push your commits to main before publishing.' }
    $existing = @(& gh release list --repo $repo --limit 200 --json tagName --jq '.[].tagName')
    if ($LASTEXITCODE -ne 0) { throw 'Could not list the GitHub releases' }
    if ($existing -contains $tag) { throw "$tag is already published. Raise the version first." }
}

& (Join-Path $root 'build.ps1')

$out = Join-Path $root 'release'
if (Test-Path -LiteralPath $out) { Remove-Item -LiteralPath $out -Recurse -Force }
New-Item -ItemType Directory -Force $out | Out-Null
$rsa = New-Object Security.Cryptography.RSACryptoServiceProvider
$rsa.PersistKeyInCsp = $false
$rsa.FromXmlString([IO.File]::ReadAllText($KeyPath))
$files = foreach ($name in $editions) {
    $exe = Join-Path $out "PCCheckup-$name.exe"
    Copy-Item (Join-Path $root "dist\PCCheckup-$name.exe") $exe -Force
    $payload = $utf8.GetBytes(([ordered]@{
        edition = $name
        version = $version
        sha256  = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash
        size    = (Get-Item -LiteralPath $exe).Length
        notes   = $Notes
    } | ConvertTo-Json -Compress))
    $info = Join-Path $out "update-$name.json"
    $signed = [ordered]@{ payload = [Convert]::ToBase64String($payload); signature = [Convert]::ToBase64String($rsa.SignData($payload, 'SHA256')) }
    [IO.File]::WriteAllText($info, ($signed | ConvertTo-Json), $utf8)

    # Check it the way an installed copy will, with the key built into the app.
    & (Join-Path $root "build\PCCheckup.Tests-$name.exe") --check-release $info $exe | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "An installed $name copy would refuse this release" }
    $exe
    $info
}
$rsa.Dispose()
Write-Host "Ready in ${out}: $tag, $($editions -join ' and ')"

if (-not $Publish) {
    Write-Host 'Nothing has been published. Add -Publish to put it on GitHub.'
    return
}
$notesFile = Join-Path $out 'notes.txt'
[IO.File]::WriteAllText($notesFile, $Notes, $utf8)
& gh release create $tag @files --repo $repo --target $commit --title "PC Checkup $version $($editions -join ' and ')" --notes-file $notesFile --latest
if ($LASTEXITCODE -ne 0) { throw 'Publishing did not finish. Check the releases page on GitHub.' }
Write-Host "Published $tag. Installed copies will find it within a day."
