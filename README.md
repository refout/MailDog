# MailDog

把 QQ 邮箱和 Outlook 收进同一个窗口的桌面邮件客户端，Windows 与 Linux 都能跑。关掉窗口后后台继续收信，新邮件由系统通知提醒。

[下载](https://github.com/refout/MailDog/releases/latest) · [官网](https://refout.github.io/MailDog/) · [更新日志](https://refout.github.io/MailDog/changelog.html) · [MIT 许可](LICENSE)

![MailDog 收件箱](web/assets/shots/inbox-light.png)

> 截图取自实机运行的窗口，邮件是演示数据。

<details>
<summary>暗色主题与设置页</summary>

![MailDog 收件箱（暗色）](web/assets/shots/inbox-dark.png)

![MailDog 设置页](web/assets/shots/settings-light.png)

</details>

## 功能

- **多账户一个窗口**：QQ 邮箱用授权码登录，Outlook 点一下走浏览器 OAuth，不用填密码；收件箱、已发送、草稿、存档按账户分开列，未读数标在账户名旁边。
- **写信闭环**：新写、回复、全部回复、转发，原生富文本编辑器（标题、加粗、斜体、下划线、删除线、列表、引用、链接、插图、撤销重做）；附件单封合计 25 MiB；支持签名、邮件模板与变量、别名发信身份，草稿可续写并同步到 Drafts。
- **整理与检索**：选择模式批量归档/移动/删除/标垃圾/标已读/加旗标/打标签；文件夹增删改；本地标签带颜色可筛选；主题、发件人、正文走 SQLite FTS5 搜索；同一会话按 `References` 折叠。
- **通知与规则**：IMAP IDLE 实时推送，断线自动重连并回退轮询；同批新邮件合并成一条通知，免打扰时段与锁屏只留摘要，Windows Toast 可直接「标记已读/归档」；来信规则可按发件人/主题关键词自动标已读、加旗标或静音。
- **发信更稳**：正文提到附件却没带、附件超限时先提醒；默认 10 秒撤销窗口，信停在发件箱可撤回；SMTP 失败按 1/2/5/10/30/60 分钟退避重试，发件箱状态与尝试次数可见；支持定时发送与稍后提醒。
- **数据自己管**：邮件正文本地缓存，离线也能翻能搜；ZIP 备份可加密码生成 AES-256-GCM 的 `.mdog`；单封导出 `.eml`，单封或整个会话打印/导出 PDF；设置页可看占用并清理；应用锁支持启动与闲置后验证 PIN。
- **安全默认**：HTML 正文按白名单清洗后渲染，远程图片默认不加载，格式异常自动回退纯文本；凭据走系统钥匙串（Windows DPAPI / Linux Secret Service，无则回退本机密钥）。
- **命令行与智能体**：`maildog` 提供 accounts/folders/list/search/show/attachment 只读命令与 draft/send/mark/move 写命令，写操作默认 dry-run，加 `--confirm` 才执行；`maildog schema --json` 自描述，随包带 `maildog-cli` Skill。
- **无运行时依赖**：Engine、UI、CLI 都是 Native AOT 单文件，不用装 .NET，不写系统目录；Windows 另有托盘、`mailto:`、`.eml` 关联、发送到与跳转列表。

## 下载

| 文件 | 说明 |
|---|---|
| `MailDog-0.3.20-win-x64-setup.exe` | Windows 安装包，装完有桌面快捷方式 |
| `MailDog-0.3.20-win-x64.zip` | Windows x64 便携版，解压双击 `MailDog.UI.exe` |
| `MailDog-0.3.20-win-arm64.zip` | Windows Arm64 便携版 |
| `MailDog-0.3.20-linux-x64.tar.gz` | Linux x64，解压后运行 `MailDog.UI` |
| `MailDog-0.3.20-linux-arm64.tar.gz` | Linux Arm64，需在 Arm64 桌面运行 |

都在 [Releases](https://github.com/refout/MailDog/releases/latest)。Windows 要求 Windows 10 1809+ 或 Windows 11，Windows 10 需先装 [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/)；Linux 需要 glibc 与 X11/Wayland 桌面，通知依赖 `notify-send`（`libnotify-bin`），HTML 正文依赖 `libwebkit2gtk-4.1-0`，缺库时退回纯文本。

## 开始用

- **QQ 邮箱**：网页端开启 IMAP/SMTP，生成**授权码**（不是登录密码）填进应用。
- **Outlook**：「使用浏览器登录」即可，内置 Entra 公共客户端；换自己的应用设 `MAILDOG_ENTRA_CLIENT_ID`。
- **更新**：关于页与托盘可检查更新，安装版下载后校验 SHA-256 静默升级并重启，便携版提示去下载页换包。
- **数据目录**：Windows `%LOCALAPPDATA%\MailDog\`，Linux `~/.local/share/MailDog/`；数据库、日志、附件缓存都在这里，备份与清理只看这个目录。
- **后台退出**：Windows 用托盘菜单；Linux 没有托盘宿主时用 `maildog open` 打开界面、`maildog quit` 停止后台（不要 `kill -9`，发件箱与 WAL 可能来不及收尾）。

## 命令行

CLI 不随安装包展开：**设置 → 工具 → 命令行工具** 点「下载 CLI + Skill」，下载后自动解压到安装目录并删除压缩包，工具页会给出可直接复制给智能体的说明。把安装目录加进 PATH 后：

```powershell
maildog accounts
maildog list --folder inbox --limit 10 --unread
maildog search 发票 --json
maildog show 35211 --max-chars 0
maildog attachment 35211 1 --out D:\tmp
maildog send --account me@example.com --to you@example.com --subject "周报" --text "见附件" --attach D:\周报.pdf --confirm
```

`send` 返回撤销窗口，用 `maildog cancel <outboxId>` 撤回；命中附件提醒时退出码 `6`，确认后加 `--force-send`。命令通过命名管道交给后台 Engine，Engine 没开会自动拉起；每次调用只在 `logs/cli-usage.log` 记时间、版本、命令名、退出码与耗时，不碰参数与邮件内容（`MAILDOG_NO_CLI_AUDIT=1` 可关闭）。

## 开发

需要 .NET SDK 11（`src/global.json` 锁 11.0.100）。Windows 还要 Visual Studio Build Tools 的 `VC.Tools.x86.x64` 与 `Windows11SDK.26100`（AOT 链接要用）；Linux 需要 `clang`、`zlib1g-dev` 与桌面运行库。

```bash
cd src
dotnet build MailDog.slnx -c Release
dotnet test MailDog.slnx -c Debug --no-restore
```

```powershell
# 发布三个 AOT 单文件（仓库根执行）
pwsh -File src/build/publish.ps1 -Runtime win-x64

# 压缩包；加 -Installer 出安装包（需要 Inno Setup 6）
pwsh -File src/build/package.ps1 -Runtime win-x64 -Installer

# 有签名证书时设置 MAILDOG_SIGN_PFX_BASE64 / MAILDOG_SIGN_PFX_PASSWORD，打包会自动签名
```

```bash
# Linux 产物：dist/MailDog-<版本>-linux-<架构>.tar.gz；arm64 需在 Arm64 主机构建
./src/build/package-linux.sh linux-x64
```

版本号读 `src/Directory.Build.props`，可用 `-Version` 覆盖；推 `v*` 标签触发 [release 工作流](.github/workflows/release.yml)，构建五份产物并建 Release。

```bash
# 运行：两个 exe 必须在同一目录，UI 会自动拉起 Engine
dist/win-x64/MailDog/MailDog.UI.exe
```

Engine 支持 `--db <路径>` 换库、`--console` 附着终端、`--probe` 自检；界面用 `MAILDOG_ENGINE_PATH` 找后台，后台用 `MAILDOG_UI_PATH` 拉起界面。

## 技术构成

- **Engine**：MailKit（IMAP）+ SQLite 索引 + 命名管道 IPC + OAuth2 PKCE，托盘常驻，UI 关闭后继续收信。
- **UI**：Avalonia 12 + Fluent Design，Windows 用 WebView2 渲染 HTML（ANGLE 优先），Linux 用 WebKitGTK。
- **存储**：SQLite（`Microsoft.Data.Sqlite`），FTS5 全文索引，ADO.NET。
- **发布**：Engine / UI / CLI 各一个 Native AOT 单文件，CLI 收进 `cli` 压缩包按需下载。
- **平台**：Windows x64/arm64、Linux x64/arm64；macOS 暂不发布。

## 目录结构

```
MailDog/
├── docs/               方案、界面设计、探针结论、发布说明
├── src/                MailDog.slnx、项目、tests、build 脚本
├── web/                官网（GitHub Pages 发布目录）
├── .github/            CI 与 release 工作流
├── LICENSE             MIT
└── README.md
```

## 文档

- [技术方案](docs/PLAN.md)：架构、IPC 协议、存储、认证、AOT 纪律、路线图
- [界面设计](docs/UI-DESIGN.md)：设计令牌、三栏布局、组件规格与可访问性
- [探针结论](docs/SPIKES.md)：AOT、原生库嵌入、WebView2 与工具链实测
- [第三方许可](docs/THIRD-PARTY-NOTICES.md)：运行时组件与版本清单

## 已知限制

- Gmail 与自定义 IMAP/SMTP 尚无真实账户验收，自动化只覆盖协议层；真实账户验收覆盖 QQ 与 Outlook。
- 正文搜索只覆盖已缓存到本地的正文；会话聚合依赖 `References`/`In-Reply-To`，缺失时回退规范化主题。
- 联系人补全只来自本机已同步邮件，不查服务端通讯录；已发送邮件的收件人暂不在候选里。
- 备份只含本地数据库，不含日志、原生缓存与已落盘的 outbox 附件；恢复需完全退出后重启。
- 账户编辑不改邮箱地址与登录方式；QQ 与自定义账户没有 Outlook 的「重新授权」按钮。
- Linux 托盘依赖桌面环境的 StatusNotifier 宿主（GNOME 默认要装扩展），通知点击需要 `notify-send` 0.8+ 与支持 action 的守护进程。

## 许可

MailDog 以 **MIT 许可证**发布，完整文本见 [LICENSE](LICENSE)：可以商用、修改、闭源再分发，保留版权与许可声明即可。第三方组件仍遵循各自的条款，清单见 [docs/THIRD-PARTY-NOTICES.md](docs/THIRD-PARTY-NOTICES.md)。
