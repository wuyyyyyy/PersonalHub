# PersonalHub 架构与维护手册

本文档面向开发者与后续自我维护，说明项目的三层代码架构、文件职责映射、模块扩展方式以及已确认的设计约定（防偏移清单）。

---

## 1. 总体分层架构

项目严格遵循**单向无环依赖**（`Program` → `Shell` → `Modules` → `Core`），保持零第三方编译依赖，由 `rebuild.bat` 通过 `/recurse:src\*.cs` 统一编译：

```mermaid
flowchart TD
    Program["src/Program.cs (入口 / CLI / Worker 路由)"]
    Shell["src/Shell/ (TrayApp / SettingsWindow / HotkeyCaptureDialog)"]
    Core["src/Core/ (AppSettings / ITrayModule / Hotkeys / Platform / Rendering)"]
    ModAlert["Modules/Alerts"]
    ModClick["Modules/AutoClicker"]
    ModType["Modules/AutoTyper"]
    ModOcr["Modules/Ocr (IOcrEngine 插件体系)"]
    ModRec["Modules/Recorder"]
    ModShot["Modules/Screenshot"]

    Program --> Shell
    Program --> Core
    Program --> ModAlert
    Program --> ModOcr
    Shell --> Core
    Shell --> ModAlert
    Shell --> ModClick
    Shell --> ModType
    Shell --> ModOcr
    Shell --> ModRec
    Shell --> ModShot
    ModShot --> ModOcr
    ModShot --> Core
    ModRec --> Core
    ModOcr --> Core
    ModType --> Core
    ModClick --> Core
    ModAlert --> Core
```

> 说明：`Recorder` 通过 `TrayApp` 注入的 `Action<Action<Rectangle>>` 回调复用截图选框，且共享 `Core/Platform/CursorCapturer.cs`，因此 `Recorder` 与 `Screenshot` 之间零编译耦合。

---

## 2. 目录与文件职责地图

```text
PersonalHub/
  rebuild.bat                        # 一键递归编译脚本（纯 ASCII，编译前先删旧 exe）
  README.md                          # 面向用户的公开说明
  LICENSE                            # MIT 协议
  .gitignore                         # 忽略 exe / ini / ocr 模型与本地缓存
  docs/
    ARCHITECTURE.md                  # 本架构与维护手册
    NOTIFY_API.md                    # 外部脚本与本机 HTTP 消息提醒接口（--alert / --done / Webhook）
  assets/
    app.ico                          # 多尺寸绿圆环程序图标（16–256px）
    blank.ico                        # 32 位全透明 ICO（用于替代 shell32.dll,-50 隐藏快捷方式箭头）
    make_icon.ps1                    # 图标与 6 态预览图生成脚本
  tools/
    PersonalHubShim.cs               # 可选 PATH 无黑框转发入口（支持 PERSONALHUB_EXE / PersonalHub.target.txt / 相对路径）
  src/
    Program.cs                       # 组合根：--internal-wxocr 路由、CLI 参数、跨权限单实例互斥体与软自动提权
    Core/                            # 通用基础设施底座（不依赖任何业务模块）
      AppSettings.cs                 # settings.ini 持久化与共享配置枚举（PinZoomAnchor / OcrEngineMode / HTTP 通知）
      ITrayModule.cs                 # 托盘功能模块接口与固定热键条目模型
      JsonCodec.cs                   # 零第三方依赖通用轻量 JSON 编解码器（OCR 与本机 HTTP 通知共享）
      Hotkeys/
        HotkeyManager.cs             # Global / DynamicGlobal / Local 三作用域热键管理、冲突回滚与 hotkeys.ini 持久化
      Platform/
        AdminHelper.cs               # 管理员权限检测、UAC 提权重启与 --wait-pid 交接
        AutoStartHelper.cs           # 计划任务开机自启（HighestAvailable + PT3S 登录延迟）
        IconCacheHelper.cs           # 清理图标/缩略图缓存并安全以普通权限重启资源管理器
        ChildProcessJob.cs           # Win32 Job Object (JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE) 内核级防孤儿封装
        TaskbarMonitorWindow.cs      # 隐藏顶层窗口：管理员 UIPI 放行并接收 TaskbarCreated 广播
        CursorCapturer.cs            # Win32 真实鼠标指针捕获与绘制（Screenshot 与 Recorder 共用）
      Rendering/
        IconFactory.cs               # 托盘 6 态圆环图标（灰/绿权限外圈 × 白/蓝/红中心点）与窗体图标
    Shell/                           # 托盘主壳与公共交互窗口
      TrayApp.cs                     # 托盘生命周期编排、任务栏就绪/重启自动重挂、快速入口、菜单调度
      SettingsWindow.cs              # 通用与快捷键分栏设置窗（含模块筛选栏与热切换）
      HotkeyCaptureDialog.cs         # 快捷键实时录制弹窗
    Modules/                         # 彼此独立的业务功能模块
      Alerts/
        AlertService.cs              # 内存提醒池（错误/完成双类型，上限 200 条优先保错误）与跨权限 Named Pipe
        LocalHttpNotifier.cs         # 可选本机回环（127.0.0.1）轻量 HTTP Webhook 接收器（默认关闭，含 /notify 智能分流与防 CSRF）
        AlertWindow.cs               # 消息提醒查看窗口（类型列着色、全部/错误/完成筛选、清除选中/全部清除/关闭）
      AutoClicker/
        AutoClickerModule.cs         # 左键开关连点、按住连点、动态急停热键与点击间隔调节
      AutoTyper/
        AutoTyperModule.cs           # 单热键两段式模拟键入模块（单例小窗调度、动态 Esc 急停、防自打自）
        AutoTyperWindow.cs           # 非置顶极简单例小窗（剪贴板预填全选、单/多行隐藏保护、输完保持选项）
        HardwareKeySender.cs         # SendInput 硬件扫描码键入引擎（等松修饰键、CapsLock 补偿、IME 临时切换、Unicode 回退）
      Ocr/                           # 插件化离线文字识别子系统
        IOcrEngine.cs                # 引擎接口、OcrOutput 与 OcrTextBox 数据结构
        OcrService.cs                # 三级回退调度（微信 OCR → RapidOCR → Windows OCR）与活动子进程清理
        OcrTextFormatter.cs          # 视觉行聚类、CJK/拉丁/大间距排版与小图 2× 预处理
        OcrJsonCodec.cs              # Core.JsonCodec 兼容转发包装
        WeChatOcrEngine.cs           # 可插拔本机微信 4.x/3.x OCR（--internal-wxocr 隔离进程 + Job Object）
        RapidOcrEngine.cs            # 可插拔单次 --image_path RapidOCR-json 后端（Job Object + 8.3 短路径兼容）
        WindowsOcrEngine.cs          # 系统内置 Windows.Media.Ocr 兜底后端（深色模式反色增强）
        OcrResultWindow.cs           # 异步识别结果展示与复制窗口
      Recorder/
        ScreenRecorderModule.cs      # 录屏入口与运行期动态热键（暂停/停止）
        ScreenRecorderWindow.cs      # 透明外扩红框、可拖拽悬浮控制条与 30 FPS 采帧循环
        MfMp4Writer.cs               # 原生 Windows Media Foundation H.264 MP4 编码器（自适应码率、硬编优先）
      Screenshot/
        ScreenshotModule.cs          # 截图入口、延时倒计时管理、局部热键注册与贴图生命周期
        CaptureOverlayForm.cs        # 叠加层核心状态、构造、快捷键匹配、导出动作与资源释放
        CaptureOverlayForm.Rendering.cs  # 画布绘制、暗幕、选区、放大镜取色、工具栏与二级属性条排版
        CaptureOverlayForm.Input.cs      # 键鼠交互路由、选区拖拽/缩放、标注绘制与橡皮擦切分
        CaptureOverlayForm.TextEditor.cs # 透明行内文字编辑、字号下拉框与隐藏 IME 代理
        ToolbarIconRenderer.cs       # 统一 16×16 光学网格纯矢量工具栏图标（1.6px 圆头圆角，零 ClearType 彩边）
        Annotation.cs                # 矩形/椭圆/实心箭头/二次贝塞尔画笔/文字/马赛克与局部擦除
        WindowDetector.cs            # DWM 窗口边框枚举与悬停吸附
        PinWindow.cs                 # 逐像素 Alpha 分层贴图浮窗（外发光边框、原子缩放、鼠标/左上角基准切换）
        ScrollStitcher.cs            # 长截图拼接引擎（16 分区行特征 + 垂直亚像素容差前景匹配 + 双向防重 + 固定栏剔除）
        ScrollCaptureWindow.cs       # 长截图控制条与局部 WH_MOUSE_LL 滚轮提频监听
```

---

## 3. 扩展指南

### 新增一个托盘功能模块
1. 在 `src/Modules/<ModuleName>/` 下新建模块类实现 `PersonalHub.Core.ITrayModule`。
2. 在 `src/Shell/TrayApp.cs` 构造函数中将新模块加入 `_modules`；该模块在 `BuildMenuItems()` 中返回的菜单项会自动归入托盘右键的「小工具」子菜单。
3. 直接运行 `rebuild.bat`（`/recurse:src\*.cs` 自动包含新增目录与文件）。

### 新增一个离线 OCR 后端
1. 在 `src/Modules/Ocr/` 下新建类实现 `IOcrEngine`（`DisplayName`、`IsAvailable`、`Recognize(Bitmap)`）。
2. 在 `OcrService.cs` 注册并按需接入 `OcrEngineMode`。

---

## 4. 编译约束（C# 5）

`rebuild.bat` 调用系统内置 `.NET Framework 4` `csc.exe`，仅支持 **C# 5** 语法：
- 禁止使用：`$"..."` 字符串插值、`?.` 空条件、`nameof`、`out var`、模式匹配、`=>` 表达式体属性/方法、目标类型 `new()`。
- 所有 `.cs` 文件保存为 UTF-8（编译参数 `/codepage:65001`）；`rebuild.bat` 保持纯 ASCII。

---

## 5. 已确认的设计约定（防偏移清单）

后续维护或迭代时，请保留以下既定交互与工程约束：

1. **托盘图标语义**：
   - **灰环 + 白心**（`#6E7D91`）：普通权限正常
   - **绿环 + 白心**（`#22C55E`）：管理员权限正常
   - **灰环 + 蓝心 / 绿环 + 蓝心**（中心 `#3B82F6` 蓝，无白色隔离圈）：无错误，存在未读完成提示
   - **灰环 + 红心 / 绿环 + 红心**（保留当前权限外圈，中心变为 `#EF4444` 红，**不加白色隔离圈**，至少以 `32×32` 绘制防发虚）：存在未读错误提醒（优先级高于完成提示；错误清完后若仍有完成提示则自动回退为蓝心）
2. **托盘交互与稳定性**：
   - 左键双击托盘图标固定为“打开快速入口”（未设置或目录不存在时引导选择文件夹并持久化到 `settings.ini`）。
   - 右键菜单保持精简，主菜单依次为 `打开快速入口`、`小工具`、`设置`、`消息提醒`；各功能模块通过 `BuildMenuItems()` 自动归入 `小工具` 子菜单（当前包含 `截图`、`连点器`、`模拟键入`，便于后续扩展；延时截图与录屏仍统一以截图工具栏或各自全局热键作为入口）。
   - `NotifyIcon.Text` 必须截断在 63 字符以内。
   - 管理员开机自启与资源管理器重启必须保留 `TaskbarMonitorWindow`（UIPI 放行 `TaskbarCreated`）+ `Shell_TrayWnd`/`TrayNotifyWnd` 句柄巡检 + 刚登录 35 秒内延时补挂。
   - **默认软自动提权（严禁改 EXE 清单为 `requireAdministrator`）**：主托盘无参数启动时若非管理员则自动拉起 UAC 提权（并附 `--no-elevate` 防死循环），取消 UAC 或显式传 `--no-elevate` 优雅降级为普通权限；由此确保普通权限脚本调用 `--alert` / `--done` / `--clear` / `--ping` 永远零 UAC 报错。
3. **热键列表严格 1 对 1（硬性约束）**：
   - `设置 → 快捷键` 列表中每一行**只能是一个快捷键/操作对应一个动作**，严禁将多个按键或动作以 `/` 拼在一行；所有适合键盘录制的全局、动态全局和局部热键均开放热切换并持久化到 `hotkeys.ini`。
4. **截图与贴图习惯**：
   - 工具栏不单独放置“贴图”按钮；选区后**左键双击空选区=贴图并退出**、**中键单击或 `Enter`=复制并退出**、**`A`=切换光标显示**。
   - 所有悬浮窗与遮罩层（`PinWindow`、`CaptureOverlayForm`、`ScreenRecorderWindow`、`ScrollCaptureWindow`、`DelayCountdownPill`、`ScrollBorderForm`、`RecordBorderForm`）统一设置 `ShowInTaskbar = false` 并在 `CreateParams` 中显式启用 `WS_EX_TOOLWINDOW` 且清除 `WS_EX_APPWINDOW`，禁止出现在任务栏与 `Alt + Tab` 窗口切换列表中。
   - 贴图浮窗左键双击或按 `Esc` 关闭；支持右键开关“显示边框”与切换缩放基准（鼠标中心 / 左上角）；`Dispose` 必须先 `base.Dispose` 再释放位图，OCR 传图必须 `.Clone()`。
   - 先选框再延时截图点击时钟图标后直接倒计时，不弹额外秒数输入框（秒数在 `设置 → 通用` 配置）。
5. **离线 OCR 零常驻**：
   - `WeChatOcrEngine` 与 `RapidOcrEngine` 均严格采用按需单次调用 + `ChildProcessJob`（`KILL_ON_JOB_CLOSE`），严禁在主进程常驻加载 `mmmojo_64.dll` 或后台常驻 `RapidOCR-json.exe`。
6. **消息提醒方式**：
   - 收到 `--alert` / `--done` 或可选本机 HTTP Webhook（`127.0.0.1`，默认关闭且持久化到 `settings.ini`）时静默更新图标中心为红点 / 蓝点并写入内存提醒池，不弹气泡/Toast；`AlertWindow` 保留顶部 `全部 / 错误 / 完成` 筛选栏，底部仅保留 `清除选中`、`全部清除`、`关闭`。
7. **连点器与模拟键入边界**：
   - 连点器仅保留运行期动态急停键（默认 `Esc`），不擅自增加切窗自动停或时长上限。
   - 模拟键入保持单热键两段式（`Ctrl + Alt + V` 呼出非置顶单例小窗 → 点中目标后再按 `Ctrl + Alt + V` 键入），并支持经托盘右键 `小工具 → 模拟键入` 呼出或切回单例小窗；默认输完自动关窗清内存且不清空剪贴板，允许 ≤ 512 字短多行文本。
8. **待办演进**：
   - `SettingsWindow` 当前保持简洁的两栏原生控件布局，待模块进一步增多后再按需拆分为多分组设置页。
