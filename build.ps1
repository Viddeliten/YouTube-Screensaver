# Builds VideoScreensaver.scr with the C# compiler that ships with Windows.
$fw = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
& "$fw\csc.exe" /nologo /target:winexe /optimize+ /out:"$PSScriptRoot\VideoScreensaver.scr" `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll `
    "$PSScriptRoot\VideoScreensaver.cs" "$PSScriptRoot\SettingsForm.cs"