#Requires -Version 7.5
# Keep all release API writes in the publish job. No token is embedded in Zancell.
. "$PSScriptRoot/Release.ps1"

function Invoke-ZancellGitHub([string]$Method, [string]$Endpoint, $Body, [string]$Upload, [string]$Download) {
    if ($env:GITHUB_REPOSITORY -cne 'euglenach/Zancell' -or !$env:GH_TOKEN) { throw 'Incorrect release repository or missing token' }
    $server = if ($Upload) { 'uploads.github.com' } else { 'api.github.com' }
    $options = @{
        Uri = "https://$server/repos/euglenach/Zancell/$Endpoint"
        Method = $Method
        Headers = @{
            Authorization = "Bearer $env:GH_TOKEN"
            Accept = if ($Download) { 'application/octet-stream' } else { 'application/vnd.github+json' }
            'X-GitHub-Api-Version' = '2026-03-10'
        }
        ErrorAction = 'Stop'
    }
    if ($Download) {
        Invoke-WebRequest @options -OutFile $Download
        return
    }
    if ($Upload) {
        $options.InFile = $Upload
        $options.ContentType = 'application/octet-stream'
    } elseif ($Body) {
        $options.ContentType = 'application/json; charset=utf-8'
        $options.Body = [Text.Encoding]::UTF8.GetBytes(($Body | ConvertTo-Json -Depth 6 -Compress))
    }
    Invoke-RestMethod @options
}

function Get-ZancellHistory([string]$Tag) {
    $version = Get-ZancellVersion $Tag
    $draft = $null
    $prior = $null
    for ($page = 1; ; $page++) {
        $batch = @(Invoke-ZancellGitHub GET "releases?per_page=100&page=$page" | ForEach-Object { $_ })
        foreach ($release in $batch) {
            if ($release.tag_name -ceq $Tag) {
                if (!$release.draft -or $release.prerelease -or $draft) { throw 'Tag is already published or reserved' }
                $draft = $release
            }
            if ($release.draft -or $release.prerelease) { continue }
            $old = Get-ZancellVersion $release.tag_name
            if ([version]$old -ge [version]$version) { throw 'The tag must be newer than every stable release' }
            if (!$prior -or [version]$old -gt [version]$prior.tag_name.Substring(1)) { $prior = $release }
        }
        if ($batch.Count -lt 100) { break }
    }
    return @{ Draft = $draft; Previous = $prior }
}

function Get-ZancellPrevious([string]$Tag, [string]$PublicKey, [string]$Output) {
    $previous = (Get-ZancellHistory $Tag).Previous
    if (!$previous) { Write-Output 'First stable release'; return }
    $version = Get-ZancellVersion $previous.tag_name
    $dir = (New-Item -ItemType Directory -Path $Output).FullName
    foreach ($name in 'releases.win.json','releases.win.json.sig',"Zancell.App-$version-full.nupkg") {
        $asset = @($previous.assets | Where-Object name -CEQ $name)
        if ($asset.Count -ne 1 -or $asset[0].state -ne 'uploaded') { throw "Missing baseline asset $name" }
        $file = Join-Path $dir $name
        Invoke-ZancellGitHub GET "releases/assets/$([long]$asset[0].id)" -Download $file
        if ($asset[0].digest -ne ('sha256:' + (Get-ZancellHash $file))) { throw "Baseline digest mismatch for $name" }
    }
    $feed = Read-ZancellFeed $dir $PublicKey 'Zancell.App' $version
    Assert-ZancellAsset $dir ($feed.Assets | Where-Object Type -CEQ 'Full')
    Write-Output "Verified baseline $version"
}

function Assert-ZancellDraft($Release, [string]$Tag, [string]$Text, $Files, [switch]$Complete) {
    if (!$Release.draft -or $Release.prerelease -or $Release.tag_name -cne $Tag -or
        $Release.name -cne "Zancell $Tag" -or $Release.body.ReplaceLineEndings() -cne $Text.ReplaceLineEndings()) {
        throw 'Refusing to change a published or unrelated release'
    }
    $seen = @{}
    foreach ($asset in $Release.assets) {
        $name = $asset.name
        if (!$Files.ContainsKey($name) -or $seen.ContainsKey($name) -or $name -cne $Files[$name].Name -or
            $asset.state -ne 'uploaded' -or $asset.size -ne $Files[$name].Length -or
            $asset.digest -ne ('sha256:' + (Get-ZancellHash $Files[$name].FullName))) {
            throw "Unexpected, incomplete or damaged draft asset $name"
        }
        $seen[$name] = $true
    }
    if ($Complete -and $seen.Count -ne $Files.Count) { throw 'Incomplete draft' }
}

function Publish-ZancellRelease([string]$Tag, [string]$Commit, [string]$PublicKey, [string]$Directory) {
    $version = Get-ZancellVersion $Tag
    $feed = Test-ZancellRelease $Directory $PublicKey 'Zancell.App' $version
    $history = Get-ZancellHistory $Tag
    $base = if ($history.Previous) { Get-ZancellVersion $history.Previous.tag_name } else { $null }
    if ($base -cne $feed.Zancell.BaseVersion) { throw 'Release baseline changed' }
    if ((Invoke-ZancellGitHub GET "commits/$Tag").sha -cne $Commit) { throw 'Tag no longer points to this build' }
    $text = $feed.Zancell.Notes.en
    if ($feed.Zancell.Notes.Contains('ja')) { $text += "`n`n---`n`n" + $feed.Zancell.Notes.ja }
    $files = @{}
    foreach ($file in Get-ChildItem -LiteralPath $Directory -File -Force) { $files.Add($file.Name, $file) }

    $draft = $history.Draft
    if (!$draft) {
        $draft = Invoke-ZancellGitHub POST 'releases' @{
            tag_name = $Tag; name = "Zancell $Tag"; body = $text; draft = $true; prerelease = $false
        }
    }
    Assert-ZancellDraft $draft $Tag $text $files
    $id = [long]$draft.id
    foreach ($file in $files.Values) {
        if (@($draft.assets | Where-Object name -CEQ $file.Name).Count) { continue }
        $name = [uri]::EscapeDataString($file.Name)
        [void](Invoke-ZancellGitHub POST "releases/$id/assets?name=$name" -Upload $file.FullName)
    }

    # Read the draft back from GitHub. Never publish based only on upload responses.
    $ready = Invoke-ZancellGitHub GET "releases/$id"
    Assert-ZancellDraft $ready $Tag $text $files -Complete
    if ((Invoke-ZancellGitHub GET "commits/$Tag").sha -cne $Commit) { throw 'Tag changed while uploading' }
    $final = Invoke-ZancellGitHub PATCH "releases/$id" @{ draft = $false; make_latest = 'true' }
    if ($final.draft -or $final.prerelease -or $final.tag_name -cne $Tag) { throw 'Unexpected publication result' }
    Write-Output "Published $Tag"
}
