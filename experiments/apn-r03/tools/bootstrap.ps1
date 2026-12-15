# Project-local developer SDK. No PATH persistence, installer, administrator
# privilege, registry change or machine-wide package installation.
$ErrorActionPreference='Stop'
$version='10.0.405'
$hash='0f6f74b00a3a610520f722ae54ef00fdd5039df797eae23f42ed705a0d7d156759ca4aedbf888f5039d60d75e9a547e330e03e3f73a567a06c519fb09237c282'
$sdk=Join-Path $HOME ".apn-sdk\$version"
if(Test-Path -LiteralPath "$sdk\dotnet.exe"){ & "$sdk\dotnet.exe" --version; return }
New-Item -ItemType Directory -Path $sdk -Force | Out-Null
$url="https://builds.dotnet.microsoft.com/dotnet/Sdk/$version/dotnet-sdk-$version-win-x64.zip"
$archive="$sdk.zip"
if(!(Test-Path -LiteralPath $archive)){
    curl.exe -fsSL --retry 2 $url -o $archive
    if($LASTEXITCODE -ne 0){throw 'SDK download failed'}
}
if((Get-FileHash -LiteralPath $archive -Algorithm SHA512).Hash -ne $hash){throw "SDK hash mismatch: $archive"}
tar.exe -xf $archive -C $sdk
if($LASTEXITCODE -ne 0){throw 'SDK unpack failed'}
& "$sdk\dotnet.exe" --version
