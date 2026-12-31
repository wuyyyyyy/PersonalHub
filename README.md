# PersonalHub

轻量级、零第三方编译依赖的 Windows 系统托盘效率工具箱。直接使用系统自带的 `.NET Framework 4`（`csc.exe`）编译，产物体积约 `240 KB`，启动迅速、常驻内存占用低。

---

## 核心功能

### 1. 区域截图、标注与长截图
- **窗口吸附与精调**：`Alt + A` 启动，支持 DWM 窗口自动吸附、8 控点缩放、方向键 1px / `Shift + 方向键` 10px 精调、4× 放大镜取色（`C` 复制色值、`Shift` 切换 HEX/RGB）与鼠标指针捕获开关（`A`）。
- **矢量标注与局部擦除**：矩形、椭圆、实心箭头、中点二次贝塞尔顺滑铅笔、透明行内文字（支持中文 IME、可输入字号 `10–120px`、完成后可重新选中/拖动/修改/删除）、可无损撤销的马赛克、局部橡皮擦（支持沿曲线切分画笔与擦除马赛克格），提供 50 步快照撤销（`Ctrl + Z`）。
- **滚动长截图**：混合采样（空闲低频兜底 + 滚轮触发瞬间提频至 40ms），结合前景分离与垂直亚像素容差算法，抗深色稀疏页面重复与平滑滚动误拒，自动剔除固定顶/底栏。
- **延时截图**：支持全局热键（`Alt + Shift + A`）直接倒计时，以及截图框选区域后点击工具栏时钟按钮直启倒计时（秒数可在设置中自定义 `1–300` 秒），用于抓取右键菜单等失焦即关闭的界面。

### 2. 桌面屏幕贴图
- 截图选区后**左键双击**即可将图片无边框悬浮置顶到桌面（支持同时贴多张）。
- 采用逐像素 Alpha 分层窗口（`UpdateLayeredWindow`）绘制柔和外发光边界（选中蓝色 / 未选中灰白，完全位于图像外侧不侵占内容），单帧原子缩放无抖动。
- 支持左键拖动、滚轮缩放（右键可切换鼠标中心 / 左上角缩放基准）、`Ctrl + 滚轮` 调透明度、右键开关“显示边框”、`Ctrl + C` 复制、`Ctrl + S` 保存、文字识别、双击或 `Esc` 关闭。

### 3. 离线文字识别（三级引擎自动回退，零常驻）
- 支持在 `设置 → 通用 → OCR 引擎` 切换模式，默认 `自动（优先微信）`，按顺序自动回退：
  1. **本机 PC 微信离线 OCR**（可选，需本机已安装微信 4.x 或 3.x）：通过短命隔离工作进程（`--internal-wxocr`）+ Windows Job Object 按需拉起，识别完立即退出，主程序不常驻加载任何微信模块。
  2. **本地 RapidOCR**（可选，需自行下载放置 `ocr\` 目录）：单次按需 `--image_path` 推理，识别完即退。
  3. **Windows OCR**（系统内置 `Windows.Media.Ocr`）：零外部文件依赖最终兜底，内置深色背景反色增强。

### 4. 纯原生区域录屏（H.264 MP4）
- `Alt + Shift + R` 或截图选框后点击工具栏红点图标即可录制指定区域（无音频，30 FPS，默认录制真实鼠标指针）。
- 直接调用 Windows 原生 Media Foundation（`mfplat.dll` / `mfreadwrite.dll`）硬件优先、软件兜底编码标准 H.264 MP4，无需 FFmpeg。
- 录制期间提供 2px 透明外扩红框与极简悬浮条，并动态启用 `Alt + Shift + P`（暂停/继续）和 `Alt + Shift + S`（停止并保存，自动记忆上次保存目录）。

### 5. 模拟键入（面向禁贴密码框与虚拟机终端）
- **单热键两段式 + 非置顶单例小窗**：
  1. 首次按 `Ctrl + Alt + V`（或托盘右键 `小工具 → 模拟键入`）呼出极简单例小窗（若剪贴板内为 ≤ 512 字短文本，自动预填并全选，方便直接确认或覆盖粘贴/编辑）；支持“隐藏显示”掩码与“输完保持”选项。
  2. 切换并点中目标密码框或 Linux 虚拟机/终端后（小窗自然退至后台，不抢焦点），再次按 `Ctrl + Alt + V`，自动等待修饰键松开并逐字模拟输入，输完默认自动关闭并清空小窗内存。
- **高兼容与安全保护**：ASCII 字符优先使用硬件扫描码（`SendInput` + `KEYEVENTF_SCANCODE`）并自动补偿 `CapsLock` 状态与本地中文 IME 吃字，非 ASCII 字符回退 Unicode；支持短多行文本（上限 512 字，键入过程动态启用 `Esc` 急停，且不清空剪贴板、不落盘）。

### 6. 连点器与系统小工具
- **连点器**：`Ctrl + Alt + I` 开关模式（运行期间动态启用 `Esc` 急停，停止即释放不占全局键）、按住 `Ctrl + Alt + 鼠标中键` 按住连点，支持 `20 / 50 / 100 / 200 ms` 间隔。
- **快速入口与权限管理**：左键双击托盘图标一键打开自选常用文件夹；右键菜单通过「小工具」子菜单统一收纳截图、连点器、模拟键入等模块入口；托盘圆环颜色直观表示状态（灰环=普通权限、绿环=管理员权限、中心蓝点=有未读完成提示、中心红点=有未读错误提醒，错误优先于完成）；手动启动默认自动请求管理员权限（取消 UAC 或带 `--no-elevate` 参数可降级普通权限，不影响普通脚本调用 CLI 提醒）；内置无 UAC 弹窗的管理员开机自启（带 UIPI `TaskbarCreated` 放行与任务栏重挂防丢图标）以及一键重建系统图标缓存。
- **外部脚本与本机 HTTP 消息提醒**：通过本机 Named Pipe CLI（`--alert` / `--done`）或可选本机 HTTP Webhook 接口（默认关闭，在设置中开启并仅监听 `127.0.0.1:18765`，支持 `/alert`、`/done` 与 `/notify` 智能分流红/蓝点），静默接收本地脚本及自动化工具通知，详见 [docs/NOTIFY_API.md](docs/NOTIFY_API.md)。
- **统一热键热切换**：`设置 → 快捷键` 支持按模块筛选、双击实时改键并持久化到 `hotkeys.ini`。

---

## 环境要求与一键编译

- **系统**：Windows 10 / 11（64 位）
- **编译环境**：无需安装 Visual Studio 或 .NET SDK，直接使用系统内置 `.NET Framework 4` 编译器（`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`）。

在仓库根目录运行：

```bat
rebuild.bat
```

编译完成后会生成 `PersonalHub.exe`，双击即可自动请求管理员权限在系统托盘运行（升级替换前请先退出旧进程；如需以普通权限运行可取消 UAC 或传入 `--no-elevate`）。

### 可选：配置本地 RapidOCR 离线模型

如果未安装 PC 微信或希望将 RapidOCR 作为备选引擎，可从 [hiroi-sora/RapidOCR-json](https://github.com/hiroi-sora/RapidOCR-json) 下载 Windows Release，并按以下结构放入程序同级 `ocr\` 目录（该目录默认被 `.gitignore` 排除）：

```text
ocr/
  RapidOCR-json.exe
  models/
    ch_PP-OCRv4_det_infer.onnx
    ch_ppocr_mobile_v2.0_cls_infer.onnx
    rec_ch_PP-OCRv4_infer.onnx
    dict_chinese.txt
```

---

## 文档导航

- 架构设计、目录分层与模块扩展指南：[docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)
- 外部脚本与本机 HTTP 消息提醒接口（`--alert` / `--done` / Webhook）：[docs/NOTIFY_API.md](docs/NOTIFY_API.md)

---

## 免责声明与致谢

- 本项目的离线 OCR 可选后端 `WeChatOcrEngine` 仅包含本地协议调用代码，**不包含、不打包、不分发任何腾讯/微信二进制文件或模型文件**；该功能仅在用户本机已安装 PC 微信客户端时可用，仅供个人学习与本地效率辅助使用，请遵守相关软件的用户许可协议。
- 微信本地 OCR 通信协议字段与调用方式参考了开源社区公开项目（如 [swigger/wechat-ocr](https://github.com/swigger/wechat-ocr)、[IEEE/QQImpl](https://github.com/EEEEhex/qqimpl)）的公开资料，在此表示感谢。
- 本项目采用 [MIT License](LICENSE) 开源。
