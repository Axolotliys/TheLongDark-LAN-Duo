param([string]$Game, [string]$Cache, [switch]$RepairOnly)
$ErrorActionPreference = 'Stop'
if (!$Game) {
    $Game = (Read-Host 'Paste the full path to TheLongDark (folder with tld.exe)').Trim().Trim('"')
}
$Game = (Get-Item -LiteralPath $Game).FullName
if (!(Test-Path -LiteralPath (Join-Path $Game 'tld.exe') -PathType Leaf)) { throw 'Missing tld.exe' }
$version = Get-Content -LiteralPath (Join-Path $Game 'tld_Data\StreamingAssets\version.txt') -TotalCount 1
if ($version -notmatch '^2\.61\s+191146\b') { throw "Expected TLD 2.61 build 191146. Found $version" }
if (Get-Process -Name tld -ErrorAction SilentlyContinue) { throw 'Close the game before installation.' }
foreach ($name in @('Mods','MelonLoader','UserLibs','Plugins')) {
    $folder = Join-Path $Game $name
    if ((Test-Path -LiteralPath $folder) -and ((Get-Item -LiteralPath $folder).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Linked directory: $folder"
    }
}
if (Get-ChildItem -LiteralPath (Join-Path $Game 'Mods') -Filter 'SkyCoop*.dll' -ErrorAction SilentlyContinue) {
    throw 'SkyCoop already installed. Use a separate clean game folder.'
}
function Get-DuoDigest([string]$File) {
    $stream = [IO.File]::OpenRead($File)
    try {
        $algorithm = [Security.Cryptography.SHA256]::Create()
        try { return [BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-','') }
        finally { $algorithm.Dispose() }
    } finally { $stream.Dispose() }
}
function Confirm-FileHash([string]$File, [string]$Sha) {
    if ((Get-DuoDigest $File) -ne $Sha) { throw "SHA256 mismatch: $File" }
}
$proxyHash = '0CE7A4E530C7F83F172A2C44AED45EEDB3BDCF06B83760F143A0FBA6885FA929'
$oldProxy = Join-Path $Game 'version.dll'
$proxy = Join-Path $Game 'winhttp.dll'
$legacy = Test-Path -LiteralPath $oldProxy
if (Test-Path -LiteralPath $proxy) {
    Confirm-FileHash $proxy $proxyHash
    if ($legacy) { throw 'Both proxy names exist. Check the files before proceeding.' }
}
if ($legacy) { Confirm-FileHash $oldProxy $proxyHash }
function Set-LoaderName {
    if ($legacy) {
        Confirm-FileHash $oldProxy $proxyHash
        Rename-Item -LiteralPath $oldProxy -NewName 'winhttp.dll'
    }
    Confirm-FileHash $proxy $proxyHash
}
$duo = Join-Path $PSScriptRoot 'LanDuo.dll'
$duoHash = '1DB060B6218F6D6940846AEB1F8F447C5DE0C30FC5E1C71023309678E61204D1'
Confirm-FileHash $duo $duoHash
$previous = @('8A97C6DD400F5BEF62728978DC7C191404FEB7CD3D6D907230AF148BB788D614', 'CE3094A3A3478325BDCEBC5B13F75952DF646A6F1F5091ED2C214CD1BAB2C7BC', '777FB78ED153BE2045064EBDE439708B74A34E724760FD00F621988F2CD68153', 'FFFFBA64FF03955D05634474FFA916D64FAA4B38EEFA60EF9546AAE14E14FE33','54B1C394CB61829FBC672C7A523AA8A4D885C9D8FA67F87B35A6314886D5C18D', 'E2AEB444816E188EDE03028B1F98D27E5A3692F35834D298AE3EEA52B9D8E8BA',
              '2445A4979C75AFAB90B5E344FF89617CE40B603617856C97F702FD8B5C28B893',
              'C3F2CC34C9F2B4688ABF20C8CC4A4E4F802191C3837D96AD23FD9E7666788A65',
              '7412955FF98EC5FE1AEC591CA8CCD081A160603B3476F1F2C44AF88823AC836E',
              '1214D5607BC71B6DF979BCB4438FAB600AAF706AF10CD981B94A862D1D3CA045',
              '0126BED29D0F6A594A66E1C7DE45D8843E1E64F94A8B62C0D82F1F22EFE05A5A',
              'D92248205520EA4B255F7634C9A55D93A8D49916BB4116523C8B0DF55C40ED15',
              'BAA0BDE349E37D0049ACAE00E25476D5D8820CE122725DE91184F712E95A89F9',
              '4070B119A4356BE2C64FDA8293D159B6FADF9D25F74998863FA5FEE3E0CF9C09')
function Update-Duo([string]$target) {
    $oldHash = Get-DuoDigest $target
    if ($oldHash -eq $duoHash) { return }
    if ($previous -notcontains $oldHash) { throw "Unknown LAN Duo version: $target" }
    $pending = $target + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    [IO.File]::Copy($duo,$pending,$false)
    try {
        Confirm-FileHash $pending $duoHash
        Confirm-FileHash $target $oldHash
        [IO.File]::Replace($pending,$target,($pending + '.bak'))
        Confirm-FileHash $target $duoHash
        Remove-Item -LiteralPath ($pending + '.bak') -ErrorAction Continue
    } finally {
        if (Test-Path -LiteralPath $pending) { Remove-Item -LiteralPath $pending }
    }
}
if ($RepairOnly) {
    Confirm-FileHash (Join-Path $Game 'MelonLoader\net6\MelonLoader.dll') 'BDD43DC0F3893C208C95389B863AB61C967AE14204DA0DD8051647E754C8709B'
    Confirm-FileHash (Join-Path $Game 'Mods\TLDMultiplayer.dll') 'FC8ADB499475B826ECA114A6BF31ADA455EF206C12B9F47DF8101FBFEB1135FA'
    $target = Join-Path $Game 'Mods\LanDuo.dll'
    if (($previous + $duoHash) -notcontains (Get-DuoDigest $target)) { throw "Unknown LAN Duo version: $target" }
    Set-LoaderName
    Update-Duo $target
    Write-Host 'OK: LAN Duo 1.8.1-preview and winhttp.dll verified. Start the game using your usual multiplayer shortcut or Steam.'
    return
}
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('LanDuo-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($scratch)
if (!$Cache) { $Cache = $scratch }
$added = New-Object 'System.Collections.Generic.List[string]'
function Get-Dependency([string]$Name, [string]$Url, [string]$Sha) {
    $file = Join-Path $Cache $Name
    if (!(Test-Path -LiteralPath $file)) {
        Write-Host "Downloading $Name from GitHub..."
        $progressPreference = 'SilentlyContinue'
        Invoke-WebRequest -Uri $Url -OutFile $file -UseBasicParsing -TimeoutSec 300
    }
    Confirm-FileHash $file $Sha
    return $file
}
try {
    $upgrade = $null
    $setup = Get-Dependency 'TLDMultiplayer-Setup.exe' 'https://github.com/13bitdev/13bit-Multiplayer/releases/download/v1.1.2/TLDMultiplayer-Setup.exe' '7D4B13811336FC86FAB51FEF4CC9AE70F8B19B6520806A297716DE98B9F3601E'
    $loader = Get-Dependency 'ml.zip' 'https://github.com/LavaGang/MelonLoader/releases/download/v0.7.3/MelonLoader.x64.zip' '5B2B2F3D1CD42B59EC886C5BDC2663EDAE87A0097A4F4A8F58C0965A99DDA416'
    # The verified 1.1.2 Windows installer embeds payload.zip at this offset.
    $archive = Join-Path $scratch 'payload.zip'
    $bytes = New-Object byte[] 13456278
    [Array]::Copy([IO.File]::ReadAllBytes($setup),511612,$bytes,0,$bytes.Length)
    [IO.File]::WriteAllBytes($archive,$bytes)
    Confirm-FileHash $archive 'C6DF7A8F81EF96F1BAF2AFA3AEFEAC4A8BD93BA88A48B5C9B50CB888284D21EC'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $stage = Join-Path $scratch 'stage'
    $mod = Join-Path $scratch 'mod'
    [IO.Compression.ZipFile]::ExtractToDirectory($loader,$stage)
    Rename-Item -LiteralPath (Join-Path $stage 'version.dll') -NewName 'winhttp.dll'
    [IO.Compression.ZipFile]::ExtractToDirectory($archive,$mod)
    $mods = Join-Path $stage 'Mods'
    [void][IO.Directory]::CreateDirectory($mods)
    Copy-Item -LiteralPath $duo,(Join-Path $mod 'Mods\TLDMultiplayer.dll') -Destination $mods
    Get-ChildItem -LiteralPath (Join-Path $mod 'HelperMods') -File | Copy-Item -Destination $mods
    $plan = foreach ($source in Get-ChildItem -LiteralPath $stage -File -Recurse) {
        $relative = $source.FullName.Substring($stage.Length + 1)
        if ($legacy -and $relative -eq 'winhttp.dll') { continue }
        $dest = Join-Path $Game $relative
        $folder = Split-Path -Parent $dest
        while ($folder -ne $Game) {
            if (!$folder) { throw 'Invalid destination' }
            if ((Test-Path -LiteralPath $folder) -and ((Get-Item -LiteralPath $folder).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "Linked directory: $folder"
            }
            $folder = Split-Path -Parent $folder
        }
        $sha = Get-DuoDigest $source.FullName
        if ($relative -eq 'Mods\LanDuo.dll' -and (Test-Path -LiteralPath $dest) -and
            $previous -contains (Get-DuoDigest $dest)) {
            $upgrade = $dest
        } elseif (Test-Path -LiteralPath $dest) {
            Confirm-FileHash $dest $sha
        } else {
            [PSCustomObject]@{ Source=$source.FullName; Destination=$dest; Hash=$sha; Last=($relative -eq 'winhttp.dll') }
        }
    }
    foreach ($entry in $plan | Sort-Object Last) {
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $entry.Destination))
        [IO.File]::Copy($entry.Source,$entry.Destination,$false)
        $added.Add($entry.Destination)
        Confirm-FileHash $entry.Destination $entry.Hash
    }
    Set-LoaderName
    if ($upgrade) { Update-Duo $upgrade }
    Write-Host "LAN Duo 1.8.1-preview + 13bit 1.1.2 installed and verified. New files: $($added.Count)"
} catch {
    $added.Reverse()
    foreach ($file in $added) { Remove-Item -LiteralPath $file -ErrorAction Continue }
    throw
} finally {
    if ((Split-Path -Leaf $scratch) -match '^LanDuo-[a-f0-9]{32}$' -and
        [IO.Path]::GetFullPath((Split-Path -Parent $scratch)) -eq [IO.Path]::GetTempPath().TrimEnd('\')) {
        Remove-Item -LiteralPath $scratch -Recurse -Force
    }
}
