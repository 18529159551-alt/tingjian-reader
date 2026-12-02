param([string]$OutputPath)
$ErrorActionPreference='Stop'
$fx=Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
if(-not $OutputPath){$OutputPath=Join-Path $PSScriptRoot '听笺.exe'}
$sources=Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src') -Filter '*.cs' | Sort-Object Name | ForEach-Object FullName
$icon=Join-Path $PSScriptRoot 'assets/tingjian.ico'
& "$fx/csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /utf8output /codepage:65001 "/out:$OutputPath" "/win32icon:$icon" /r:System.Windows.Forms.dll /r:Microsoft.CSharp.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll "/r:$fx/WPF/UIAutomationClient.dll" "/r:$fx/WPF/UIAutomationTypes.dll" "/r:$fx/WPF/WindowsBase.dll" $sources
exit $LASTEXITCODE
