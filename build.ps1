param([string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) { throw '.NET Framework 4.x compiler is required.' }
$out = Join-Path $PSScriptRoot 'dist\EreDeck-v0.8.3-win-x64'
New-Item -ItemType Directory -Path $out,(Join-Path $out 'patches') -Force | Out-Null
$native = Join-Path $PSScriptRoot 'native\KeyStateProbe.cs'
& $compiler /nologo /platform:x64 /target:exe /optimize+ "/out:$out\KeyStateProbe.exe" $native
if ($LASTEXITCODE -ne 0) { throw 'Native helper build failed' }
# Preserve the four entries required by older automatic updaters.
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'patches\keystate.cjs'),(Join-Path $PSScriptRoot 'patches\launcher-window.js') -Destination (Join-Path $out 'patches') -Force

$constants = @"
internal static class BuildInfo {
 internal const string BaseHash = "e0866e01bfe11435cb3acd36a8c963b888fc5cc9918817548844d49b311a98fb";

}
"@
[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'BuildInfo.cs'), $constants, [Text.UTF8Encoding]::new($false))
$sources = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' | ForEach-Object FullName)
& $compiler /nologo /platform:x64 /target:winexe /optimize+ "/win32icon:$PSScriptRoot\assets\eredeck.ico" "/resource:$PSScriptRoot\assets\eredeck.ico,EreDeck.ico" "/resource:$PSScriptRoot\LICENSE,Launcher.LICENSE" "/resource:$PSScriptRoot\THIRD_PARTY_NOTICES.md,Launcher.NOTICES" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Net.Http.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll "/out:$out\StartGame.exe" $sources
if ($LASTEXITCODE -ne 0) { throw 'Launcher build failed' }
# Documentation stays in the source tree. Legal text is embedded in About.
foreach ($file in @('README.md','LICENSE','THIRD_PARTY_NOTICES.md','CHANGELOG.md')) {
    $oldDocument=Join-Path $out $file
    if(Test-Path -LiteralPath $oldDocument) {Remove-Item -LiteralPath $oldDocument -Force}
}
$report = Join-Path $PSScriptRoot 'dist\self-test.txt'
$test = Start-Process -FilePath (Join-Path $out 'StartGame.exe') -ArgumentList @('--self-test', $report) -WindowStyle Hidden -PassThru -Wait
if ($test.ExitCode -ne 0) { Get-Content -LiteralPath $report; throw 'Launcher checks failed' }
Get-Content -LiteralPath $report
$zip = Join-Path $PSScriptRoot 'dist\EreDeck-v0.8.3-win-x64.zip'
Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip -Force
$hash = (Get-FileHash -LiteralPath $zip).Hash.ToLowerInvariant()
[IO.File]::WriteAllText((Join-Path $PSScriptRoot 'dist\SHA256SUMS.txt'), "$hash  EreDeck-v0.8.3-win-x64.zip`n", [Text.UTF8Encoding]::new($false))
Write-Output "Built: $zip"
