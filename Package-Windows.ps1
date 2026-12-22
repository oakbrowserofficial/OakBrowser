# Run from PowerShell with the .NET 9 SDK on Windows x64.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$project = [xml](Get-Content OakBB.csproj -Raw)
$version = $project.Project.PropertyGroup.Version
$tools = Join-Path $PSScriptRoot 'obj\pack-tools'
$cli = Join-Path $tools 'vpk.exe'
$publish = Join-Path $PSScriptRoot "bin\publish\$version"
$release = Join-Path $PSScriptRoot "bin\releases\$version"
if (!(Test-Path $cli)) {
    dotnet tool install vpk --version 1.2.161 --tool-path $tools
    if ($LASTEXITCODE) { throw 'Could not install vpk' }
}
dotnet publish OakBB.csproj -c Release -o $publish -p:DebugType=None
if ($LASTEXITCODE) { throw 'Publish failed' }
& $cli pack --packId OakBrowser --packVersion $version --packTitle 'Oak Browser' --packDir $publish --mainExe OakBrowser.exe --icon assets\app.ico --outputDir $release --framework net9.0-x64-desktop --runtime win-x64 --noPortable --yes
if ($LASTEXITCODE) { throw 'Packaging failed' }
Compress-Archive "$release\OakBrowser-win-Setup.exe" "$release\OakBrowser-$version-Windows.zip" -Force
