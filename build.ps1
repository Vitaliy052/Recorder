param([switch]$Tests,[switch]$RebuildNative)
$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
$env:DOTNET_NOLOGO='1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_CLI_HOME=Join-Path $PWD '.tools'
if(Test-Path '.tools/sdk/dotnet.exe') { $env:PATH="$PWD\.tools\sdk;$env:PATH" }
if(!(Test-Path .tools)){ New-Item -ItemType Directory .tools | Out-Null }
$media=Join-Path $PWD '.tools/ffmpeg-7.1-essentials_build'
if(!(Test-Path "$media/bin/ffmpeg.exe")){
    $uri='https://github.com/GyanD/codexffmpeg/releases/download/7.1/ffmpeg-7.1-essentials_build.zip'
    Invoke-WebRequest $uri -OutFile .tools/v71.zip
    if((Get-FileHash .tools/v71.zip).Hash -ne 'FA7D4D7E795DB0E2503F49F105F46ED5852386F0CFDD819899BE3B65EBDE24FC'){throw 'FFmpeg checksum mismatch'}
    Expand-Archive -LiteralPath .tools/v71.zip -DestinationPath .tools
}
if($RebuildNative -or !(Test-Path .tools/VatagaNative.dll) -or ((Get-Item Native/Capture.cpp).LastWriteTimeUtc -gt (Get-Item .tools/VatagaNative.dll).LastWriteTimeUtc)){
    & .\Native\build.cmd
    if($LASTEXITCODE){throw 'Native build failed'}
}
if($Tests){
    dotnet run --project Tests -c Release
    if($LASTEXITCODE){throw 'Core tests failed'}
    dotnet run --project MediaTests -c Release
    if($LASTEXITCODE){throw 'Media tests failed'}
}
$out=Join-Path $PWD 'dist/Vataga Recorder 0.2'
dotnet publish App/VatagaRecorder.csproj -c Release --no-self-contained -o "$out" -p:DebugType=None
if($LASTEXITCODE){throw 'Publish failed'}
Copy-Item -LiteralPath "$media/bin/ffmpeg.exe","$media/bin/ffprobe.exe" -Destination $out
Copy-Item -LiteralPath "$media/LICENSE" -Destination "$out/FFmpeg-LICENSE.txt"
Copy-Item -LiteralPath "$media/README.txt" -Destination "$out/FFmpeg-README.txt"
Copy-Item -LiteralPath README.md -Destination "$out/README.txt"
Get-ChildItem -LiteralPath $out | Select-Object Name,Length
