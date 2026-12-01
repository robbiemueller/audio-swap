$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
& $csc /nologo /target:winexe /optimize+ /out:"$PSScriptRoot\AudioSwap.exe" /r:System.Windows.Forms.dll /r:System.Drawing.dll "$PSScriptRoot\AudioSwap.cs"
