param([Parameter(Mandatory)][string]$Archive)
$ErrorActionPreference='Stop'
$Archive=(Resolve-Path -LiteralPath $Archive).Path
$expected=(Get-Content -LiteralPath "$Archive.sha256" -Raw).Split(' ')[0]
if((Get-FileHash -LiteralPath $Archive).Hash -ne $expected){throw "Invalid archive SHA256"}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip=[IO.Compression.ZipFile]::OpenRead($Archive)
$hash=[Security.Cryptography.SHA256]::Create()
try {
    $reader=[IO.StreamReader]::new($zip.GetEntry('manifest.json').Open())
    try {$manifest=$reader.ReadToEnd() | ConvertFrom-Json} finally {$reader.Dispose()}
    if($zip.Entries.Count -ne $manifest.files.Count+1){throw "Unexpected file count"}
    foreach($file in $manifest.files){
        $stream=$zip.GetEntry($file.path).Open()
        try {$actual=[BitConverter]::ToString($hash.ComputeHash($stream)).Replace('-','')}
        finally {$stream.Dispose()}
        if($actual -ne $file.sha256){throw "Invalid content: $($file.path)"}
    }
    Write-Host "Verified $($manifest.files.Count) payload entries and archive SHA256"
} finally {$hash.Dispose();$zip.Dispose()}
