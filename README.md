# QQMailHub

一个轻量的 Windows QQ 邮箱只读客户端：单文件 exe 启动，三栏界面，全程只用 IMAP 拉取，**不会把你的邮件标记为已读**。

A lightweight read-only QQ Mail viewer for Windows. Single exe, three-pane UI, plain IMAP with `BODY.PEEK[]` so nothing is ever marked as read on the server.

[下载 v1.0.0（Windows x64）](https://github.com/yzjdev/QQMailHub/raw/main/dist/QQMailHub-v1.0.0-win-x64.zip)

## 定位与取舍

QQMailHub 面向一个明确的使用场景：在桌面端翻看 QQ 邮箱的收件箱，同时让读信这个动作不改变服务端状态。

- 拉取统一使用 `BODY.PEEK[]`，不写回 `\Seen`，服务端的未读状态保持不变
- 正文首次拉取后落盘缓存，离线可继续浏览已看过的邮件
- 不做自动刷新、后台轮询与托盘常驻，拉取时机由用户决定（「刷新」或「加载更多」）
- IMAP 与 MIME 解析自行实现，不引入第三方邮件库；运行时依赖仅为 .NET Framework 与系统 WebView2，单文件 exe 约 80 KB

## 截图

三栏布局，账号 / 邮件列表 / 正文各自独立滚动：

![主界面](docs/screenshots/overview.png)

添加账号只需 QQ 邮箱地址 + 网页版生成的授权码：

![添加账号](docs/screenshots/add-account.png)

> 截图为演示环境：账号为 `demo.one@qq.com` 这类虚构别名，头像不加载真实图片，邮件与授权码均为合成内容。

## 功能

**账号**
- 多账号并存，点击账号即切换，账号栏显示真实 QQ 头像与上次登录时间
- 支持 `@qq.com` 与 `@foxmail.com`
- 授权码经 Windows DPAPI（当前用户作用域）加密后落盘，明文不落地

**邮件列表**
- 分页加载，每页 20 封，点「刷新」拉最新一页、点「加载更多」往更早翻
- 未读圆点、发件人、主题、日期一屏显示
- 点击邮件即标记为已读的**只是本地缓存状态**，不写回服务器

![邮件列表](docs/screenshots/inbox.png)

**正文**
- 富文本按原样式渲染（WebView2 承载），图片、表格自动适配宽度，超宽内容等比缩放而不是出横向滚动条
- 内嵌图片（`cid:` 引用）自动转成 `data:` 内联，不再裂图
- 正文渲染前剔除 `script` / `iframe` / `object` 与 `on*` 事件属性，邮件里的代码不会在本地执行
- 附件以标签形式列出（当前不支持下载）

![正文渲染](docs/screenshots/reader.png)

## 快速开始

1. 下载 [发布包](https://github.com/yzjdev/QQMailHub/raw/main/dist/QQMailHub-v1.0.0-win-x64.zip)，解压到任意可写目录（不要放在 `Program Files`）
2. 双击 `QQ邮箱查看.exe`
3. 在 QQ 邮箱网页版「设置 → 账号 → IMAP/SMTP 服务」开启服务并生成授权码
4. 点「+ 添加」，填入邮箱地址与授权码

首次运行会把配置与缓存写到 exe 同目录的 `maildata\`：

```
maildata\
├─ accounts.json          账号与加密后的授权码
└─ cache\<邮箱>\
   ├─ index.json          邮件索引（uid / 主题 / 发件人 / 日期）
   └─ body\<uid>.json     解析后的正文缓存
```

整个目录可直接复制迁移或删除重建，程序不做任何系统级安装。

## 从源码构建

需要：

- Windows + .NET Framework 4.x（系统自带 `csc.exe` 即可，无需 Visual Studio）
- WebView2 运行时（Win10/11 一般已随 Edge 安装；否则装 [Evergreen Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)）
- WebView2 的三个 DLL，取自 NuGet 包 [`Microsoft.Web.WebView2`](https://www.nuget.org/packages/Microsoft.Web.WebView2)：
  - `Microsoft.Web.WebView2.Core.dll`、`Microsoft.Web.WebView2.WinForms.dll`（`lib/` 下）
  - `WebView2Loader.dll`（`runtimes/win-x64/native/` 下；32 位系统取 `win-x86`）

把这四个文件（含 `WebView2Loader.dll`）放到源码根目录，然后：

```powershell
pwsh -File .\build.ps1
```

脚本等价于直接调编译器：

```powershell
& 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe' /nologo /target:winexe /platform:anycpu /optimize+ `
  /win32icon:app.ico /win32manifest:app.manifest /resource:ui.html,ui.html `
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Security.dll `
  "/r:Microsoft.Web.WebView2.Core.dll" "/r:Microsoft.Web.WebView2.WinForms.dll" `
  /out:"QQ邮箱查看.exe" App.cs Accounts.cs Cache.cs MailCore.cs Mime.cs Json.cs
```

产物就是单个 `QQ邮箱查看.exe`（界面 HTML 与图标以资源形式内嵌），旁边放那 3 个 DLL 即可运行。发布包把这 4 个文件 + 说明打成一个 zip。

## 实现要点

| 模块 | 职责 |
| --- | --- |
| `MailCore.cs` | 极简 IMAP 客户端：`imap.qq.com:993` 隐式 TLS，`LOGIN` / `SELECT` / `UID FETCH` / `BODY.PEEK[]`，含分页与并发保护 |
| `Mime.cs` | 自写 MIME 解析：multipart 递归、quoted-printable、base64、RFC 2047 编码主题、`Content-ID` 内嵌图、HTML 实体与 `&zwnj;` 一类零宽字符清洗 |
| `Cache.cs` | 索引与正文的本地 JSON 缓存，按账号隔离 |
| `Accounts.cs` | 账号表读写，DPAPI 加解密授权码 |
| `Json.cs` | 内置轻量 JSON 读写，避免额外序列化依赖 |
| `App.cs` | 窗体宿主：自适应窗口尺寸、单个 WebView2、JS ↔ C# 消息桥、IMAP 与缓存编排 |
| `ui.html` | 全部界面：三栏布局、列表与正文渲染、`fitFrame()` 等比缩放、头像加载 |

前端不做独立网页，`ui.html` 编译时以 `/resource` 内嵌，运行时经 `WebView2.NavigateToString` 加载，通信走 `postMessage`：

```
JS  → C#   ready / connect / login / remove / refresh / more / select / disconnect
C#  → JS   status / accounts / list / more / mail / seen / toast / form
```

正文在独立的 `iframe` 里渲染，带 `sandbox` 限制（不允许脚本执行），父页面测量其宽度后按比例设置 `zoom`，因此宽表格和长图不会撑出横向滚动条。

## 隐私与安全

- 授权码用 DPAPI（`CurrentUser`）加密存储，换用户或换机器无法解密
- 只读：仅发送 `BODY.PEEK[]`，不做 `STORE`、不删信、不发信
- 正文先过 `SanitizeHtml`：脚本、内嵌框架、事件属性一律剥离；未匹配到内容的 `cid:` 替换为 1 像素透明图，避免裂图
- 程序不联网上报任何数据，`maildata\` 是你唯一需要保护的目录（`.gitignore` 已排除）
- 本仓库不含任何真实账号、授权码或邮件内容

## 已知限制

- 仅支持 QQ 邮箱（`imap.qq.com`）与其域名变体，非通用 IMAP 客户端
- 仅 Windows；依赖 WebView2 运行时
- 附件只列出文件名，不提供下载
- 不做邮件搜索、规则、发信、日历等完整客户端功能

## 项目结构

```
.
├─ App.cs            宿主窗体与消息桥
├─ MailCore.cs       IMAP 客户端
├─ Mime.cs           MIME 解析
├─ Cache.cs          本地缓存
├─ Accounts.cs       账号与 DPAPI
├─ Json.cs           轻量 JSON
├─ ui.html           界面（编译时内嵌）
├─ app.ico / app.manifest / make-icon.ps1
├─ build.ps1         一键编译
└─ docs/screenshots/ README 配图
```

## License

[MIT](LICENSE) © 2026 yzjdev





