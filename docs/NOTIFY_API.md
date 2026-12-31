# PersonalHub 外部脚本消息提醒接口说明

供其他脚本（PowerShell、BAT、Python 等）在任务报错或完成时通知 PersonalHub 托盘中心变色（保留灰/绿权限外圈，仅切换中心圆点颜色，**不弹气泡/Toast 通知**）：

- **红色中心点**（`#EF4444`）：存在未读**错误提醒**（`--alert`）
- **蓝色中心点**（`#3B82F6`）：无错误，存在未读**完成提示**（`--done`）
- **白色中心点**：无未读提醒
- **优先级**：同时存在错误与完成提示时优先显示红点；清除所有错误后若仍有未读完成提示，中心点自动切换为蓝点。

基础特性：
- 运行方式：`/target:winexe`，调用时无黑框闪屏
- 跨权限支持：底层使用 Named Pipe（ACL 仅放行当前用户 SID 与 Administrators），普通权限脚本可直接通知管理员权限运行的 PersonalHub
- 可选短命令部署：可将 `tools/PersonalHubShim.cs` 编译为 `PersonalHub.exe` 放到用户 `PATH` 中的独立 `bin` 目录（如 `..\bin\PersonalHub.exe`），避免把整个项目目录和 `rebuild.bat` 暴露到 `PATH`；转发器按顺序查找目标程序：环境变量 `PERSONALHUB_EXE` → 同级 `PersonalHub.target.txt` → 相对路径 `..\PersonalHub\PersonalHub.exe`

---

## 1. 命令参数

| 参数 | 说明 |
| --- | --- |
| `--alert "<内容>"` | 新增一条**错误提醒**并将托盘中心切换为红点 |
| `--done "<内容>"` | 新增一条**完成提示**（若当前无未读错误，托盘中心切换为蓝点） |
| `--source "<来源名>"` | 可选，与 `--alert` / `--done` 配合标记脚本或任务名（未传时显示为“未指定”） |
| `--clear` | 清空全部提醒，托盘中心恢复白色 |
| `--clear=error` / `--clear=done` | 仅清空错误提醒或仅清空完成提示（亦支持 `--clear error` / `--clear done`） |
| `--ping` | 检查常驻托盘是否在线 |

也支持等号写法：`--alert="内容"`、`--done="内容"`、`--source="来源"`。

> 提醒仅保存在内存中（最多保留 200 条，达上限时优先淘汰最旧的完成提示以保护未读错误），重启 PersonalHub 后清空。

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
# 发送错误提醒（配置 PATH 转发器后可直接写 PersonalHub，否则写完整路径）
PersonalHub --alert "Cookie 已过期" --source "SignIn"

# 发送完成提示
PersonalHub --done "训练完成，测试集准确率 94.2%" --source "TrainJob"

# 需要同步读取退出码时（因 winexe 默认不阻塞 PowerShell）
$p = Start-Process -FilePath "PersonalHub" `
    -ArgumentList @('--done', '任务执行完毕', '--source', 'MyJob') `
    -Wait -PassThru
$p.ExitCode

# 清除全部 / 仅清除完成提示 / 检查在线
PersonalHub --clear
PersonalHub --clear=done
$ping = Start-Process -FilePath "PersonalHub" -ArgumentList @('--ping') -Wait -PassThru
$ping.ExitCode
```

### CMD / BAT
```bat
start "" /wait PersonalHub --alert "签到失败" --source "SignIn"
echo %ERRORLEVEL%

start "" /wait PersonalHub --done "备份完成" --source "Backup"
start "" /wait PersonalHub --clear=done
```

### Python
```python
import subprocess

# 发送错误提醒
res = subprocess.run(
    ["PersonalHub", "--alert", "任务异常", "--source", "MyJob"],
    check=False,
)

# 发送完成提示
res = subprocess.run(
    ["PersonalHub", "--done", "批处理已完成 (120/120)", "--source", "MyJob"],
    check=False,
)
print(res.returncode)
```

---

## 4. 底层管道协议（供直连开发参考）

- 管道名：`PersonalHub_IPC_S<SessionId>_<UserSID>`
- 协议版本：`1`（`BinaryWriter` / `BinaryReader`，UTF-8）
- 请求包：`byte(1)` → `string(cmd)`（`ALERT` / `DONE` / `CLEAR` / `PING`）→ `string(source)` → `string(message)`（当 `cmd="CLEAR"` 时，`message` 为空或 `"all"` 表示清空全部，`"error"` 表示仅清错误，`"done"` 表示仅清完成）
- 响应包：`byte(status)`（`0`=OK、`1`=未知命令、`2`=错误）→ `string(reply)`

---

## 5. 本机 HTTP Webhook 接口（可选，默认关闭）

适合只支持 HTTP Webhook 推送的本地自动化工具、WSL / Docker 内脚本等场景。底层使用原生 `TcpListener` 仅绑定 `127.0.0.1` 回环地址，普通权限即可监听，不暴露到局域网或公网。

### 开启与配置
- 在托盘右键 `设置 → 通用` 中勾选 **本机 HTTP 通知** 即可立即生效（默认端口 `18765`，可在设置页修改，配置持久化保存在 `settings.ini` 的 `alerts.httpEnabled` / `alerts.httpPort`）。
- 可选鉴权：默认免 Token；如需启用，可在 `settings.ini` 中手动添加 `alerts.httpToken=你的密钥`，启用后请求需携带 `X-Token`、`Authorization: Bearer <密钥>`、`?token=<密钥>` 或 JSON 中的 `token` 字段。
- 跨站防护：自动拦截携带 `Origin` 请求头的浏览器跨站请求（返回 `403`），防止网页脚本向本地伪造通知。

### 路由列表

| 路由 | 方法 | 行为 |
| --- | --- | --- |
| `/alert`（或 `/error`） | `POST` / `GET` | 强制写入**错误提醒**（托盘中心红点） |
| `/done`（或 `/complete`） | `POST` / `GET` | 强制写入**完成提示**（无错误时托盘中心蓝点） |
| `/notify`（或 `/`） | `POST` / `GET` | **智能分流**：优先识别 `level` / `type` 字段（`error`/`done`）；未传时根据标题与正文是否命中失败/错误/异常/超时等关键词自动判为红点或蓝点 |
| `/ping`（或 `/health`） | `GET` | 健康检查，返回 `200 OK` `{"ok":true,"status":"pong"}` |
| `/clear` | `POST` / `GET` | 清空提醒（支持 `?scope=done` / `?scope=error` 或 JSON `{"scope":"done"}`） |

### 载荷字段兼容
- 支持 JSON（`application/json`）、表单（`application/x-www-form-urlencoded`）、纯文本（`text/plain`）以及 URL Query 参数。
- 常见 Webhook 字段自动映射：
  - 来源：`source` / `src` / `app` / `name`，未传时自动使用 `title`（或默认 `"Webhook"`）
  - 正文：`message` / `content` / `text` / `body` / `msg` / `desp`（亦兼容 `{"content":{"text":"..."}}` 等常见嵌套结构）
  - 若 URL 已带 `?source=名称`，则保留该来源并将 `title` 与 `content` 合并展示。

### 调用示例

```powershell
# 常见 {"title", "content"} Webhook：自动识别为完成（蓝点）或错误（红点）
Invoke-RestMethod -Method Post -Uri "http://127.0.0.1:18765/notify" `
    -ContentType "application/json; charset=utf-8" `
    -Body '{"title":"定时任务","content":"全部执行完成"}'

# 强制触发红点告警
Invoke-RestMethod -Method Post -Uri "http://127.0.0.1:18765/alert" `
    -ContentType "application/json; charset=utf-8" `
    -Body '{"title":"备份脚本","content":"目标磁盘空间不足"}'

# 健康检查
Invoke-RestMethod -Uri "http://127.0.0.1:18765/ping"
```

```python
import urllib.request, json

req = urllib.request.Request(
    "http://127.0.0.1:18765/notify",
    data=json.dumps({"title": "TrainJob", "content": "Epoch 10 完成，F1=0.94"}).encode("utf-8"),
    headers={"Content-Type": "application/json; charset=utf-8"},
    method="POST",
)
with urllib.request.urlopen(req, timeout=3) as resp:
    print(resp.read().decode("utf-8"))
```
