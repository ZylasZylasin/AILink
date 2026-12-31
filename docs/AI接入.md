> 作者：Zylas ｜ GitHub：https://github.com/ZylasZylasin ｜ 个人站：https://www.zzoppi.top

# AILink AI 接入指南（CLI / MCP）

AI 不需要了解节点、代理协议或你的订阅链接；它只需要一枚客户端令牌，以及「使用 AILink」的指令。

## 1. 获取客户端令牌

打开主窗口 →「AI 接入」→ 选中客户端 →「显示完整令牌」。把令牌设置到环境变量 `AILINK_TOKEN`，或通过 `--token` 参数传入。也可用 `--client <客户端id或名称>` 选择已有客户端。

## 2. 命令行 CLI

`AILink.exe cli <命令>`。如果主程序未运行，CLI 会自动启动它（最小化到托盘）并等待控制接口就绪。所有命令输出一行 JSON。

| 命令 | 说明 |
|---|---|
| `AILink.exe cli status` | 安全模式、内核、端口、活动任务状态 |
| `AILink.exe cli nodes` | 列出该客户端被授权可见的节点/代理/线路，含延迟与可用性 |
| `AILink.exe cli latency [nodeId...]` | 刷新延迟（需要权限、安全模式未全局封锁）；不传 id 则测全部可见节点 |
| `AILink.exe cli select <function> <nodeId>` | 为某功能选择线路（受锁定规则与安全模式约束） |
| `AILink.exe cli route-info --function fetch [--host github.com] [--project id]` | 查看某功能/站点的生效策略、候选线路、是否锁定 |
| `AILink.exe cli fetch <url> [--max-bytes N] [--project id] [--function fetch]` | 通过专线 GET 网页/API，返回状态码、类型、正文 |
| `AILink.exe cli download <url> [--dest path] [--project id]` | 通过专线下载文件（带进度字节记录） |
| `AILink.exe cli git -- <git 参数...> [--cwd path] [--project id] [--url repoUrl]` | 通过专线执行 git（clone/pull/push 等），自动使用随附 MinGit 与本机网关 |
| `AILink.exe cli browser <url> [--project id]` | 启动走专线的独立浏览器会话 |
| `AILink.exe cli tasks [--limit N]` | 最近任务 |
| `AILink.exe cli cancel <taskId>` | 取消任务 |
| `AILink.exe cli logs [--limit N]` | 最近日志 |

示例：

```powershell
$env:AILINK_TOKEN = "<客户端令牌>"
AILink.exe cli fetch https://api.github.com/repos/owner/repo
AILink.exe cli download https://github.com/owner/repo/releases/download/v1/app.zip --dest D:\app.zip
AILink.exe cli git -- clone https://github.com/owner/repo.git D:\repo
AILink.exe cli git -- -C D:\repo push
```

## 3. MCP（stdio）

`AILink.exe mcp` 启动 MCP stdio 服务（JSON-RPC 2.0，换行分隔），需要 `AILINK_TOKEN` 环境变量。暴露的工具：

| 工具 | 说明 |
|---|---|
| `ailink_status` | 状态 |
| `ailink_list_nodes` | 可见线路 |
| `ailink_refresh_latency` | 刷新延迟（可选 `nodeIds`） |
| `ailink_select_route` | 选择线路（`function`, `nodeId`） |
| `ailink_route_info` | 查看生效策略 |
| `ailink_fetch_url` | 读取网址（`url`, 可选 `function`/`projectId`/`maxBytes`） |
| `ailink_download_file` | 下载文件（`url`, 可选 `dest`/`projectId`） |
| `ailink_git` | 执行 git（`args`, 可选 `cwd`/`projectId`/`url`） |
| `ailink_browser_open` | 启动走专线浏览器（`url`） |
| `ailink_task_list` | 任务列表 |
| `ailink_task_cancel` | 取消任务 |

MCP 客户端配置示例：

```json
{
  "mcpServers": {
    "ailink": {
      "command": "E:\\path\\to\\AILink\\AILink.exe",
      "args": ["mcp"],
      "env": { "AILINK_TOKEN": "<客户端令牌>" }
    }
  }
}
```

## 4. 权限与拒绝码

- `UNAUTHORIZED`：令牌无效。
- `PERMISSION_DENIED`：该客户端未被授权该功能。
- `ROUTE_LOCKED`：该功能线路已由安全模式或用户锁定，AI 无权更换。
- `NODE_NOT_ALLOWED`：节点不在该客户端可见范围或该功能允许范围内。
- `SAFE_BLOCKED`：安全封锁中，需在主窗口人工解锁。
- `SAFE_MODE_NO_FAILOVER`：安全模式下禁止故障转移。
- `SAFE_MODE_NO_DIRECT`：安全模式下禁止直连。
- `FIXED_EGRESS_UNCONFIGURED` / `EGRESS_MISMATCH`：固定出口未配置/实际出口不符，任务被拒绝。
- `NEEDS_CONFIRM`：策略设为每次询问。
- `BROWSER_NOT_ISOLATABLE`：安全模式下浏览器未配置独立可执行路径，拒绝启动。

## 5. 设计约定

- AI 只能使用被授权可见的节点；未暴露节点不出现在列表中。
- AI 可以在授权范围内选线、刷新延迟，但不能解除封锁、不能修改权限、不能关闭安全模式。
- 所有安全判断都在 AILink 内部执行，不依赖 AI 自觉。

## 6. 关于本地网关端口 17900 / 17901

- `127.0.0.1:17900`（HTTP 代理）与 `127.0.0.1:17901`（SOCKS5）是 AILink **内部任务网关**：每次 `cli fetch/download/git/browser` 时，由 AILink 为本次任务生成一次性用户名（任务 id）和随机密码，任务结束即失效。它不接受 AI 客户端令牌，也不对外暴露固定账号密码。
- AI/脚本应通过 `AILink.exe cli …` 或 MCP 工具发起请求，不要自行连接 17900/17901。控制接口（17902）才使用客户端令牌（`X-AILink-Token` 或 `--token`）。
- 如确实需要让某个外部程序（如浏览器、node 脚本）直接使用代理，请告知，可另做「受控网关账号」功能（带权限与撤销）。

## 7. 自带浏览器（需要登录 / JS 的场景）

- 命令：`AILink.exe cli browser <url>`。会用「浏览器路径」（普通模式）或「受保护浏览器路径」（安全模式）启动独立 profile 的浏览器，并自动带上只属于该任务的临时代理端口（`--proxy-server=http://127.0.0.1:<port>`），浏览器的全部流量走 AILink 选中的节点。
- 返回 JSON 含 `debugPort`（默认 9222）与 `task`；可用 CDP `http://127.0.0.1:<debugPort>/json` 接管（如 Playwright `connectOverCDP`）。
- 浏览器任务在浏览器进程退出前保持 `running`，其临时代理端口随浏览器退出而关闭；不要在浏览器仍在使用时取消该任务。
- 安全模式下使用「受保护浏览器路径」的独立浏览器；普通模式使用「浏览器路径」。
- 每次 `cli browser` 使用全新 profile（`%LOCALAPPDATA%\AILink\browser\<taskId>`），登录态不跨任务保留；需要保持登录请在同一个浏览器会话内完成。

## 8. V14 新增：HTTP / 上传 / 分片下载 / 网关租约 / 浏览器模式

- `cli http <url> [--method GET|POST|PUT|DELETE|HEAD] [--header "K: V"]... [--data text] [--data-file path] [--cookie-jar name] [--max-bytes N]`
  - 支持任意 HTTP 方法、自定义头、请求体；`--cookie-jar <name>` 会把 Set-Cookie 存到 `%LOCALAPPDATA%\AILink\cookies\<name>.json`，下次调用自动带上。
  - 返回 `status` / `headers` / `body` / `task`。
- `cli upload <localFile> <url> [--method PUT|POST] [--header ...] [--cookie-jar name]`：把本地文件作为请求体上传（单请求上传，适合预签名 URL / OSS PutObject）。
- `cli download <url> [--dest path] [--connections N] [--resume]`：服务器支持 `Accept-Ranges: bytes` 时，`--connections 4` 用 4 条并行 Range 请求分片下载；`--resume` 跳过已完成的分片（分片文件 `dest.part0..N`，成功后合并并清理）。
- `cli gateway-lease [--minutes 30] [--node id] [--function fetch]`：用客户端令牌换取**短时本地代理租约**，返回：
  - `httpProxy` / `socks5Proxy`（带任务级用户名密码的 17900/17901 URL）；
  - `loopbackHttpProxy`（免认证、仅 127.0.0.1、租约专属的临时端口，可直接给 Chromium `--proxy-server`）；
  - `leaseId`、`nodeId`、`expiresAt`。`cli gateway-release <leaseId>` 可提前释放；到期自动失效。
  - 租约按该客户端的权限/策略选线，不触发安全模式锁线（错误只返回 502）。
- `cli browser <url> [--headless|--headed] [--profile name | --user-data-dir path]`：`--headless` 用 `--headless=new` 无头启动，`--headed` 有头（默认，风控更友好）；`--profile name` → 固定目录 `%LOCALAPPDATA%\AILink\browser\p_<name>`（登录态跨任务保留）；`--user-data-dir <path>` → 用指定绝对/相对路径作 Chrome user-data-dir（同样保留登录态；优先级高于 --profile）。返回 `profileDir` 便于确认实际目录。`cli browser-close <taskId>` 关闭对应浏览器。
- `cli browser` 的 `debugPort` 会自动避开被占用端口（从设置值开始找空闲端口并返回实际值）。
- 订阅自动更新：`Subscription.AutoUpdateMinutes` > 0 时，主程序每 60 秒检查一次，到期在后台执行「更新订阅」。
- 分享链接 `anytls://password@host:port?sni=...&alpn=h2,http/1.1&client-fingerprint=chrome#name` 现在可直接导入（Clash YAML 之外）。
