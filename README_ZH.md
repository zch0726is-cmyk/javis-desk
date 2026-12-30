[English](README.md) | **简体中文**

# JAVIS Desk

**为 AI 智能体打造的超高速、零依赖 Windows GUI 自动化与 DXGI 屏幕感知引擎。**

通过一个轻量的命令行接口，让任何 AI 智能体都能看见并操作 Windows 桌面。JAVIS Desk 使用 Windows .NET Framework 4.x 自带的 C# 编译器构建，生成两个均**小于 100 KB** 的可执行文件，无需 Python、Node.js、.NET SDK 或第三方依赖。

- **`javis-desk.exe`** — 单次运行的命令行工具，输出 JSON，负责光标、键盘、鼠标、窗口、剪贴板和宏操作。
- **`javis-eye.exe`** — 轻量后台守护进程，持续输出最新屏幕图像和 UI Automation 状态，并支持可选的签名 Webhook 触发器。

## 核心功能

### 独立虚拟光标与低干扰输入
- **纯黑虚拟光标**在屏幕上流畅移动，不抢占用户的真实鼠标。点击、拖动和滚动仅在需要时短暂使用系统指针，完成后立即恢复原位置。
- **批量 Unicode `SendInput` 输入**可输入中文、表情符号等 Unicode 文本，不占用剪贴板。
- **多步 `batch` 执行**在单个进程内运行以分号分隔的多条命令，并为每一步返回结构化 JSON。
- 支持 DPI 自适应坐标、带坐标网格的截图、区域高亮，以及屏幕左上角紧急停止。

### DXGI 桌面复制 + UIA 热缓存（`javis-eye`）
- 通过直接 COM 互操作实现 **GPU 加速截屏，约 12 ms**。
- DXGI 不可用或丢失时（例如锁屏或进入 UAC 安全桌面）**自动回退到 GDI**，并定期重试恢复 DXGI。
- **UI Automation 热缓存**最多复用当前窗口的控件树 1.2 秒，活动窗口变化时立即刷新。
- **可选的签名 Webhook 监听触发器**在窗口标题、控件文本或屏幕变化满足规则时通知智能体。

### 高频原子宏（`javis-desk`）
- **DPI 自适应无缝分屏**：`tile` 和 `split` 动态补偿 DWM 的隐形窗口边框，消除相邻窗口之间的缝隙。
- **剪贴板文件与图片注入**：`clip-file` 和 `clip-img --crop` 可将文件、完整图片或裁剪后的图片直接放入剪贴板。
- **一键发送到 AI 应用**：`send-ai` 切换到已打开的聊天应用，粘贴可选的文件或图片，定位输入框，输入消息并发送。

## 架构

```text
AI agent / shell script
        │
        ├──────────────► javis-desk.exe ──► Win32 SendInput · DWM · Clipboard · UIA
        │                    │
        │                    └── JSON results
        │
        └── reads files ◄── javis-eye.exe ◄── DXGI Desktop Duplication (GDI fallback)
                              │          ◄── UI Automation (hot cache)
                              │
                              ├── dist/eye-latest.jpg
                              ├── dist/eye-state.json
                              └── optional signed HTTPS webhook
```

## 性能

以下数据来自一台本地 Windows 电脑的实测结果，实际耗时会因硬件、屏幕分辨率和目标应用而异。

| 操作 | 实测耗时 |
| --- | --- |
| DXGI 抓帧 | 约 12 ms |
| GDI 抓帧（对比） | 21–35 ms |
| 输入 19 个字符的 Unicode 文本 | 44 ms |
| `clip-file` | 5.5 ms |
| `clip-img` | 11.9 ms |

## 编译

需要 Windows 自带的 .NET Framework 4.x，以及 Windows PowerShell 5.1 或 PowerShell 7。DXGI 桌面复制需要 Windows 8 或更高版本，推荐 Windows 10/11。

```powershell
.\build.ps1
```

如果执行策略禁止运行本地脚本，请使用：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

脚本使用 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`，必要时回退到 32 位 Framework 编译器，生成 `dist/javis-desk.exe` 和 `dist/javis-eye.exe`。Windows 会锁定正在运行的程序，重新编译前请先停止守护进程。

## 快速开始

```powershell
$desk = ".\dist\javis-desk.exe"

& $desk status
& $desk windows
& $desk screen --fast --grid --out "$env:TEMP\screen.jpg"
& $desk tree --title "Notepad" --depth 4 --limit 120

& $desk batch 'focus "Notepad"; sleep 100; type "Hello 你好"'
& $desk split "Notepad" "Calculator"

Start-Process .\dist\javis-eye.exe
Get-Content .\dist\eye-state.json -Encoding UTF8
```

## 命令行参考

### `javis-desk`

窗口按标题子字符串匹配，不区分大小写。包含空格的标题和路径需要加引号。坐标使用物理像素。`--ms` 控制移动或高亮时长；`--linger`（别名 `--hold`）控制虚拟光标停留时长。时长范围为 0–60000 毫秒。

| 命令 | 说明 |
| --- | --- |
| `help \| --help \| -h` | 显示帮助。 |
| `status` | 显示屏幕尺寸、真实和虚拟光标位置、当前窗口、显示器及紧急停止信息。 |
| `notify <running\|done\|error\|idle> "message"` | 将任务状态写入 `%USERPROFILE%\.javis-desk\task-status.json`，供配套悬浮窗读取。`idle` 状态可省略消息。 |
| `screen [--grid] [--step 100] [--fast] [--out <path>]` | 截取主屏幕。默认将全分辨率 PNG 保存到系统临时目录。`--fast` 保存半尺寸 JPEG；`--grid` 叠加坐标网格，`--step` 设置间距（最小 10）。 |
| `windows` | 列出可见窗口的句柄、进程 ID、标题和边界。 |
| `focus "<title>"` | 将匹配的窗口切换到前台。 |
| `tree [--title "<substring>"] [--depth 4] [--limit 120]` | 读取当前或匹配窗口的 UI Automation 控件树，包含控件中心坐标。 |
| `highlight <x> <y> <w> <h> [--label "<text>"] [--ms 1200]` | 高亮显示屏幕上的矩形区域，可附加标签。 |
| `move <x> <y> [--ms 15] [--linger 15] [--label "<text>"] [--real]` | 移动虚拟光标。添加 `--real` 会同时移动真实鼠标。 |
| `click <x> <y> [--button left\|right\|middle] [--double] [--label "<text>"] [--ms 15] [--linger 15] [--no-restore]` | 点击指定位置。`--double` 双击；`--no-restore` 不恢复真实鼠标的位置。 |
| `drag <x1> <y1> <x2> <y2> [--ms 15] [--linger 15] [--label "<text>"] [--no-restore]` | 按住鼠标左键，从一个位置拖动到另一个位置。 |
| `scroll <delta> [--x <x> --y <y>] [--ms 160] [--linger 15] [--label "<text>"]` | 按滚轮格数滚动。正数向上，负数向下，单次最多 100 格。`--x` 和 `--y` 必须同时提供。 |
| `type "<text>" [--enter]` | 通过 `SendInput` 输入 Unicode 文本；`--enter` 在输入后按回车。 |
| `key "<combo>"` | 发送按键或快捷键，例如 `ctrl+c`、`alt+tab`、`win+r`、`enter`、`f5`。 |
| `batch "<cmd1>; <cmd2>; ..."` | 在单个进程中执行多条命令。支持 `javis-desk` 的所有操作，以及 `sleep <ms>` / `wait <ms>`（0–60000）。遇到首个失败即停止，不支持嵌套。 |
| `tile <title> <left\|right\|max\|min\|restore>` | 将窗口放到所在显示器的左半边或右半边，或最大化、最小化、还原窗口。 |
| `split <leftTitle> <rightTitle>` | 将两个不同窗口分别放到左右半屏，并返回可见边缘之间的间距。 |
| `clip-file <path>` | 将已有文件以文件列表形式复制到剪贴板。 |
| `clip-img <path> [--crop x,y,w,h]` | 将图片复制到剪贴板，可按图片像素裁剪指定矩形。 |
| `send-ai <appTitle> [text] [--file <path>] [--img <path>] [--crop x,y,w,h] [--no-enter]` | 切换到已打开的应用，可选粘贴一个文件或一张图片，输入文本后按回车。`--no-enter` 保留草稿、不发送。 |

`batch` 接收以分号分隔的字符串，而不是 JSON 数组。包含空格或分号的参数请用双引号包裹。每一步都会输出 JSON，最后输出一条 JSON 汇总。

**退出码：**`0` 成功，`1` 错误，`2` 用法错误或未知命令，`42` 被紧急停止中止。将真实鼠标移到主屏幕左上角（`x ≤ 5` 且 `y ≤ 5`）即可触发紧急停止。

剪贴板与发送示例：

```powershell
$desk = ".\dist\javis-desk.exe"

& $desk clip-file ".\README.md"
& $desk clip-img "$env:TEMP\screen.jpg" --crop "100,100,640,360"
& $desk send-ai "ChatGPT" "Describe this image" --img "$env:TEMP\screen.jpg" --no-enter
& $desk send-ai "ChatGPT" "Summarize this file" --file ".\README.md"
```

`send-ai` 要求目标应用已经打开。`--file` 和 `--img` 只能二选一。附件会覆盖当前剪贴板内容并保留在剪贴板中。发送过程中请短暂不要操作鼠标和键盘。

### `javis-eye`

| 命令 | 说明 |
| --- | --- |
| `javis-eye.exe` | 使用默认设置启动后台守护进程。 |
| `javis-eye.exe [start] [--interval-ms <1..60000>]` | 以自定义的毫秒级抓取间隔启动。也支持 `--interval-ms=<value>`；`start` 和 `--start` 可省略。 |
| `javis-eye.exe --status` | 输出 JSON，包含运行状态、进程 ID、状态距今时间、活动窗口和控件数量。别名：`status`。 |
| `javis-eye.exe --stop` | 停止守护进程。如果 3.5 秒内未退出，则强制终止。别名：`stop`。 |
| `javis-eye.exe --help` | 显示帮助。别名：`-h`、`help`、`/?`。 |

同一时间只运行一个守护进程实例。修改间隔后需要停止并重新启动。它是 Windows GUI 程序，PowerShell 可能不会等待它结束，也不一定显示其控制台输出；需要捕获输出时，可将命令通过管道传给 `Out-Default`，或使用 `Start-Process -Wait -RedirectStandardOutput`。

```powershell
Start-Process .\dist\javis-eye.exe -ArgumentList "--interval-ms 200"
.\dist\javis-eye.exe --status | Out-Default
.\dist\javis-eye.exe --stop | Out-Default

# Alternative: configure the interval through the environment
$env:JAVIS_EYE_INTERVAL_MS = "100"
Start-Process .\dist\javis-eye.exe
```

**默认刷新设置：**DXGI 最多等待新帧 80 ms。DXGI 循环每轮至少间隔 16 ms，包括没有新画面内容的循环。DXGI 画面变化时，大约每 40 ms 最多更新一次保存的图像和状态。GDI 回退模式按 280 ms 周期抓取。`--interval-ms` 优先于 `JAVIS_EYE_INTERVAL_MS`，会同时设置两种后端的循环节奏；保存和编码仍受更新节流限制。增大间隔可以降低 CPU 占用。

`javis-eye` 以主屏幕为目标。DXGI 后端读取默认显卡的第一个输出，支持 8 位 BGRA 帧；遇到不支持的格式时回退到 GDI。

## 运行时文件

| 文件 | 说明 |
| --- | --- |
| `%USERPROFILE%\.javis-desk\task-status.json` | `javis-desk` 写入的任务状态。 |
| `%USERPROFILE%\.javis-desk\cursor.state` | 虚拟光标的最后位置。 |
| `dist/eye-latest.jpg` | `javis-eye` 生成的最新半分辨率屏幕图像。 |
| `dist/eye-state.json` | 最新屏幕元数据、窗口、控件、抓取后端和耗时。 |
| `dist/eye-watch.json` | 由用户创建的可选监听规则。 |
| `dist/javis-eye.log` | 守护进程日志。 |
| `dist/webhook.url`、`dist/webhook.secret` | 可选的 Webhook 地址和签名密钥。 |

`javis-eye` 的所有文件都保存在 `javis-eye.exe` 所在目录，因此请将该程序放在可写目录中。这些文件可能包含屏幕内容、窗口标题或凭据，已被 Git 忽略。

## Webhook 监听规则

只有同时存在 `webhook.url` 和 `webhook.secret` 时才会启用 Webhook。接收地址必须使用 HTTPS。

```powershell
$utf8 = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText("$PWD\dist\webhook.url", "https://example.com/javis-webhook", $utf8)
[System.IO.File]::WriteAllText("$PWD\dist\webhook.secret", "replace-with-a-long-random-secret", $utf8)
```

创建 `dist/eye-watch.json`：

```json
{
  "rules": [
    {
      "id": "notepad-open",
      "enabled": true,
      "titleContains": "Notepad",
      "controlTextContains": "File",
      "minChangePct": 0,
      "cmd": "Notepad is open; inspect the current state",
      "cooldownSec": 30,
      "oneShot": false
    }
  ]
}
```

也支持顶层 JSON 数组。文件变化后会自动重新加载。

| 字段 | 默认值 | 含义 |
| --- | --- | --- |
| `id` | `rule-<n>` | 规则标识。 |
| `enabled` | `true` | 是否启用该规则。 |
| `titleContains` | 空 | 匹配活动窗口或任意可见窗口标题的子字符串，不区分大小写。 |
| `controlTextContains` | 空 | 匹配缓存控件名称的子字符串，不区分大小写。 |
| `minChangePct` | `0` | 采样屏幕变化百分比的最小值。 |
| `cmd` | 必填 | 放入 Webhook 请求中的非空消息，**不会**在本地执行。 |
| `cooldownSec` | `30` | 两次触发之间的最小秒数，最小值为 1。 |
| `oneShot` | `false` | 首次触发后禁用该规则。 |

所有已指定的条件都必须满足，并且至少需要指定一个条件。守护进程每次执行完整更新时都会检查规则。

守护进程发送包含 `cmd`、`source`、`watchId` 和 `context` 的 JSON `POST` 请求。上下文包含窗口和控件信息以及最新图像的本地路径，不会上传图像本身。签名请求头的验证方式如下：

```text
X-Javis-Signature: t=<unix-seconds>,v1=<hex HMAC-SHA256>
v1 = HMAC-SHA256(secret, "<unix-seconds>.<raw JSON request body>")
```

接收方应使用原始请求体验证签名，并拒绝过期时间戳，以防止重放攻击。

## 项目结构

```text
src/
  JavisDesk/
    JavisDesk.cs       # 命令行、输入、虚拟光标、截图、UIA、批量执行
    JavisMacros.cs     # 窗口分屏、剪贴板、发送到 AI
  JavisEye/
    JavisEye.cs        # 抓取守护进程、UIA 缓存、监听规则、Webhook
    DxgiCapture.cs     # DXGI / Direct3D 11 COM 互操作
build.ps1              # 编译脚本
LICENSE
README.md
README_ZH.md
```

## 路线图

- [ ] **JavisBar 悬浮窗 HUD** — 即将推出：用于显示实时任务进度和执行快捷命令的悬浮状态栏。
- [ ] 在 DXGI 后端支持 HDR / FP16 帧转换为 sRGB。
- [ ] 支持选择多个显示器进行抓取。

## 许可证

基于 [MIT License](LICENSE) 发布。© 2026 Chenghao Zhang。
