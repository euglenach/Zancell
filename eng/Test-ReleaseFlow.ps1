#Requires -Version 7.5
# Run against a *copy* of a validated release. The network boundary is replaced
# inside this script; no GitHub credentials or server are needed.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Directory, [Parameter(Mandatory)][string]$PublicKey)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. "$PSScriptRoot/GitHubRelease.ps1"
function Assert-ZancellBlocked([scriptblock]$Action, [string]$Message) {
    try { [void](& $Action) }
    catch {
        if ($_.Exception.Message -notlike "*$Message*") { throw }
        return
    }
    throw "The following failure did not block publication: $Message"
}
foreach ($bad in '1.0.0','v1.2','V1.2.3','v01.2.3','v1.2.3-beta','v1.2.3+meta',"v1.2.3`n") {
    Assert-ZancellBlocked { Get-ZancellVersion $bad } 'stable vX.Y.Z'
}
Assert-ZancellBlocked { Get-ZancellVersion 'v1.2.65535' } 'out of range'
if (Get-ZancellVersion 'v2.1.0' | Where-Object { $_ -cne '2.1.0' }) { throw 'Valid tag failed' }
$release = Test-ZancellRelease $Directory $PublicKey 'Zancell.App'
$version = ($release.Assets | Where-Object Type -CEQ 'Full').Version
$tag = "v$version"
$commit = 'a' * 40
$base = $release.Zancell.BaseVersion
$work = (New-Item -ItemType Directory -Path (Join-Path $PSScriptRoot "../artifacts/flow-test-$([guid]::NewGuid().ToString('N'))")).FullName
$test = (New-Item -ItemType Directory -Path (Join-Path $work 'release')).FullName
foreach ($file in Get-ChildItem -LiteralPath $Directory -File) { Copy-Item -LiteralPath $file.FullName -Destination $test }
$notes = Join-Path $work 'notes.json'
[IO.File]::WriteAllText($notes, '{"ja":"変更点"}')
Assert-ZancellBlocked { Read-ZancellNotes $notes } 'English release notes'
[IO.File]::WriteAllText($notes, '{"en":"  "}')
Assert-ZancellBlocked { Read-ZancellNotes $notes } 'Invalid release notes'

# Use the real version, validation, draft creation, upload and publish logic.
# Only this in-process transport sees the fictitious remote state.
$remote = @{ Existing=$null; Fault=''; Published=0; Drafted=0; Uploads=0; Downloads=0 }
function Invoke-ZancellGitHub([string]$Method, [string]$Endpoint, $Body, [string]$Upload, [string]$Download) {
    if ($Method -eq 'GET' -and $Endpoint -like 'releases?per_page=*') {
        $batch = @()
        if ($remote.Existing) { $batch += $remote.Existing }
        if ($base) { $batch += @{tag_name="v$base"; prerelease=$false; draft=$false} }
        # Invoke-RestMethod returns one array object, including for an empty page.
        Write-Output -NoEnumerate $batch
        return
    }
    if ($Method -eq 'GET' -and $Endpoint -match '^releases/assets/([0-9]+)$' -and $Download) {
        $asset = $remote.Existing.assets | Where-Object id -EQ ([long]$Matches[1])
        if (!$asset -or $asset.name -cne (Split-Path -Leaf $Download)) { throw 'Wrong baseline download' }
        Copy-Item -LiteralPath (Join-Path $test $asset.name) -Destination $Download
        $remote.Downloads++
        return
    }
    if ($Method -eq 'GET' -and $Endpoint -eq "commits/$tag") {
        if ($remote.Fault -eq 'moved') { return @{ sha = 'b' * 40 } }
        return @{ sha = $commit }
    }
    if ($Method -eq 'POST' -and $Endpoint -eq 'releases') {
        if (!$Body.draft -or $remote.Existing) { throw 'Unexpected release creation' }
        $remote.Drafted++
        $remote.Existing = $Body + @{id=37;assets=@()}
        return $remote.Existing
    }
    if ($Method -eq 'POST' -and $Endpoint.StartsWith('releases/37/assets?name=')) {
        if ($remote.Fault -eq 'upload' -and $remote.Uploads -eq 1) { throw 'Simulated upload interruption' }
        $file = Get-Item -LiteralPath $Upload
        $remote.Existing.assets += @{id=100+$remote.Uploads; name=$file.Name; state='uploaded'; size=$file.Length; digest="sha256:$(Get-ZancellHash $Upload)"}
        $remote.Uploads++
        return
    }
    if ($Method -eq 'GET' -and $Endpoint -eq 'releases/37') {
        if ($remote.Fault -eq 'digest') { $remote.Existing.assets[0].digest = 'sha256:wrong' }
        if ($remote.Fault -eq 'missing') { $remote.Existing.assets = @() }
        return $remote.Existing
    }
    if ($Method -eq 'PATCH' -and $Endpoint -eq 'releases/37' -and !$Body.draft -and $remote.Existing.draft) {
        $remote.Published++
        $remote.Existing.draft = $false
        return $remote.Existing
    }
    throw "Unexpected GitHub call $Method $Endpoint"
}
function Invoke-ZancellPublicationTest { Publish-ZancellRelease $tag $commit $PublicKey $test }
if (!$base) {
    $unused = Join-Path $work 'first'
    [void](Get-ZancellPrevious $tag $PublicKey $unused)
    if ($remote.Downloads -or (Test-Path -LiteralPath $unused)) { throw 'First release used a baseline' }
}
foreach ($name in 'releases.win.json.sig', ($release.Assets | Where-Object Type -CEQ 'Full').FileName, 'Zancell.App-win-Setup.exe') {
    $path = Join-Path $test $name
    $contents = [IO.File]::ReadAllBytes($path)
    $index = [Math]::Min($contents.Length - 1, 8192)
    $contents[$index] = $contents[$index] -bxor 1
    [IO.File]::WriteAllBytes($path,$contents)
    if ($name.EndsWith('.sig')) { Assert-ZancellBlocked { Invoke-ZancellPublicationTest } 'Invalid update signature' }
    elseif ($name.EndsWith('.exe')) {
        Assert-ZancellBlocked { Assert-ZancellSigned $path $PublicKey } 'unexpected signature'
        Assert-ZancellBlocked { Invoke-ZancellPublicationTest } 'incorrect hash'
    } else { Assert-ZancellBlocked { Invoke-ZancellPublicationTest } 'Corrupt asset' }
    Copy-Item -LiteralPath (Join-Path $Directory $name) -Destination $test -Force
}
$remote.Fault='moved'
Assert-ZancellBlocked { Invoke-ZancellPublicationTest } 'Tag no longer points'
if ($remote.Drafted) { throw 'A bad build created a draft' }
foreach ($case in 'digest','missing','upload') {
    $remote.Existing = $null
    $remote.Uploads = 0
    $remote.Fault = $case
    $reason = switch ($case) { 'digest' { 'damaged draft' } 'missing' { 'Incomplete draft' } 'upload' { 'upload interruption' } }
    Assert-ZancellBlocked { Invoke-ZancellPublicationTest } $reason
    if ($remote.Published -or !$remote.Existing.draft) { throw 'Failed upload escaped the draft' }
}
$remote.Fault = ''
[void](Invoke-ZancellPublicationTest)
if ($remote.Published -ne 1 -or $remote.Uploads -ne (Get-ChildItem -LiteralPath $test -File).Count) {
    throw 'Retry did not safely reuse the partial draft'
}
Assert-ZancellBlocked { Invoke-ZancellPublicationTest } 'already published'
if ($remote.Published -ne 1) { throw 'Published assets were replaced' }
if ($tag -cne 'v65534.65534.65534') {
    $previous = Join-Path $work 'artifacts/previous'
    [void](Get-ZancellPrevious 'v65534.65534.65534' $PublicKey $previous)
    if ($remote.Downloads -ne 3) { throw 'Expected the signed feed and full package only' }
    ($remote.Existing.assets | Where-Object name -CEQ 'releases.win.json').digest = 'sha256:wrong'
    Assert-ZancellBlocked { Get-ZancellPrevious 'v65534.65534.65534' $PublicKey (Join-Path $work 'bad') } 'Baseline digest mismatch'
}
Write-Output 'Offline gates passed: tags, notes, signed files, draft contents, upload interruption, retry, immutable releases and baseline downloads'
