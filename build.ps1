param(
    [switch]$Test,
    [string]$OutputDirectory = $PSScriptRoot
)

$ErrorActionPreference = 'Stop'
$compiler = Join-Path ([Runtime.InteropServices.RuntimeEnvironment]::GetRuntimeDirectory()) 'csc.exe'
$output = [IO.Path]::GetFullPath($OutputDirectory)
New-Item -ItemType Directory -Force $output | Out-Null
$sources = @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' | ForEach-Object FullName)
$references = '/reference:System.Drawing.dll,System.Windows.Forms.dll,System.Runtime.Serialization.dll,System.Web.Extensions.dll,Microsoft.VisualBasic.dll'
$options = @('/nologo', '/warnaserror+', '/codepage:65001', '/optimize+', '/platform:anycpu')
$manifest = '/win32manifest:' + (Join-Path $PSScriptRoot 'src/app.manifest')
$icon = '/win32icon:' + (Join-Path $PSScriptRoot 'src/KeyVault.ico')

& $compiler @options $references $manifest $icon /target:winexe "/out:$output\KeyVault.exe" @sources
if ($LASTEXITCODE) { throw "Build failed ($LASTEXITCODE)." }

if ($Test) {
    $testExe = Join-Path $output 'KeyVault.Tests.exe'
    try {
        & $compiler @options $references $manifest $icon /target:exe /main:KeyVault.Tests "/out:$testExe" @sources (Join-Path $PSScriptRoot 'tests/Tests.cs')
        if ($LASTEXITCODE) { throw "Test build failed ($LASTEXITCODE)." }
        & $testExe
        if ($LASTEXITCODE) { throw "Tests failed ($LASTEXITCODE)." }
    } finally {
        if (Test-Path -LiteralPath $testExe) { Remove-Item -LiteralPath $testExe }
    }
}
