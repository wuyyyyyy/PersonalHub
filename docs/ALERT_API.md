# PersonalHub 外部脚本告警接口说明

供其他脚本（PowerShell、BAT、Python 等）在检测到错误时通知 PersonalHub 托盘中心变红点（保留灰/绿权限外圈 + 红色中心点），**不弹气泡/Toast 通知**。

- 运行方式：`/target:winexe`，调用时无黑框闪屏
- 跨权限支持：底层使用 Named Pipe（ACL 仅放行当前用户 SID 与 Administrators），普通权限脚本可直接通知管理员权限运行的 PersonalHub
- 可选短命令部署：可将 `tools/PersonalHubShim.cs` 编译为 `PersonalHub.exe` 放到用户 `PATH` 中的独立 `bin` 目录（如 `..\bin\PersonalHub.exe`），避免把整个项目目录和 `rebuild.bat` 暴露到 `PATH`；转发器按顺序查找目标程序：环境变量 `PERSONALHUB_EXE` → 同级 `PersonalHub.target.txt` → 相对路径 `..\PersonalHub\PersonalHub.exe`

---

## 1. 命令参数

| 参数 | 说明 |
| --- | --- |
| `--alert "<内容>"` | 新增一条错误提醒并将托盘中心切换为红点 |
| `--source "<来源名>"` | 可选，与 `--alert` 配合标记脚本/任务名（未传时显示为“未指定”） |
| `--clear` | 清空全部错误提醒，托盘中心恢复白色 |
| `--ping` | 检查常驻托盘是否在线 |

也支持等号写法：`--alert="内容"`、`--source="来源"`。

> 告警仅保存在内存中（最多保留最新 200 条），重启 PersonalHub 后清空。

---

## 2. 退出码

| 退出码 | 含义 |
| --- | --- |
| `0` | 成功送达常驻托盘 |
| `1` | 托盘未运行或 Named Pipe 通信失败 |
| `2` | 参数错误（如空消息、参数冲突或未知参数） |

---

## 3. 调用示例

### PowerShell
```powershell
# 直接发送提醒（配置 PATH 转发器后可直接写 PersonalHub，否则写完整路径）
PersonalHub --alert "Cookie 已过期" --source "SignIn"

# 需要同步读取退出码时（因 winexe 默认不阻塞 PowerShell）
$p = Start-Process -FilePath "PersonalHub" `
    -ArgumentList @('--alert', 'Cookie 已过期', '--source', 'SignIn') `
    -Wait -PassThru
$p.ExitCode

# 清除全部提醒 / 检查在线
PersonalHub --clear
$ping = Start-Process -FilePath "PersonalHub" -ArgumentList @('--ping') -Wait -PassThru
$ping.ExitCode
```

### CMD / BAT
```bat
start "" /wait PersonalHub --alert "签到失败" --source "SignIn"
echo %ERRORLEVEL%

start "" /wait PersonalHub --clear
```

### Python
```python
import subprocess

res = subprocess.run(
    ["PersonalHub", "--alert", "任务异常", "--source", "MyJob"],
    check=False,
)
print(res.returncode)
```

---

## 4. 底层管道协议（供直连开发参考）

- 管道名：`PersonalHub_IPC_S<SessionId>_<UserSID>`
- 协议版本：`1`（`BinaryWriter` / `BinaryReader`，UTF-8）
- 请求包：`byte(1)` → `string(cmd)`（`ALERT` / `CLEAR` / `PING`）→ `string(source)` → `string(message)`
- 响应包：`byte(status)`（`0`=OK、`1`=未知命令、`2`=错误）→ `string(reply)`
