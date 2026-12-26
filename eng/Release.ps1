#Requires -Version 7.5
# Shared by the local packaging check and both jobs of the release workflow.
function Get-ZancellVersion([string]$Tag) {
    if ($Tag -cnotmatch '\Av(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\.(0|[1-9][0-9]{0,4})\z') {
        throw 'Expected a stable vX.Y.Z tag'
    }
    $version = [version]$Tag.Substring(1)
    if ([Math]::Max($version.Major, [Math]::Max($version.Minor, $version.Build)) -ge 65535) {
        throw 'Version is out of range for the Windows executables'
    }
    return $version.ToString(3)
}

function Get-ZancellHash([string]$Path) {
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}

function Get-ZancellPublicKey($Certificate) {
    return [Convert]::ToBase64String($Certificate.PublicKey.ExportSubjectPublicKeyInfo())
}

function Assert-ZancellSigned([string]$Path, [string]$PublicKey) {
    $sig = Get-AuthenticodeSignature -LiteralPath $Path
    # The private publisher is pinned to the build. Only tolerate CERT_E_UNTRUSTEDROOT,
    # never a different key, a hash mismatch, an expired cert or another unknown error.
    $untrusted = [ComponentModel.Win32Exception]::new(0x800B0109).Message.Trim()
    if (!$sig.SignerCertificate -or $sig.SignatureType -ne 'Authenticode' -or
        (Get-ZancellPublicKey $sig.SignerCertificate) -cne $PublicKey -or
        ($sig.Status -ne 'Valid' -and ($sig.Status -notin 'UnknownError','NotTrusted' -or
            $sig.StatusMessage.Trim() -cne $untrusted)) -or
        $sig.SignerCertificate.NotBefore -gt [datetime]::Now -or $sig.SignerCertificate.NotAfter -lt [datetime]::Now) {
        throw "Missing, damaged or unexpected signature on $Path"
    }
}

function Get-ZancellPackageContents([string]$Package) {
    $files = [ordered]@{}
    $zip = [IO.Compression.ZipFile]::OpenRead($Package)
    try {
        foreach ($entry in $zip.Entries) {
            $name = $entry.FullName
            if ($name -match '(^/|\\|:|//|/$|(^|/)\.\.?(/|$))' -or $files.Contains($name) -or
                $name.Length -gt 128 -or $files.Count -ge 64) {
                throw "Invalid package entry $name"
            }
            $stream = $entry.Open()
            try { $files.Add($name, (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash) }
            finally { $stream.Dispose() }
        }
    } finally { $zip.Dispose() }
    return $files
}

function Read-ZancellFeed([string]$Directory, [string]$PublicKey, [string]$PackageId, [string]$Version) {
    $index = Join-Path $Directory 'releases.win.json'
    $bytes = [IO.File]::ReadAllBytes($index)
    $signature = [IO.File]::ReadAllBytes("$index.sig")
    $key = [Security.Cryptography.RSA]::Create()
    try {
        $source = [Convert]::FromBase64String($PublicKey)
        $read = 0
        $key.ImportSubjectPublicKeyInfo($source, [ref]$read)
        if ($key.KeySize -lt 3072 -or $read -ne $source.Length -or $bytes.Length -gt 262144 -or
            !$key.VerifyData($bytes, $signature, [Security.Cryptography.HashAlgorithmName]::SHA256,
                [Security.Cryptography.RSASignaturePadding]::Pss)) { throw 'Invalid update signature' }
    } finally { $key.Dispose() }
    $feed = [Text.Encoding]::UTF8.GetString($bytes) | ConvertFrom-Json -AsHashtable -DateKind String
    $full = @($feed.Assets | Where-Object Type -CEQ 'Full')
    if ($full.Count -ne 1) { throw 'Expected exactly one full release' }
    $actual = Get-ZancellVersion ('v' + $full[0].Version)
    if ($Version -and $actual -cne $Version) { throw 'Feed version mismatch' }
    $delta = @($feed.Assets | Where-Object Type -CEQ 'Delta')
    if ($delta.Count -gt 1 -or $feed.Assets.Count -ne (1 + $delta.Count) -or
        [bool]$delta.Count -ne [bool]$feed.Zancell.BaseVersion) { throw 'Unexpected package list' }
    if ($delta.Count -and [version](Get-ZancellVersion ('v' + $feed.Zancell.BaseVersion)) -ge [version]$actual) {
        throw 'Invalid delta base'
    }
    foreach ($asset in $feed.Assets) {
        $expected = "$PackageId-$actual-$($asset.Type.ToLowerInvariant()).nupkg"
        if ($asset.PackageId -cne $PackageId -or $asset.Version -cne $actual -or $asset.FileName -cne $expected -or
            $asset.Size -le 0 -or $asset.Size -gt 256MB -or $asset.SHA256 -notmatch '^[0-9a-f]{64}$') { throw "Unexpected asset $expected" }
    }
    return $feed
}

function Assert-ZancellAsset([string]$Directory, $Asset) {
    $file = Get-Item -LiteralPath (Join-Path $Directory $Asset.FileName)
    if ($file.Length -ne $Asset.Size -or (Get-ZancellHash $file.FullName) -ne $Asset.SHA256) {
        throw "Corrupt asset $($file.Name)"
    }
}

function Read-ZancellNotes([string]$Path) {
    $notes = Get-Content -LiteralPath $Path -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable -DateKind String
    if ($notes -isnot [Collections.IDictionary] -or !$notes.Contains('en') -or $notes.Count -gt 16) {
        throw 'Plain text English release notes are required'
    }
    foreach ($key in $notes.Keys) {
        if ($key.Length -gt 128 -or $key -cnotmatch '^[a-z]{2,3}(-[A-Za-z0-9]{2,8})*$' -or $notes[$key] -isnot [string] -or
            [string]::IsNullOrWhiteSpace($notes[$key]) -or $notes[$key].Length -gt 4096) {
            throw "Invalid release notes for $key"
        }
    }
    return $notes
}

function Test-ZancellRelease([string]$Directory, [string]$PublicKey, [string]$PackageId, [string]$Version) {
    $feed = Read-ZancellFeed $Directory $PublicKey $PackageId $Version
    $expected = @('releases.win.json', 'releases.win.json.sig')
    foreach ($asset in $feed.Assets) {
        Assert-ZancellAsset $Directory $asset
        $expected += $asset.FileName
    }
    foreach ($artifact in 'Setup.exe','Portable.zip') {
        $file = "$PackageId-win-$artifact"
        if ((Get-ZancellHash (Join-Path $Directory $file)) -ne $feed.Zancell.Downloads[$file]) {
            throw "Unsigned download or incorrect hash for $file"
        }
        $expected += $file
    }
    Assert-ZancellSigned (Join-Path $Directory "$PackageId-win-Setup.exe") $PublicKey
    $actual = @(Get-ChildItem -LiteralPath $Directory -Force | ForEach-Object Name)
    if (Compare-Object $expected $actual -CaseSensitive) { throw 'Release file set differs from signed index' }
    return $feed
}
