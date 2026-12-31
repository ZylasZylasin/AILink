> 作者：Zylas ｜ GitHub：https://github.com/ZylasZylasin ｜ 个人站：https://www.zzoppi.top

# AILink 工作区导航（AI 网络专属链路）

**简体中文** ｜ [English](README.en.md)

当前版本：**V14** ｜ 最新交付包：`04-交付包\V14-*.zip` ｜ 可运行程序：`03-程序\AILink\AILink.exe`

一个 Windows 10/11 x64 桌面软件：可填写代理、导入订阅/二维码/节点链接/WireGuard 配置，或让第三方 VPN 按进程加速；AI 通过命令行（CLI）或 MCP 按需调用，只让点名交给它的任务走专线。

## 目录结构

```
AI网络请求专属链路开发\
├─ AGENTS.md                 项目规则（固定在根）
├─ README.md                 本导航
├─ 记忆\                     项目记忆（固定在根）
├─ _back\                    修改前备份（隐藏）
├─ 01-源码\src\              完整 C# 源码（AILink、AILink.Guard）
├─ 02-文档\docs\             使用说明、AI 接入、安全边界与兼容性
├─ 03-程序\
│   ├─ AILink\               当前可运行程序（V7）：AILink.exe、AILink.Guard.exe、zxing.dll、core\mihomo.exe、git\
│   └─ 历史版本\             AILinkV2 ~ AILinkV7 构建目录
├─ 04-交付包\                V1 ~ V7 发布 zip
├─ 05-测试\                  TestMain.cs、mock_servers.py、run-tests.ps1；记录\、临时\
├─ 06-构建\                  build.ps1、package.ps1、.tools\（构建依赖，不交付）
└─ 07-第三方工具\            Clash Verge Rev v2.6.0 Windows x64 安装包（官方 GitHub 资产，SHA-256 已校验）
```

## 快速开始

1. 双击 `03-程序\AILink\AILink.exe` 打开主窗口（深色中文界面，14 个功能页）。
2. 「线路配置」添加代理（可一键添加 Clash Verge 本机端口 127.0.0.1:7897），或「订阅管理」粘贴订阅链接/识别二维码，或「线路配置」导入 WireGuard 配置。
3. 「AI 接入」查看客户端令牌与 CLI/MCP 示例；「权限管理」决定 AI 能看哪些节点、能否选线/测速。
4. 「安全中心」控制安全模式总开关、每功能独立开关、封锁范围、紧急封锁与人工解锁、固定出口预期 IP、系统级防漏保护。
5. 「线路策略」按功能/网站/AI客户端/项目配置选线模式与记忆方式；「方案管理」保存/应用/导入/导出整套配置。

详细说明见 `02-文档\docs\使用说明.md`、`02-文档\docs\AI接入.md`、`02-文档\docs\安全边界与兼容性.md`。

## 构建 / 打包 / 测试

```powershell
# 构建到 03-程序\AILink（默认输出）
powershell -ExecutionPolicy Bypass -File 06-构建\build.ps1 -OutName AILink

# 打包到 04-交付包\Vx-yyyyMMddHHmmss.zip 并解压校验
powershell -ExecutionPolicy Bypass -File 06-构建\package.ps1 -Version V8 -RuntimeDir AILink

# 重新编译并运行全部测试（单元 39 / Guard 2 / 端到端 23）
powershell -ExecutionPolicy Bypass -File 05-测试\run-tests.ps1
```

构建依赖（Roslyn、ZXing.Net、mihomo、MinGit）位于 `06-构建\.tools\`，不随交付包分发。

## 版本更新记录

- **V14**：补齐待办能力——`cli http`（任意方法/头/body/cookie jar）、`cli upload`（文件上传，支持 PUT/POST）、`cli download --connections N --resume`（Range 分片多连接 + 分片续传）、`cli gateway-lease/gateway-release`（AI 自带工具用的受控本地代理租约）、浏览器 `--headless/--headed/--profile/--user-data-dir` 与 `browser-close`、动态调试端口、订阅自动更新（AutoUpdateMinutes>0 时每 60s 检查）、anytls 分享链接解析。
- **V13**：修复 `cli browser` 启动后临时代理端口被立即关闭的 bug——浏览器任务保持活动到浏览器进程退出，临时代理端口随生命周期关闭；补充自带浏览器（CDP/独立 profile/安全模式）文档。
- **V12**：修复「节点测速全部 Timeout」根因——导入 Clash 订阅时保存 `dns` 段，生成 mihomo 配置时改用订阅里的 `proxy-server-nameserver`（机场自定义 DoH）解析节点域名；此前丢弃 dns 段并使用公共 DNS，公共 DNS 返回的节点 IP 无法建立 AnyTLS 会话（`failed to create session: context deadline exceeded`）。已有订阅需在「订阅管理」点一次「更新」以写入 DnsJson。
- **V11**：随附 mihomo 内核换成与 Clash Verge Rev v2.6.0 相同的 `mihomo-windows-amd64-v2` v1.19.35 构建（原为 `compatible` 变体）；模板对齐增加 `ipv6: true`。
- **V10**：节点「诊断选中」新增脱敏字段清单（显示节点实际配置字段如 sni/alpn/client-fingerprint/skip-cert-verify 等，密码类一律 `***`），用于与 Clash Verge 加载的节点参数做对照排查。
- **V9**：修复 `cli fetch`/下载的 HTTPS 请求报「调用 SSPI 失败」——SslStream 显式启用 TLS 1.2/1.3（原无参重载在 .NET Framework 4.8 默认只到 TLS 1.0）；进程启动统一设置 ServicePointManager.SecurityProtocol；文档补充 17900/17901 网关使用每任务临时凭据、不接受客户端令牌的说明。
- **V8**：对照 Clash Verge Rev v2.6.0 源码对齐测速默认值——默认延迟测试链接改为 `http://cp.cloudflare.com/generate_204`、超时 10000 ms，mihomo 增加 `unified-delay: true`；旧配置中仍为旧默认值（gstatic / 5000）的自动迁移。
- **V7**：anytls 缺少 `client-fingerprint` 时自动补 `chrome`（uTLS）；测速失败抓取 mihomo 日志错误详情显示到「状态/错误」列；节点诊断分 TLS1.2/1.3、仅1.3、仅1.2 尝试并给结论。
- **V6**：节点管理新增「诊断选中」（DNS/TCP/TLS）；mihomo info 日志写入 `数据目录\logs\mihomo.log`，「日志」页可打开；DNS 节点解析保留公共 DNS 与 DoH。
- **V5**：测速并行（最多 12 并发）并显示进度；节点列表新增「状态/错误」列；内核启用 DNS。
- **V4**：启动始终拉起 mihomo；修复节点数组字段（如 `alpn`）导致内核配置无效；新增内核日志与「重启内核」按钮。
- **V3**：高对比自绘勾选框（已勾选亮蓝底白对勾），权限页节点勾选列表同步优化。
- **V2**：修复定时重建页面造成的闪烁；修正默认窗口布局；订阅下载启用 TLS 1.2 与多线路回退。
- **V1**：首版（主界面、订阅/代理/WireGuard、CLI/MCP、策略引擎、安全模式、系统级防漏）。

## 测试情况

- 单元 39 项、Guard dry-run 2 项、端到端 23 项全部通过（本地 mock 服务器）。
- 未实测：真实订阅节点可用性（当前用户订阅 all anytls 节点 TLS 握手超时）、真实 GitHub 推送、Windows 11、管理员写入防火墙规则、外部 VPN 联动、OpenVPN（未集成）。


---

## 关于作者

**Zylas（ZylasZylasin）** — 全栈开发 · 数码折腾 · AI 工具实践

- GitHub：https://github.com/ZylasZylasin
- 个人网站：https://www.zzoppi.top
- 联系：zylas.zzoppi@outlook.com

本项目基于 [MIT License](LICENSE) 开源。
