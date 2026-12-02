# Builds VideoScreensaver.scr with the C# compiler that ships with Windows.
$fw  = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$wpf = "$fw\WPF"
& "$fw\csc.exe" /nologo /target:winexe /optimize+ /out:"$PSScriptRoot\VideoScreensaver.scr" `
    /r:"$wpf\PresentationCore.dll" /r:"$wpf\PresentationFramework.dll" /r:"$wpf\WindowsBase.dll" `
    /r:"$fw\System.Xaml.dll" /r:System.Windows.Forms.dll /r:System.Drawing.dll `
    "$PSScriptRoot\VideoScreensaver.cs" "$PSScriptRoot\SettingsForm.cs"
