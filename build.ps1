# Gera dist\QCY-Widget.exe e dist\QCY-Widget-Instalador.exe com o compilador C# que ja vem no Windows.
# Uso: powershell -ExecutionPolicy Bypass -File build.ps1
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$dist = "$here\dist"
$fx   = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$gac  = "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL"
New-Item -ItemType Directory -Force $dist | Out-Null
if (-not (Test-Path "$here\widget.ico")) { & "$here\icone.ps1" }

$wpf = "$fx\WPF\PresentationFramework.dll", "$fx\WPF\PresentationCore.dll", "$fx\WPF\WindowsBase.dll", "$fx\System.Xaml.dll",
       "$fx\WPF\UIAutomationTypes.dll"
$winrt = "$gac\System.Runtime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.dll",
         "$gac\System.Runtime.InteropServices.WindowsRuntime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.InteropServices.WindowsRuntime.dll",
         "$env:WINDIR\System32\WinMetadata\Windows.Foundation.winmd",
         "$env:WINDIR\System32\WinMetadata\Windows.Devices.winmd",
         "$env:WINDIR\System32\WinMetadata\Windows.Media.winmd",
         "$env:WINDIR\System32\WinMetadata\Windows.Storage.winmd"

function Build($out, $refs, $resources, $sources) {
    $a = @('/nologo', '/target:winexe', '/platform:x64', '/optimize+', "/out:$out", "/win32manifest:$here\app.manifest", "/win32icon:$here\widget.ico")
    $a += $refs | ForEach-Object { "/r:$_" }
    $a += $resources | ForEach-Object { "/resource:$_,$(Split-Path $_ -Leaf)" }
    $a += $sources | ForEach-Object { "$here\$_" }
    & "$fx\csc.exe" $a
    if ($LASTEXITCODE -ne 0) { throw "Falha ao compilar $out" }
}

Build "$dist\QCY-Widget.exe" ($wpf + $winrt + "$fx\System.Windows.Forms.dll" + "$fx\System.Drawing.dll") `
    @("$here\Widget.xaml", "$here\widget.ico") @('Widget.cs', 'QcyClient.cs', 'Som.cs', 'Ui.cs', 'Comum.cs')
Build "$dist\QCY-Widget-Instalador.exe" $wpf `
    @("$here\Instalador.xaml", "$here\widget.ico", "$dist\QCY-Widget.exe") @('Instalador.cs', 'Ui.cs', 'Comum.cs')

Get-ChildItem $dist\*.exe | Select-Object Name, @{ n = 'KB'; e = { [int]($_.Length / 1KB) } }
