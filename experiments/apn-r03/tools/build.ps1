[CmdletBinding()]
param([switch]$Package, [switch]$Check, [switch]$Offline)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
Set-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
$version=(Get-Content -Raw -LiteralPath global.json | ConvertFrom-Json).sdk.version
$local=Join-Path $HOME ".apn-sdk\$version"
if(Test-Path -LiteralPath "$local\dotnet.exe"){
    $env:DOTNET_ROOT=$local
    $env:PATH="$local;$env:PATH"
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
if((dotnet --version) -ne $version){throw "Install SDK $version or run tools\bootstrap.ps1."}
function Assert-Exit([string]$name){ if($LASTEXITCODE -ne 0){throw "$name failed ($LASTEXITCODE)"} }

Push-Location web
try {
    $flags=@('ci','--ignore-scripts','--no-fund','--no-audit')
    if($Offline){$flags+='--offline'}
    npm.cmd @flags
    Assert-Exit 'npm ci'
    npm.cmd run build
    Assert-Exit 'TypeScript/Vite'
} finally {Pop-Location}
dotnet restore Apn.slnx --locked-mode
Assert-Exit 'dotnet restore'
dotnet build Apn.slnx --no-restore -c Release
Assert-Exit 'dotnet build'
dotnet run --project tests/Logic --no-build -c Release
Assert-Exit 'pure tests'
$desktop=Join-Path $pwd 'src\Desktop\bin\Release\net10.0-windows10.0.19041.0\win-x64'
if($Package){
    $id=Get-Date -Format 'yyyyMMdd-HHmmss'
    $out=Join-Path $pwd "artifacts\$id"
    $desktop=Join-Path $out 'APN'
    dotnet publish src/Desktop --no-restore --no-build -c Release -o $desktop
    Assert-Exit 'dotnet publish'
    Copy-Item -LiteralPath 'README.md','THIRD-PARTY.md' -Destination $desktop
    $licenses=New-Item -ItemType Directory -Path (Join-Path $desktop 'licenses')
    foreach($name in @('react','react-dom','scheduler','leaflet')){
        $license=Get-ChildItem -LiteralPath "web\node_modules\$name" -Filter 'LICENSE*' | Select-Object -First 1
        if($license){ Copy-Item -LiteralPath $license.FullName -Destination (Join-Path $licenses.FullName "$name.txt") }
    }
    $entries=Get-ChildItem -LiteralPath $desktop -File -Recurse | Sort-Object FullName | ForEach-Object {
        [PSCustomObject]@{path=$_.FullName.Substring($desktop.Length+1).Replace('\','/');sha256=(Get-FileHash -LiteralPath $_.FullName).Hash}
    }
    [ordered]@{name='APN';version='0.1.0';runtime='win-x64';sdk=$version;files=@($entries)} |
        ConvertTo-Json -Depth 4 | Set-Content (Join-Path $desktop 'manifest.json') -Encoding utf8
}
if($Check){
    $exe=Join-Path $desktop 'APN.exe'
    $p=Start-Process -FilePath $exe -ArgumentList '--check' -WindowStyle Hidden -PassThru -Wait
    if($p.ExitCode -ne 0){throw "APN --check failed ($($p.ExitCode))"}
    Write-Host 'APN --check: WebView2 + Leaflet handshake passed (no game capture or input)'
}
if($Package){
    $zip=Join-Path $out 'APN-0.1.0-win-x64.zip'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::CreateFromDirectory($desktop,$zip)
    $hash=(Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    "$hash  APN-0.1.0-win-x64.zip" | Set-Content "$zip.sha256" -Encoding ascii
    Write-Host "$zip  $hash"
}
