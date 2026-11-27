# 构建脚本：编译 QQ邮箱查看.exe（单文件 Windows 窗体程序）
# 依赖：.NET Framework 4.x（系统自带 C# 编译器）、WebView2 三个 DLL（见 README）

$ErrorActionPreference = 'Stop'
Set-Location -Path $PSScriptRoot

$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) {
    $csc = 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path $csc)) { throw '未找到 csc.exe，请先安装 .NET Framework 4.x' }

foreach ($dll in 'Microsoft.Web.WebView2.Core.dll', 'Microsoft.Web.WebView2.WinForms.dll', 'WebView2Loader.dll') {
    if (-not (Test-Path (Join-Path $PSScriptRoot $dll))) {
        throw "缺少依赖 $dll，请按 README「从源码构建」章节准备 WebView2 组件"
    }
}

& $csc /nologo /target:winexe /platform:anycpu /optimize+ `
    /win32icon:app.ico /win32manifest:app.manifest `
    /resource:ui.html,ui.html `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Security.dll `
    "/r:Microsoft.Web.WebView2.Core.dll" "/r:Microsoft.Web.WebView2.WinForms.dll" `
    /out:"QQ邮箱查看.exe" `
    App.cs Accounts.cs Cache.cs MailCore.cs Mime.cs Json.cs

if ($LASTEXITCODE -ne 0) { throw "编译失败，退出码 $LASTEXITCODE" }
Write-Host ("构建完成：QQ邮箱查看.exe ({0:N0} 字节)" -f (Get-Item 'QQ邮箱查看.exe').Length)
