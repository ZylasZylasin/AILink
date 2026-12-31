> Author: Zylas ｜ GitHub: https://github.com/ZylasZylasin ｜ Website: https://www.zzoppi.top

# AILink — Workspace Guide (dedicated network path for AI)

**English** ｜ [简体中文](README.md)

Current version: **V14** ｜ Latest delivery package: `04-交付包\V14-*.zip` ｜ Runnable program: `03-程序\AILink\AILink.exe`

A Windows 10/11 x64 desktop app: fill in a proxy, import a subscription / QR code / node link / WireGuard config, or let a third-party VPN accelerate traffic per process. AI calls it on demand via the command line (CLI) or MCP, so only the tasks explicitly handed to it use the dedicated route.

## Directory Structure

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

## Quick Start

1. Double-click `03-程序\AILink\AILink.exe` to open the main window (dark Chinese-language UI, 14 feature pages).
2. Use "线路配置" (Route Configuration) to add a proxy (one click adds Clash Verge's local port 127.0.0.1:7897), or "订阅管理" (Subscription Management) to paste a subscription link / scan a QR code, or "线路配置" to import a WireGuard config.
3. "AI 接入" (AI Access) shows the client token and CLI/MCP examples; "权限管理" (Permissions) decides which nodes AI can see and whether it may pick routes or run speed tests.
4. "安全中心" (Security Center) controls the safety-mode master switch, independent per-feature switches, block scope, emergency block and manual unblock, expected IP for the fixed exit, and system-level leak protection.
5. "线路策略" (Route Policy) configures the route-selection mode and memory mode per feature / website / AI client / project; "方案管理" (Profiles) saves, applies, imports and exports a complete configuration set.

For details see `02-文档\docs\使用说明.md`, `02-文档\docs\AI接入.md`, `02-文档\docs\安全边界与兼容性.md`.

## Build / Package / Test

```powershell
# 构建到 03-程序\AILink（默认输出）
powershell -ExecutionPolicy Bypass -File 06-构建\build.ps1 -OutName AILink

# 打包到 04-交付包\Vx-yyyyMMddHHmmss.zip 并解压校验
powershell -ExecutionPolicy Bypass -File 06-构建\package.ps1 -Version V8 -RuntimeDir AILink

# 重新编译并运行全部测试（单元 39 / Guard 2 / 端到端 23）
powershell -ExecutionPolicy Bypass -File 05-测试\run-tests.ps1
```

Build dependencies (Roslyn, ZXing.Net, mihomo, MinGit) live in `06-构建\.tools\` and are not shipped in delivery packages.

## Version History

- **V14**: Filled in the remaining TODO capabilities — `cli http` (arbitrary method/headers/body/cookie jar), `cli upload` (file upload, supports PUT/POST), `cli download --connections N --resume` (Range-based multi-connection chunking + per-chunk resume), `cli gateway-lease/gateway-release` (a controlled local proxy lease for AI's own tools), browser `--headless/--headed/--profile/--user-data-dir` and `browser-close`, dynamic debugging port, automatic subscription update (checked every 60s when AutoUpdateMinutes>0), and anytls share-link parsing.
- **V13**: Fixed the bug where the temporary proxy port was closed immediately after `cli browser` started — browser tasks now stay alive until the browser process exits, and the temporary proxy port closes with that lifecycle; added docs for the bundled browser (CDP / dedicated profile / safety mode).
- **V12**: Fixed the root cause of "all node speed tests Timeout" — the `dns` section is now saved when importing a Clash subscription, and the generated mihomo config uses the subscription's `proxy-server-nameserver` (the provider's custom DoH) to resolve node domains; previously the dns section was discarded and public DNS was used, and the node IPs returned by public DNS could not establish an AnyTLS session (`failed to create session: context deadline exceeded`). Existing subscriptions need one click on "更新" (Update) in "订阅管理" to write DnsJson.
- **V11**: The bundled mihomo core is now the same `mihomo-windows-amd64-v2` v1.19.35 build used by Clash Verge Rev v2.6.0 (previously the `compatible` variant); the template alignment added `ipv6: true`.
- **V10**: "诊断选中" (Diagnose Selected) on a node now includes a redacted field list (shows the node's actual config fields such as sni/alpn/client-fingerprint/skip-cert-verify, with all password-like values shown as `***`), for comparing node parameters against what Clash Verge loads when troubleshooting.
- **V9**: Fixed "调用 SSPI 失败" (SSPI call failed) on HTTPS requests in `cli fetch`/downloads — SslStream now explicitly enables TLS 1.2/1.3 (the original parameterless overload only went up to TLS 1.0 on .NET Framework 4.8); process startup sets ServicePointManager.SecurityProtocol uniformly; docs now state that the 17900/17901 gateway uses per-task temporary credentials and does not accept the client token.
- **V8**: Aligned speed-test defaults with the Clash Verge Rev v2.6.0 source — the default latency test URL is now `http://cp.cloudflare.com/generate_204` with a 10000 ms timeout, and mihomo gets `unified-delay: true`; old configs still carrying the old defaults (gstatic / 5000) migrate automatically.
- **V7**: anytls now auto-fills `chrome` (uTLS) when `client-fingerprint` is missing; on speed-test failure, mihomo log error details are captured and shown in the "状态/错误" (Status/Error) column; node diagnosis tries TLS1.2/1.3, 1.3-only and 1.2-only and reports a conclusion.
- **V6**: Node management gains "诊断选中" (DNS/TCP/TLS); mihomo info logs are written to `数据目录\logs\mihomo.log` and can be opened from the "日志" (Logs) page; node DNS resolution keeps both public DNS and DoH.
- **V5**: Parallel speed tests (up to 12 concurrent) with progress display; the node list gains a "状态/错误" (Status/Error) column; DNS enabled in the core.
- **V4**: Always start mihomo on launch; fixed invalid core configs caused by node array fields (such as `alpn`); added core logs and a "重启内核" (Restart Core) button.
- **V3**: High-contrast custom-drawn checkboxes (checked = white tick on bright blue), with the same optimization applied to the node checklist on the permissions page.
- **V2**: Fixed flicker caused by timed page rebuilds; corrected the default window layout; subscription downloads now enable TLS 1.2 and multi-route fallback.
- **V1**: First release (main UI, subscriptions/proxy/WireGuard, CLI/MCP, policy engine, safety mode, system-level leak protection).

## Test Status

- Unit 39, Guard dry-run 2, and end-to-end 23 — all passing (local mock servers).
- Not yet tested: availability of real subscription nodes (the current user's subscription has all anytls nodes timing out on the TLS handshake), real GitHub push, Windows 11, writing firewall rules as administrator, external VPN interop, OpenVPN (not integrated).


---

## About the Author

**Zylas (ZylasZylasin)** — Full-stack development · Gadget tinkering · AI tooling in practice

- GitHub: https://github.com/ZylasZylasin
- Personal website: https://www.zzoppi.top
- Contact: zylas.zzoppi@outlook.com

This project is open source under the [MIT License](LICENSE).
