$ErrorActionPreference = 'Stop'
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
Push-Location $PSScriptRoot
try {
    & "$fx\csc.exe" /nologo /codepage:65001 /resource:GlassMenu.xaml,GlassMenu.xaml /target:winexe /platform:x64 /out:Dock.exe /r:Microsoft.CSharp.dll /r:System.Drawing.dll /r:System.Xml.Linq.dll "/r:$fx\WPF\UIAutomationClient.dll" "/r:$fx\WPF\UIAutomationTypes.dll" "/r:$fx\WPF\WindowsBase.dll" "/r:$fx\WPF\PresentationCore.dll" "/r:$fx\WPF\PresentationFramework.dll" /r:System.Xaml.dll Dock.cs Desktop.cs TrayMenu.cs GlassShelf.cs
    if ($LASTEXITCODE) { throw 'Dock build failed' }
} finally { Pop-Location }





