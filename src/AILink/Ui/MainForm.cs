using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AILink
{
    public class MainForm : Form
    {
        private Panel _content;
        private Label _statusPill;
        private Label _toast;
        private Button _emergencyBtn;
        private string _page = "overview";
        private readonly Dictionary<string, Button> _nav = new Dictionary<string, Button>();
        private System.Windows.Forms.Timer _timer;
        private DateTime _lastAutoSubCheck = DateTime.MinValue;
        private int _autoSubBusy = 0;
        private NotifyIcon _tray;
        private bool _reallyExit = false;
        private int _y;
        private Label _ovSafe, _ovCore, _ovGw, _ovNodes;
        private DataGridView _ovTasks, _ovLogs, _tasksGrid;
        private Label _secStatus;
        private Button _secToggle;
        private string _ovSig = "", _taskSig = "";

        private static readonly string[][] NavItems = new string[][]
        {
            new[] { "overview", "运行总览" },
            new[] { "nodes", "节点管理" },
            new[] { "subs", "订阅管理" },
            new[] { "lines", "线路配置" },
            new[] { "ai", "AI 接入" },
            new[] { "perms", "权限管理" },
            new[] { "rules", "线路策略" },
            new[] { "funcs", "功能策略" },
            new[] { "sites", "敏感网站" },
            new[] { "tasks", "任务与下载" },
            new[] { "security", "安全中心" },
            new[] { "schemes", "方案管理" },
            new[] { "logs", "日志" },
            new[] { "settings", "设置" }
        };

        public MainForm(bool minimized)
        {
            Text = "AILink · AI 网络专属链路";
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.F;
            Size = new Size(1200, 780);
            MinimumSize = new Size(1020, 660);
            StartPosition = FormStartPosition.CenterScreen;

            BuildChrome();
            BuildTray();

            Load += (s, e) =>
            {
                LocalGateway.Instance.Start();
                ControlServer.Instance.Start();
                Task.Run(() => { try { CoreManager.Instance.Sync(); } catch (Exception ex) { ConfigStore.Log("core", "启动内核异常: " + ex.Message, "error"); } });
                Nav("overview");
            };
            Shown += (s, e) => { if (minimized) { Hide(); } };

            _timer = new System.Windows.Forms.Timer { Interval = 2000 };
            _timer.Tick += (s, e) =>
            {
                UpdateTop();
                RefreshLive();
                CheckAutoSubscriptionUpdate();
            };
            _timer.Start();
        }

        private void BuildChrome()
        {
            var top = new Panel { Dock = DockStyle.Top, Height = 58, BackColor = Theme.PanelBg };
            var title = Theme.L("AILink", Theme.Accent, new Font("Microsoft YaHei UI", 14f, FontStyle.Bold));
            title.Location = new Point(16, 14);
            top.Controls.Add(title);
            var sub = Theme.L("AI 网络专属链路", Theme.Muted, Theme.FSmall);
            sub.Location = new Point(16 + title.PreferredWidth + 10, 21);
            top.Controls.Add(sub);

            _statusPill = Theme.L("", Theme.Good, Theme.FB);
            _statusPill.Location = new Point(430, 19);
            top.Controls.Add(_statusPill);

            _toast = Theme.L("", Theme.Muted, Theme.FSmall);
            _toast.Location = new Point(720, 21);
            top.Controls.Add(_toast);

            _emergencyBtn = Theme.B("⛔ 紧急封锁网络", (s, e) => { SafeMode.EmergencyBlock(); UpdateTop(); RefreshLive(); }, Color.FromArgb(120, 30, 30), Color.White, 140);
            _emergencyBtn.Location = new Point(this.ClientSize.Width - 170, 13);
            _emergencyBtn.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            top.Controls.Add(_emergencyBtn);

            Controls.Add(top);

            var left = new Panel { Dock = DockStyle.Left, Width = 176, BackColor = Theme.PanelBg };
            int y = 10;
            foreach (var it in NavItems)
            {
                var key = it[0];
                var btn = new Button
                {
                    Text = it[1], Left = 8, Top = y, Width = 160, Height = 32, FlatStyle = FlatStyle.Flat,
                    BackColor = Theme.PanelBg, ForeColor = Theme.Muted, Font = Theme.F, TextAlign = ContentAlignment.MiddleLeft,
                    Padding = new Padding(10, 0, 0, 0), Cursor = Cursors.Hand, TabStop = false
                };
                btn.FlatAppearance.BorderSize = 0;
                btn.Click += (s, e) => Nav(key);
                left.Controls.Add(btn);
                _nav[key] = btn;
                y += 35;
            }
            Controls.Add(left);

            _content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg };
            Controls.Add(_content);
            _content.BringToFront();
        }

        private void BuildTray()
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("打开主窗口", null, (s, e) => ShowMain());
            menu.Items.Add("紧急封锁网络", null, (s, e) => { SafeMode.EmergencyBlock(); UpdateTop(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, (s, e) => { _reallyExit = true; Close(); });
            _tray = new NotifyIcon { Icon = SystemIcons.Shield, Text = "AILink · AI 网络专属链路", Visible = true, ContextMenuStrip = menu };
            _tray.DoubleClick += (s, e) => ShowMain();
        }

        private void ShowMain()
        {
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_reallyExit && ConfigStore.Config.Settings.CloseToTray && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                return;
            }
            try { _timer.Stop(); } catch { }
            try { if (_tray != null) { _tray.Visible = false; _tray.Dispose(); } } catch { }
            try { CoreManager.Instance.Stop(); } catch { }
            try { LocalGateway.Instance.Stop(); } catch { }
            try { ControlServer.Instance.Stop(); } catch { }
            base.OnFormClosing(e);
        }

        private void CheckAutoSubscriptionUpdate()
        {
            if (DateTime.UtcNow - _lastAutoSubCheck < TimeSpan.FromSeconds(60)) return;
            _lastAutoSubCheck = DateTime.UtcNow;
            if (System.Threading.Interlocked.CompareExchange(ref _autoSubBusy, 1, 0) != 0) return;
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var due = new List<Subscription>();
                    foreach (var sub in ConfigStore.Config.Subscriptions)
                    {
                        if (sub.AutoUpdateMinutes <= 0 || string.IsNullOrEmpty(sub.UrlEnc)) continue;
                        if (sub.UpdatedAt + (long)sub.AutoUpdateMinutes * 60000L > Json.NowMs()) continue;
                        due.Add(sub);
                    }
                    foreach (var sub in due) { try { UpdateSubscription(sub); } catch { } }
                }
                catch { }
                finally { System.Threading.Interlocked.Exchange(ref _autoSubBusy, 0); }
            });
        }

        private void UpdateTop()
        {
            var s = ConfigStore.Config.Safe;
            bool blocked = s.EmergencyBlocked || s.BlockAll || s.Locked;
            string text = (blocked ? "🔴 " : (s.GlobalEnabled ? "🟢 " : "⚪ ")) + SafeMode.Summary();
            Color color = blocked ? Theme.Bad : (s.GlobalEnabled ? Theme.Good : Theme.Muted);
            if (_statusPill.Text != text) _statusPill.Text = text;
            if (_statusPill.ForeColor != color) _statusPill.ForeColor = color;
        }

        private void Nav(string key, bool rebuild = true)
        {
            _page = key;
            _ovSafe = _ovCore = _ovGw = _ovNodes = null;
            _ovTasks = _ovLogs = _tasksGrid = null;
            _secStatus = null;
            _secToggle = null;
            _ovSig = "";
            _taskSig = "";
            foreach (var kv in _nav)
            {
                kv.Value.BackColor = kv.Key == key ? Theme.Card : Theme.PanelBg;
                kv.Value.ForeColor = kv.Key == key ? Theme.Text : Theme.Muted;
            }
            if (!rebuild) _content.Controls.Clear();
            else _content.Controls.Clear();
            Panel p;
            switch (key)
            {
                case "overview": p = PageOverview(); break;
                case "nodes": p = PageNodes(); break;
                case "subs": p = PageSubs(); break;
                case "lines": p = PageLines(); break;
                case "ai": p = PageAi(); break;
                case "perms": p = PagePerms(); break;
                case "rules": p = PageRules(); break;
                case "funcs": p = PageFuncs(); break;
                case "sites": p = PageSites(); break;
                case "tasks": p = PageTasks(); break;
                case "security": p = PageSecurity(); break;
                case "schemes": p = PageSchemes(); break;
                case "logs": p = PageLogs(); break;
                case "settings": p = PageSettings(); break;
                default: p = PageOverview(); break;
            }
            _content.Controls.Add(p);
            UpdateTop();
        }

        // In-place refresh: never clear/rebuild page controls from the timer (avoids flicker and keeps user input).
        private void RefreshLive()
        {
            if (_page == "overview") { UpdateOverviewCards(); RefreshOverviewGrids(); }
            else if (_page == "tasks") { RefreshTaskGrid(); }
            else if (_page == "security") { UpdateSecurityHeader(); }
        }

        private void UpdateOverviewCards()
        {
            var cfg = ConfigStore.Config;
            var s = cfg.Safe;
            if (_ovSafe != null)
            {
                bool blocked = s.EmergencyBlocked || s.BlockAll || s.Locked;
                string text = SafeMode.Summary();
                Color color = blocked ? Theme.Bad : (s.GlobalEnabled ? Theme.Good : Theme.Muted);
                if (_ovSafe.Text != text) _ovSafe.Text = text;
                if (_ovSafe.ForeColor != color) _ovSafe.ForeColor = color;
            }
            if (_ovCore != null)
            {
                bool run = CoreManager.Instance.Running;
                string text = run ? "运行中" : (string.IsNullOrEmpty(CoreManager.Instance.LastError) ? "未启动" : "未启动：" + CoreManager.Instance.LastError);
                Color color = run ? Theme.Good : Theme.Warn;
                if (_ovCore.Text != text) _ovCore.Text = text;
                if (_ovCore.ForeColor != color) _ovCore.ForeColor = color;
            }
            if (_ovGw != null) { string text = "HTTP " + cfg.Settings.HttpPort + " · SOCKS " + cfg.Settings.SocksPort; if (_ovGw.Text != text) _ovGw.Text = text; }
            if (_ovNodes != null) { string text = cfg.Nodes.Count + " 节点 · " + TaskManager.Instance.Active().Count + " 任务"; if (_ovNodes.Text != text) _ovNodes.Text = text; }
        }

        private string OverviewSignature()
        {
            var cfg = ConfigStore.Config;
            var sb = new StringBuilder();
            sb.Append(cfg.Tasks.Count).Append('|').Append(cfg.Logs.Count);
            foreach (var a in TaskManager.Instance.Active())
                sb.Append('|').Append(a.Record.Id).Append(':').Append(a.Record.Bytes).Append(':').Append(a.Record.State);
            if (cfg.Tasks.Count > 0)
            {
                var t = cfg.Tasks[cfg.Tasks.Count - 1];
                sb.Append('|').Append(t.State).Append(':').Append(t.Bytes).Append(':').Append(t.FinishedAt);
            }
            if (cfg.Logs.Count > 0)
            {
                var l = cfg.Logs[cfg.Logs.Count - 1];
                sb.Append('|').Append(l.Time).Append(':').Append(l.Message);
            }
            return sb.ToString();
        }

        private void RefreshOverviewGrids()
        {
            if (_ovTasks == null || _ovLogs == null) return;
            var sig = OverviewSignature();
            if (sig == _ovSig) return;
            _ovSig = sig;
            var cfg = ConfigStore.Config;
            _ovTasks.SuspendLayout();
            try
            {
                _ovTasks.Rows.Clear();
                foreach (var t in cfg.Tasks.AsEnumerable().Reverse().Take(30))
                {
                    var node = t.NodeId == "direct" ? "直连" : (ConfigStore.FindNode(t.NodeId) != null ? ConfigStore.FindNode(t.NodeId).DisplayName : t.NodeId);
                    _ovTasks.Rows.Add(FmtTime(t.CreatedAt), t.Kind, t.State, node, t.TargetHost, t.Bytes, t.Error.Length > 0 ? t.Error : t.Meta);
                }
            }
            finally { _ovTasks.ResumeLayout(); }
            _ovLogs.SuspendLayout();
            try
            {
                _ovLogs.Rows.Clear();
                foreach (var l in cfg.Logs.AsEnumerable().Reverse().Take(30))
                    _ovLogs.Rows.Add(FmtTime(l.Time), l.Level, l.Category, l.Message);
            }
            finally { _ovLogs.ResumeLayout(); }
        }

        private string TaskSignature()
        {
            var cfg = ConfigStore.Config;
            var sb = new StringBuilder();
            sb.Append(cfg.Tasks.Count);
            foreach (var t in cfg.Tasks.AsEnumerable().Reverse().Take(60))
                sb.Append('|').Append(t.Id).Append(':').Append(t.State).Append(':').Append(t.Bytes).Append(':').Append(t.FinishedAt).Append(':').Append(t.Error);
            return sb.ToString();
        }

        private void RefreshTaskGrid()
        {
            if (_tasksGrid == null) return;
            var sig = TaskSignature();
            if (sig == _taskSig) return;
            _taskSig = sig;
            var selected = SelectedId(_tasksGrid);
            _tasksGrid.SuspendLayout();
            try
            {
                _tasksGrid.Rows.Clear();
                foreach (var t in ConfigStore.Config.Tasks.AsEnumerable().Reverse().Take(60))
                {
                    var node = t.NodeId == "direct" ? "直连" : (ConfigStore.FindNode(t.NodeId) != null ? ConfigStore.FindNode(t.NodeId).DisplayName : (ConfigStore.FindProxy(t.NodeId) != null ? ConfigStore.FindProxy(t.NodeId).Name : t.NodeId));
                    int i = _tasksGrid.Rows.Add(FmtTime(t.CreatedAt), t.Kind, t.State, node, t.TargetHost, t.Bytes, t.FilePath, t.Error);
                    _tasksGrid.Rows[i].Tag = t.Id;
                    if (selected != null && selected == t.Id) _tasksGrid.CurrentCell = _tasksGrid.Rows[i].Cells[0];
                }
            }
            finally { _tasksGrid.ResumeLayout(); }
        }

        private void UpdateSecurityHeader()
        {
            var s = ConfigStore.Config.Safe;
            bool blocked = s.EmergencyBlocked || s.BlockAll || s.Locked;
            if (_secStatus != null)
            {
                string text = (blocked ? "🔴 " : (s.GlobalEnabled ? "🟢 " : "⚪ ")) + SafeMode.Summary() + (s.Locked && s.LockReason.Length > 0 ? "  —  " + s.LockReason : "");
                Color color = blocked ? Theme.Bad : (s.GlobalEnabled ? Theme.Good : Theme.Muted);
                if (_secStatus.Text != text) _secStatus.Text = text;
                if (_secStatus.ForeColor != color) _secStatus.ForeColor = color;
            }
            if (_secToggle != null)
            {
                string text = s.GlobalEnabled ? "关闭安全模式" : "开启安全模式";
                if (_secToggle.Text != text) _secToggle.Text = text;
                Color back = s.GlobalEnabled ? Theme.Card : Theme.Accent;
                Color fore = s.GlobalEnabled ? Theme.Text : Color.White;
                if (_secToggle.BackColor != back) _secToggle.BackColor = back;
                if (_secToggle.ForeColor != fore) _secToggle.ForeColor = fore;
            }
        }

        private void Toast(string msg)
        {
            _toast.Text = msg;
        }

        // ---------- layout helpers ----------

        private Panel NewPage(string title)
        {
            int cw = _content != null ? _content.ClientSize.Width : 0;
            if (cw < 400) cw = Math.Max(820, ClientSize.Width - 176);
            var p = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Bg, AutoScroll = true, Width = cw };
            var t = Theme.L(title, Theme.Text, Theme.FTitle);
            t.Location = new Point(20, 12);
            p.Controls.Add(t);
            _y = 54;
            return p;
        }

        private void AddRow(Panel p, int height, params Control[] cs)
        {
            int x = 20;
            foreach (var c in cs)
            {
                c.Location = new Point(x, _y + Math.Max(0, (height - c.Height) / 2));
                p.Controls.Add(c);
                x += c.Width + 10;
            }
            _y += height + 8;
        }

        private void AddBlock(Panel p, Control c, int height)
        {
            c.Location = new Point(20, _y);
            if (height > 0) c.Height = height;
            c.Width = p.ClientSize.Width - 40;
            c.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            p.Controls.Add(c);
            _y += c.Height + 12;
        }

        private void AddSection(Panel p, string text)
        {
            var l = Theme.L(text, Theme.Muted, Theme.FB);
            l.Location = new Point(20, _y);
            p.Controls.Add(l);
            _y += 26;
        }

        private static string SelectedId(DataGridView g)
        {
            if (g.CurrentRow == null) return null;
            return g.CurrentRow.Tag as string;
        }

        private static string FmtTime(long ms)
        {
            if (ms <= 0) return "";
            return DateTimeOffset.FromUnixTimeMilliseconds(ms).ToLocalTime().ToString("MM-dd HH:mm:ss");
        }

        private static string ModeLabel(string mode)
        {
            switch (mode)
            {
                case "lock": return "🔒 强制锁定";
                case "pin": return "📌 默认指定";
                case "ai-auto": return "🤖 AI 自主选择";
                case "auto-latency": return "⚡ 自动低延迟";
                case "failover": return "🔄 故障转移";
                case "region": return "🌏 地区限定";
                case "group": return "📂 分组限定";
                case "ask": return "👤 每次询问";
                case "inherit": return "⚙ 继承";
                default: return mode;
            }
        }

        private static string MemLabel(string m)
        {
            switch (m)
            {
                case "none": return "不记忆";
                case "task": return "当前任务";
                case "session": return "当前会话";
                case "run": return "软件运行期间";
                case "timed": return "指定有效期";
                case "permanent": return "永久记忆";
                case "inherit": return "继承";
                default: return m;
            }
        }

        // ---------- Overview ----------

        private Panel PageOverview()
        {
            var p = NewPage("运行总览");
            var cfg = ConfigStore.Config;
            var s = cfg.Safe;
            int cx = 20;
            string[] titles = { "安全模式", "内核状态", "本地网关", "节点 / 活动任务" };
            string[] values =
            {
                SafeMode.Summary(),
                CoreManager.Instance.Running ? "运行中" : (string.IsNullOrEmpty(CoreManager.Instance.LastError) ? "未启动" : "未启动：" + CoreManager.Instance.LastError),
                "HTTP " + cfg.Settings.HttpPort + " · SOCKS " + cfg.Settings.SocksPort,
                cfg.Nodes.Count + " 节点 · " + TaskManager.Instance.Active().Count + " 任务"
            };
            Color[] colors = { (s.GlobalEnabled && !s.Locked) ? Theme.Good : (s.Locked ? Theme.Bad : Theme.Muted), CoreManager.Instance.Running ? Theme.Good : Theme.Warn, Theme.Text, Theme.Text };
            for (int i = 0; i < 4; i++)
            {
                var card = Theme.CardPanel(230, 86);
                card.Location = new Point(cx + i * 236, 54);
                var tl = Theme.L(titles[i], Theme.Muted, Theme.FSmall); tl.Location = new Point(12, 10); card.Controls.Add(tl);
                var vl = Theme.L(values[i], colors[i], Theme.FB); vl.Location = new Point(12, 36); vl.MaximumSize = new Size(212, 44); card.Controls.Add(vl);
                if (i == 0) _ovSafe = vl; else if (i == 1) _ovCore = vl; else if (i == 2) _ovGw = vl; else if (i == 3) _ovNodes = vl;
                p.Controls.Add(card);
            }
            _y = 156;
            var bRestart = Theme.B("重启内核", (s, e) =>
            {
                Toast("正在重启内核...");
                Task.Run(() =>
                {
                    try { CoreManager.Instance.Stop(); CoreManager.Instance.Sync(); }
                    catch (Exception ex) { ConfigStore.Log("core", "重启内核异常: " + ex.Message, "error"); }
                    try { BeginInvoke(new Action(() => { Toast(CoreManager.Instance.Running ? "内核已启动" : "内核启动失败"); Nav("overview"); })); } catch { }
                });
            }, Theme.Accent, Color.White);
            var bRefresh = Theme.B("刷新", (s, e) => Nav("overview"));
            AddRow(p, 32, bRestart, bRefresh);
            AddSection(p, "活动与最近任务");
            var g = Theme.G("时间", "类型", "状态", "线路", "主机", "字节", "说明");
            _ovTasks = g;
            AddBlock(p, g, 220);
            foreach (var t in cfg.Tasks.AsEnumerable().Reverse().Take(30))
            {
                var node = t.NodeId == "direct" ? "直连" : (ConfigStore.FindNode(t.NodeId) != null ? ConfigStore.FindNode(t.NodeId).DisplayName : t.NodeId);
                g.Rows.Add(FmtTime(t.CreatedAt), t.Kind, t.State, node, t.TargetHost, t.Bytes, t.Error.Length > 0 ? t.Error : t.Meta);
            }
            AddSection(p, "最近日志");
            var lg = Theme.G("时间", "级别", "类别", "内容");
            _ovLogs = lg;
            AddBlock(p, lg, 160);
            foreach (var l in cfg.Logs.AsEnumerable().Reverse().Take(30))
                lg.Rows.Add(FmtTime(l.Time), l.Level, l.Category, l.Message);
            return p;
        }

        // ---------- Nodes ----------

        private Panel PageNodes()
        {
            var p = NewPage("节点管理");
            var bar = new Panel { Width = 1000, Height = 34 };
            var g = Theme.G("可见", "名称", "类型", "地区", "延迟(ms)", "可用", "状态/错误", "分组", "来源");
            AddBlock(p, bar, 34);
            bar.Controls.Add(Theme.B("全部测速", (s, e) =>
            {
                var ids = ConfigStore.Config.Nodes.Select(n => n.Id).ToList();
                Toast("测速中 0/" + ids.Count);
                Task.Run(() =>
                {
                    try { TaskRunner.TestLatency(ids, (done, total) => { try { BeginInvoke(new Action(() => Toast("测速中 " + done + "/" + total))); } catch { } }); }
                    catch (Exception ex) { ConfigStore.Log("latency", "测速异常: " + ex.Message, "error"); }
                    try { BeginInvoke(new Action(() => { Toast("测速完成"); Nav("nodes"); })); } catch { }
                });
            }));
            bar.Controls.Add(Place(Theme.B("导入节点链接", (s, e) => ImportNodesDialog()), 96, 0));
            bar.Controls.Add(Place(Theme.B("切换 AI 可见", (s, e) =>
            {
                var id = SelectedId(g); var n = ConfigStore.FindNode(id); if (n == null) return;
                n.Exposed = !n.Exposed; ConfigStore.Save(); Nav("nodes");
            }), 206, 0));
            bar.Controls.Add(Place(Theme.B("编辑", (s, e) => EditNodeDialog(SelectedId(g))), 330, 0));
            bar.Controls.Add(Place(Theme.B("诊断选中", (s, e) =>
            {
                var n = ConfigStore.FindNode(SelectedId(g));
                if (n == null) return;
                Toast("正在诊断 " + n.DisplayName + "...");
                Task.Run(() =>
                {
                    string text;
                    try { text = NodeDiagnostics.Run(n); }
                    catch (Exception ex) { text = "诊断异常: " + ex.Message; }
                    try { BeginInvoke(new Action(() => { Toast("诊断完成"); MessageBox.Show(this, text, "节点诊断 - " + n.DisplayName); })); } catch { }
                });
            }), 450, 0));
            bar.Controls.Add(Place(Theme.B("删除", (s, e) =>
            {
                var id = SelectedId(g); var n = ConfigStore.FindNode(id); if (n == null) return;
                ConfigStore.Config.Nodes.Remove(n); ConfigStore.Save(); Task.Run(() => CoreManager.Instance.Sync()); Nav("nodes");
            }, Color.FromArgb(90, 32, 32), Theme.Text), 386, 0));

            AddBlock(p, g, 420);
            foreach (var n in ConfigStore.Config.Nodes)
            {
                string errText = n.LastError ?? "";
                if (errText.Length > 80) errText = errText.Substring(0, 80) + "...";
                int i = g.Rows.Add(n.Exposed ? "✔" : "", n.DisplayName, n.Type, n.Region, n.LatencyMs >= 0 ? n.LatencyMs.ToString() : "-", n.Available ? "是" : "否", errText, n.Group, n.SubscriptionId.Length > 0 ? "订阅" : n.Source);
                g.Rows[i].Tag = n.Id;
            }
            return p;
        }

        private static Control Place(Control c, int x, int y) { c.Location = new Point(x, y); return c; }

        private void ImportNodesDialog()
        {
            var f = Dialog("导入节点链接 / 分享链接", 620, 420);
            var tb = new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, Location = new Point(16, 40), Size = new Size(580, 280), BackColor = Theme.Input, ForeColor = Theme.Text, Font = Theme.F };
            var lbl = Theme.L("每行一个节点链接（ss:// vmess:// vless:// trojan:// hysteria2:// tuic://），或粘贴 base64 订阅内容：", Theme.Muted, Theme.FSmall);
            lbl.Location = new Point(16, 14);
            var ok = Theme.B("导入", null, Theme.Accent, Color.White, 90); ok.Location = new Point(16, 336);
            var cancel = Theme.B("取消", (s, e) => f.Close(), null, null, 90); cancel.Location = new Point(116, 336);
            ok.Click += (s, e) =>
            {
                var res = SubscriptionParser.Parse(tb.Text);
                if (!res.Ok) { MessageBox.Show(res.Error); return; }
                var sub = new Subscription { Id = "s_" + Json.RandomHex(4), Name = "手动导入 " + DateTime.Now.ToString("MM-dd HH:mm"), Format = res.Format, UpdatedAt = Json.NowMs(), NodeCount = res.Nodes.Count, DnsJson = res.DnsJson };
                foreach (var n in res.Nodes) { n.SubscriptionId = sub.Id; ConfigStore.Config.Nodes.Add(n); }
                ConfigStore.Config.Subscriptions.Add(sub);
                ConfigStore.Save();
                f.Close();
                Task.Run(() => CoreManager.Instance.Sync());
                Nav("nodes");
            };
            f.Controls.Add(lbl); f.Controls.Add(tb); f.Controls.Add(ok); f.Controls.Add(cancel);
            f.ShowDialog(this);
        }

        private void EditNodeDialog(string id)
        {
            var n = ConfigStore.FindNode(id); if (n == null) return;
            var f = Dialog("编辑节点", 460, 260);
            var l1 = Theme.L("别名", Theme.Muted); l1.Location = new Point(16, 18);
            var t1 = Theme.T("", 280); t1.Text = n.Alias; t1.Location = new Point(100, 16);
            var l2 = Theme.L("地区", Theme.Muted); l2.Location = new Point(16, 58);
            var t2 = Theme.T("", 280); t2.Text = n.Region; t2.Location = new Point(100, 56);
            var l3 = Theme.L("分组", Theme.Muted); l3.Location = new Point(16, 98);
            var t3 = Theme.T("", 280); t3.Text = n.Group; t3.Location = new Point(100, 96);
            var ok = Theme.B("保存", null, Theme.Accent, Color.White, 90); ok.Location = new Point(100, 150);
            ok.Click += (s, e) => { n.Alias = t1.Text.Trim(); n.Region = t2.Text.Trim(); n.Group = t3.Text.Trim(); ConfigStore.Save(); f.Close(); Nav("nodes"); };
            f.Controls.AddRange(new Control[] { l1, t1, l2, t2, l3, t3, ok });
            f.ShowDialog(this);
        }

        private Form Dialog(string title, int w, int h)
        {
            return new Form
            {
                Text = title, Width = w, Height = h, BackColor = Theme.PanelBg, ForeColor = Theme.Text, Font = Theme.F,
                StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false
            };
        }

        // ---------- Subscriptions ----------

        private Panel PageSubs()
        {
            var p = NewPage("订阅管理");
            var bar = new Panel { Height = 34 };
            var g = Theme.G("名称", "格式", "节点数", "更新时间", "状态");
            AddBlock(p, bar, 34);
            bar.Controls.Add(Theme.B("添加订阅 / 二维码", (s, e) => AddSubDialog()));
            bar.Controls.Add(Place(Theme.B("更新选中", (s, e) =>
            {
                var sub = ConfigStore.Config.Subscriptions.FirstOrDefault(x => x.Id == SelectedId(g));
                if (sub == null) return;
                var sr = UpdateSubscription(sub);
                Toast(sr);
                Nav("subs");
            }), 150, 0));
            bar.Controls.Add(Place(Theme.B("确认节点变更", (s, e) =>
            {
                int n = 0;
                foreach (var nd in ConfigStore.Config.Nodes.Where(x => x.Status == "changed"))
                {
                    if (!string.IsNullOrEmpty(nd.PendingRawJson)) { nd.RawJson = nd.PendingRawJson; nd.Fingerprint = nd.PendingFingerprint; nd.PendingRawJson = ""; nd.PendingFingerprint = ""; nd.Status = "ok"; n++; }
                }
                ConfigStore.Save(); Task.Run(() => CoreManager.Instance.Sync());
                Toast("已确认 " + n + " 个节点变更");
                Nav("subs");
            }), 252, 0));
            bar.Controls.Add(Place(Theme.B("删除选中", (s, e) =>
            {
                var id = SelectedId(g);
                var sub = ConfigStore.Config.Subscriptions.FirstOrDefault(x => x.Id == id);
                if (sub == null) return;
                ConfigStore.Config.Subscriptions.Remove(sub);
                ConfigStore.Config.Nodes.RemoveAll(x => x.SubscriptionId == id);
                ConfigStore.Save(); Task.Run(() => CoreManager.Instance.Sync()); Nav("subs");
            }, Color.FromArgb(90, 32, 32), Theme.Text), 370, 0));

            AddBlock(p, g, 300);
            foreach (var sub in ConfigStore.Config.Subscriptions)
            {
                int cnt = ConfigStore.Config.Nodes.Count(x => x.SubscriptionId == sub.Id);
                int changed = ConfigStore.Config.Nodes.Count(x => x.SubscriptionId == sub.Id && x.Status == "changed");
                int removed = ConfigStore.Config.Nodes.Count(x => x.SubscriptionId == sub.Id && x.Status == "removed");
                string st = string.IsNullOrEmpty(sub.LastError) ? ("正常" + (changed > 0 ? " · " + changed + " 个节点配置变更待确认" : "") + (removed > 0 ? " · " + removed + " 个节点已消失" : "")) : sub.LastError;
                int i = g.Rows.Add(sub.Name, sub.Format, cnt, FmtTime(sub.UpdatedAt), st);
                g.Rows[i].Tag = sub.Id;
            }
            AddSection(p, "说明");
            var note = Theme.L("订阅只保存到本机（URL 经 DPAPI 加密）。更新时：同名且配置一致 → 保留；同名但配置变化 → 标记待确认，不自动替换；消失 → 标记不可用，不按同名自动顶替。", Theme.Muted, Theme.FSmall);
            note.MaximumSize = new Size(1000, 0); note.Location = new Point(20, _y); p.Controls.Add(note);
            return p;
        }

        private void AddSubDialog()
        {
            var f = Dialog("添加订阅", 620, 420);
            var l1 = Theme.L("名称", Theme.Muted); l1.Location = new Point(16, 20);
            var t1 = Theme.T("我的订阅", 300); t1.Location = new Point(90, 18);
            var l2 = Theme.L("订阅链接", Theme.Muted); l2.Location = new Point(16, 58);
            var t2 = Theme.T("", 480); t2.Location = new Point(90, 56);
            var l3 = Theme.L("或直接粘贴内容：", Theme.Muted, Theme.FSmall); l3.Location = new Point(16, 96);
            var tb = new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, Location = new Point(16, 118), Size = new Size(580, 160), BackColor = Theme.Input, ForeColor = Theme.Text, Font = Theme.F };
            var qr1 = Theme.B("从二维码图片导入", null, null, null, 140); qr1.Location = new Point(16, 292);
            var qr2 = Theme.B("从剪贴板图片识别二维码", null, null, null, 170); qr2.Location = new Point(166, 292);
            var ok = Theme.B("导入", null, Theme.Accent, Color.White, 90); ok.Location = new Point(400, 340);
            var cancel = Theme.B("取消", (s, e) => f.Close(), null, null, 90); cancel.Location = new Point(500, 340);

            qr1.Click += (s, e) =>
            {
                using (var ofd = new OpenFileDialog { Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.webp|所有文件|*.*" })
                {
                    if (ofd.ShowDialog(f) != DialogResult.OK) return;
                    var text = QrDecoder.DecodeFile(ofd.FileName);
                    if (string.IsNullOrEmpty(text)) { MessageBox.Show(f, "未能识别二维码"); return; }
                    t2.Text = text;
                }
            };
            qr2.Click += (s, e) =>
            {
                var text = QrDecoder.DecodeClipboard();
                if (string.IsNullOrEmpty(text)) { MessageBox.Show(f, "剪贴板中没有可识别的二维码图片"); return; }
                t2.Text = text;
            };
            ok.Click += (s, e) =>
            {
                string content = tb.Text.Trim();
                string url = t2.Text.Trim();
                if (content.Length == 0 && url.Length == 0) { MessageBox.Show(f, "请填写订阅链接或粘贴内容"); return; }
                try
                {
                    if (content.Length == 0)
                    {
                        if (!url.StartsWith("http://") && !url.StartsWith("https://")) content = url;
                        else content = SubscriptionParser.FetchUrl(url);
                    }
                    var res = SubscriptionParser.Parse(content);
                    if (!res.Ok) { MessageBox.Show(f, res.Error); return; }
                    var sub = new Subscription
                    {
                        Id = "s_" + Json.RandomHex(4), Name = string.IsNullOrEmpty(t1.Text.Trim()) ? "订阅" : t1.Text.Trim(),
                        UrlEnc = url.StartsWith("http") ? Secret.Protect(url) : "", Format = res.Format, UpdatedAt = Json.NowMs(), NodeCount = res.Nodes.Count, AutoUpdateMinutes = 720, DnsJson = res.DnsJson
                    };
                    foreach (var n in res.Nodes) { n.SubscriptionId = sub.Id; ConfigStore.Config.Nodes.Add(n); }
                    ConfigStore.Config.Subscriptions.Add(sub);
                    ConfigStore.Save();
                    f.Close();
                    Task.Run(() => CoreManager.Instance.Sync());
                    Nav("subs");
                }
                catch (Exception ex) { MessageBox.Show(f, "导入失败: " + ex.Message); }
            };
            f.Controls.AddRange(new Control[] { l1, t1, l2, t2, l3, tb, qr1, qr2, ok, cancel });
            f.ShowDialog(this);
        }

        private string UpdateSubscription(Subscription sub)
        {
            var url = Secret.Unprotect(sub.UrlEnc);
            if (string.IsNullOrEmpty(url)) { sub.LastError = "没有可更新的链接"; ConfigStore.Save(); return sub.LastError; }
            try
            {
                var content = SubscriptionParser.FetchUrl(url);
                var res = SubscriptionParser.Parse(content);
                if (!res.Ok) { sub.LastError = res.Error; ConfigStore.Save(); return res.Error; }
                sub.Format = res.Format;
                sub.UpdatedAt = Json.NowMs();
                sub.LastError = "";
                sub.DnsJson = res.DnsJson;
                var existing = ConfigStore.Config.Nodes.Where(n => n.SubscriptionId == sub.Id).ToList();
                var seen = new HashSet<string>();
                int added = 0, changed = 0;
                foreach (var pn in res.Nodes)
                {
                    var cur = existing.FirstOrDefault(x => x.Name == pn.Name && x.Status != "removed");
                    if (cur == null)
                    {
                        pn.SubscriptionId = sub.Id;
                        ConfigStore.Config.Nodes.Add(pn);
                        added++;
                    }
                    else
                    {
                        seen.Add(cur.Id);
                        if (cur.Fingerprint != pn.Fingerprint)
                        {
                            cur.PendingRawJson = pn.RawJson;
                            cur.PendingFingerprint = pn.Fingerprint;
                            cur.Status = "changed";
                            changed++;
                        }
                    }
                }
                foreach (var cur in existing)
                {
                    if (cur.Status == "changed") continue;
                    if (!seen.Contains(cur.Id)) { cur.Status = "removed"; cur.Available = false; }
                }
                sub.NodeCount = res.Nodes.Count;
                ConfigStore.Save();
                Task.Run(() => CoreManager.Instance.Sync());
                return "更新完成：新增 " + added + "，变更待确认 " + changed;
            }
            catch (Exception ex) { sub.LastError = ex.Message; ConfigStore.Save(); return ex.Message; }
        }

        // ---------- Lines (proxy / VPN / external VPN) ----------

        private Panel PageLines()
        {
            var p = NewPage("线路配置");
            var cfg = ConfigStore.Config;

            AddSection(p, "手动代理（HTTP / HTTPS / SOCKS5）");
            var g = Theme.G("名称", "类型", "地址", "AI 可见", "地区");
            AddBlock(p, g, 150);
            foreach (var x in cfg.Proxies)
            {
                int i = g.Rows.Add(x.Name, x.Kind, x.Host + ":" + x.Port, x.Exposed ? "✔" : "", x.Region);
                g.Rows[i].Tag = x.Id;
            }
            var b1 = Theme.B("添加代理", (s, e) => AddProxyDialog());
            var b2 = Theme.B("快速添加 Clash 本机端口", (s, e) =>
            {
                if (cfg.Proxies.Any(x => x.Host == "127.0.0.1" && x.Port == 7897)) { Toast("已存在 127.0.0.1:7897"); return; }
                cfg.Proxies.Add(new ProxyProfile { Id = "p_" + Json.RandomHex(4), Name = "Clash Verge 本机代理", Kind = "http", Host = "127.0.0.1", Port = 7897 });
                ConfigStore.Save(); Nav("lines");
            });
            var b3 = Theme.B("删除选中", (s, e) =>
            {
                var id = SelectedId(g); var x = ConfigStore.FindProxy(id); if (x == null) return;
                cfg.Proxies.Remove(x); ConfigStore.Save(); Nav("lines");
            }, Color.FromArgb(90, 32, 32), Theme.Text);
            AddRow(p, 32, b1, b2, b3);

            AddSection(p, "VPN 配置（WireGuard）");
            var g2 = Theme.G("名称", "类型", "AI 可见", "地区", "备注");
            AddBlock(p, g2, 130);
            foreach (var v in cfg.VpnProfiles)
            {
                int i = g2.Rows.Add(v.Name, v.Kind, v.Exposed ? "✔" : "", v.Region, v.Note);
                g2.Rows[i].Tag = v.Id;
            }
            var b4 = Theme.B("导入 WireGuard 配置", (s, e) => AddWgDialog());
            var b5 = Theme.B("删除选中", (s, e) =>
            {
                var id = SelectedId(g2); var v = ConfigStore.FindVpn(id); if (v == null) return;
                cfg.VpnProfiles.Remove(v); ConfigStore.Save(); Task.Run(() => CoreManager.Instance.Sync()); Nav("lines");
            }, Color.FromArgb(90, 32, 32), Theme.Text);
            var b6 = Theme.B("OpenVPN：首版未支持（需虚拟网卡驱动，界面已明确标注）", null, null, Theme.Muted);
            AddRow(p, 32, b4, b5, b6);

            AddSection(p, "第三方 VPN 按进程加速");
            var chk = Theme.Chk("外部 VPN 模式：由主程序直接建立对外连接，供支持按进程分流的 VPN 选中 AILink.exe（不填上游代理）", cfg.Settings.ExternalVpnMode);
            chk.CheckedChanged += (s, e) => { cfg.Settings.ExternalVpnMode = chk.Checked; ConfigStore.Save(); Toast(chk.Checked ? "外部 VPN 模式已开启" : "外部 VPN 模式已关闭"); };
            AddBlock(p, chk, 0);
            var note = Theme.L("安全模式下，外部 VPN 模式无法确认 VPN 是否保持原出口，建议配合固定出口检查使用；本软件不修改系统全局代理，也不接管其他软件的流量。", Theme.Muted, Theme.FSmall);
            note.MaximumSize = new Size(1000, 0); note.Location = new Point(20, _y); p.Controls.Add(note);
            return p;
        }

        private void AddProxyDialog()
        {
            var f = Dialog("添加代理", 480, 330);
            string[] labels = { "名称", "类型", "主机", "端口", "用户名", "密码" };
            var tb = new TextBox[6];
            for (int i = 0; i < 6; i++)
            {
                var l = Theme.L(labels[i], Theme.Muted); l.Location = new Point(16, 20 + i * 38);
                f.Controls.Add(l);
                if (i == 1)
                {
                    var c = Theme.C(new[] { "http", "https", "socks5" }, "http", 260); c.Location = new Point(96, 16 + i * 38); f.Controls.Add(c); tb[i] = null; continue;
                }
                var t = Theme.T("", 260); t.Location = new Point(96, 16 + i * 38); f.Controls.Add(t); tb[i] = t;
            }
            var ok = Theme.B("保存", null, Theme.Accent, Color.White, 90); ok.Location = new Point(96, 258);
            ok.Click += (s, e) =>
            {
                var combo = f.Controls.OfType<ComboBox>().First();
                int port; if (!int.TryParse(tb[3].Text.Trim(), out port)) { MessageBox.Show(f, "端口无效"); return; }
                if (tb[2].Text.Trim().Length == 0) { MessageBox.Show(f, "主机不能为空"); return; }
                ConfigStore.Config.Proxies.Add(new ProxyProfile
                {
                    Id = "p_" + Json.RandomHex(4), Name = tb[0].Text.Trim().Length > 0 ? tb[0].Text.Trim() : tb[2].Text.Trim(),
                    Kind = combo.SelectedItem.ToString(), Host = tb[2].Text.Trim(), Port = port,
                    Username = tb[4].Text.Trim(), PasswordEnc = Secret.Protect(tb[5].Text)
                });
                ConfigStore.Save(); f.Close(); Nav("lines");
            };
            f.Controls.Add(ok);
            f.ShowDialog(this);
        }

        private void AddWgDialog()
        {
            var f = Dialog("导入 WireGuard 配置", 620, 420);
            var l1 = Theme.L("名称", Theme.Muted); l1.Location = new Point(16, 18);
            var t1 = Theme.T("我的 WireGuard", 300); t1.Location = new Point(90, 16);
            var tb = new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, Location = new Point(16, 54), Size = new Size(580, 280), BackColor = Theme.Input, ForeColor = Theme.Text, Font = Theme.F };
            tb.Text = "[Interface]\r\nPrivateKey = \r\nAddress = 10.0.0.2/32\r\nDNS = 1.1.1.1\r\n\r\n[Peer]\r\nPublicKey = \r\nEndpoint = 1.2.3.4:51820\r\nAllowedIPs = 0.0.0.0/0\r\n";
            var ok = Theme.B("导入", null, Theme.Accent, Color.White, 90); ok.Location = new Point(400, 344);
            var cancel = Theme.B("取消", (s, e) => f.Close(), null, null, 90); cancel.Location = new Point(500, 344);
            ok.Click += (s, e) =>
            {
                var d = SubscriptionParser.ParseWireGuard(tb.Text, t1.Text.Trim());
                if (d == null) { MessageBox.Show(f, "配置无法解析：需要 [Interface] PrivateKey/Address 与 [Peer] PublicKey/Endpoint"); return; }
                ConfigStore.Config.VpnProfiles.Add(new VpnProfile
                {
                    Id = "v_" + Json.RandomHex(4), Name = t1.Text.Trim().Length > 0 ? t1.Text.Trim() : "WireGuard",
                    Kind = "wireguard", ConfigEnc = Secret.Protect(tb.Text), Note = "WireGuard"
                });
                ConfigStore.Save(); f.Close();
                Task.Run(() => CoreManager.Instance.Sync());
                Nav("lines");
            };
            f.Controls.AddRange(new Control[] { l1, t1, tb, ok, cancel });
            f.ShowDialog(this);
        }

        // ---------- AI access ----------

        private Panel PageAi()
        {
            var p = NewPage("AI 接入");
            var cfg = ConfigStore.Config;
            AddSection(p, "本机控制接口");
            var info = Theme.L("控制端口 127.0.0.1:" + cfg.Settings.ControlPort + "（仅本机回环） · HTTP 网关 " + cfg.Settings.HttpPort + " · SOCKS5 网关 " + cfg.Settings.SocksPort, Theme.Muted);
            info.Location = new Point(20, _y); p.Controls.Add(info); _y += 28;

            AddSection(p, "命令行（CLI）示例");
            var cliText = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Theme.Card, ForeColor = Theme.Text, Font = new Font("Consolas", 9f),
                Text = "set AILINK_TOKEN=<客户端令牌>\r\n" +
                       "AILink.exe cli status\r\n" +
                       "AILink.exe cli nodes\r\n" +
                       "AILink.exe cli latency\r\n" +
                       "AILink.exe cli select fetch <节点id>\r\n" +
                       "AILink.exe cli fetch https://api.github.com/repos/xxx/yyy\r\n" +
                       "AILink.exe cli download https://example.com/file.zip --dest D:\\file.zip\r\n" +
                       "AILink.exe cli git -- clone https://github.com/xxx/yyy.git D:\\repo\r\n" +
                       "AILink.exe cli browser https://github.com\r\n" +
                       "AILink.exe cli tasks\r\n" +
                       "AILink.exe cli cancel <taskId>"
            };
            AddBlock(p, cliText, 150);

            AddSection(p, "MCP 配置片段（stdio）");
            var mcpText = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = Theme.Card, ForeColor = Theme.Text, Font = new Font("Consolas", 9f),
                Text = "{\r\n  \"mcpServers\": {\r\n    \"ailink\": {\r\n      \"command\": \"<AILink.exe 完整路径>\",\r\n      \"args\": [\"mcp\"],\r\n      \"env\": { \"AILINK_TOKEN\": \"<客户端令牌>\" }\r\n    }\r\n  }\r\n}"
            };
            AddBlock(p, mcpText, 110);

            AddSection(p, "AI 客户端令牌");
            var g = Theme.G("名称", "令牌", "自选线路", "刷新延迟", "可见范围");
            AddBlock(p, g, 180);
            foreach (var c in cfg.Clients)
            {
                int i = g.Rows.Add(c.Name, Secret.Mask(Secret.Unprotect(c.TokenEnc)), c.AllowSelect ? "✔" : "", c.AllowLatencyRefresh ? "✔" : "", c.SeeAllNodes ? "全部已暴露节点" : (c.VisibleNodeIds != null ? c.VisibleNodeIds.Count + " 个指定节点" : "无"));
                g.Rows[i].Tag = c.Id;
            }
            var b1 = Theme.B("新建客户端", (s, e) =>
            {
                var c = new ClientProfile { Id = "c_" + Json.RandomHex(4), Name = "AI 客户端 " + (cfg.Clients.Count + 1), TokenEnc = Secret.Protect(Json.RandomHex(24)), CreatedAt = Json.NowMs() };
                cfg.Clients.Add(c); ConfigStore.Save(); Nav("ai");
            });
            var b2 = Theme.B("显示完整令牌", (s, e) =>
            {
                var c = ConfigStore.FindClient(SelectedId(g)); if (c == null) return;
                MessageBox.Show(this, "客户端：" + c.Name + "\n\n令牌：\n" + Secret.Unprotect(c.TokenEnc) + "\n\n请只粘贴到可信的 AI 客户端配置中。", "AILink 令牌");
            });
            var b3 = Theme.B("重置令牌", (s, e) =>
            {
                var c = ConfigStore.FindClient(SelectedId(g)); if (c == null) return;
                c.TokenEnc = Secret.Protect(Json.RandomHex(24)); ConfigStore.Save(); Nav("ai");
            });
            var b4 = Theme.B("删除", (s, e) =>
            {
                var c = ConfigStore.FindClient(SelectedId(g)); if (c == null) return;
                cfg.Clients.Remove(c); ConfigStore.Save(); Nav("ai");
            }, Color.FromArgb(90, 32, 32), Theme.Text);
            AddRow(p, 32, b1, b2, b3, b4);
            return p;
        }

        // ---------- Permissions ----------

        private Panel PagePerms()
        {
            var p = NewPage("权限管理");
            var cfg = ConfigStore.Config;
            if (cfg.Clients.Count == 0) return p;
            var combo = Theme.C(cfg.Clients.Select(c => c.Name).ToArray(), null, 240);
            AddRow(p, 32, Theme.L("AI 客户端", Theme.Muted), combo);

            var c1 = Theme.Chk("允许自主选择线路", false);
            var c2 = Theme.Chk("允许刷新节点延迟", false);
            var c3 = Theme.Chk("允许网页抓取 / API 请求", false);
            var c4 = Theme.Chk("允许文件下载", false);
            var c5 = Theme.Chk("允许 Git 操作", false);
            var c6 = Theme.Chk("允许浏览器操作", false);
            var c7 = Theme.Chk("允许修改默认线路", false);
            var c8 = Theme.Chk("可查看全部已暴露节点（不勾选则只看到下方勾选的节点）", false);
            AddBlock(p, c1, 0); AddBlock(p, c2, 0); AddBlock(p, c3, 0); AddBlock(p, c4, 0); AddBlock(p, c5, 0); AddBlock(p, c6, 0); AddBlock(p, c7, 0); AddBlock(p, c8, 0);

            AddSection(p, "指定可见节点（不勾选“查看全部”时生效）");
            var clb = new CheckedListBox { CheckOnClick = true, BackColor = Theme.Input, ForeColor = Theme.Text, Font = Theme.F, Width = 1000, Height = 160, BorderStyle = BorderStyle.None };
            ThemeCheckBox.StyleList(clb);
            AddBlock(p, clb, 160);
            var resources = PolicyEngine.AllResources();
            foreach (var r in resources) clb.Items.Add(r.Name + "  [" + r.Id + "]");

            var save = Theme.B("保存权限", null, Theme.Accent, Color.White, 110);
            AddRow(p, 32, save);

            Action load = () =>
            {
                var c = cfg.Clients[combo.SelectedIndex];
                c1.Checked = c.AllowSelect; c2.Checked = c.AllowLatencyRefresh; c3.Checked = c.AllowFetch; c4.Checked = c.AllowDownload;
                c5.Checked = c.AllowGit; c6.Checked = c.AllowBrowser; c7.Checked = c.AllowChangeDefault; c8.Checked = c.SeeAllNodes;
                for (int i = 0; i < resources.Count; i++)
                    clb.SetItemChecked(i, c.VisibleNodeIds != null && c.VisibleNodeIds.Contains(resources[i].Id));
            };
            combo.SelectedIndexChanged += (s, e) => load();
            load();
            save.Click += (s, e) =>
            {
                var c = cfg.Clients[combo.SelectedIndex];
                c.AllowSelect = c1.Checked; c.AllowLatencyRefresh = c2.Checked; c.AllowFetch = c3.Checked; c.AllowDownload = c4.Checked;
                c.AllowGit = c5.Checked; c.AllowBrowser = c6.Checked; c.AllowChangeDefault = c7.Checked; c.SeeAllNodes = c8.Checked;
                c.VisibleNodeIds = new List<string>();
                for (int i = 0; i < resources.Count; i++) if (clb.GetItemChecked(i)) c.VisibleNodeIds.Add(resources[i].Id);
                ConfigStore.Save(); Toast("权限已保存");
            };
            return p;
        }

        // ---------- Rules ----------

        private Panel PageRules()
        {
            var p = NewPage("线路策略");
            var g = Theme.G("名称", "匹配（功能/网站/客户端/项目）", "模式", "目标", "记忆", "优先级", "启用");
            AddBlock(p, g, 330);
            foreach (var r in ConfigStore.Config.Rules.OrderByDescending(x => x.Priority))
            {
                var m = new List<string>();
                if (!string.IsNullOrEmpty(r.MatchFunction)) m.Add("功能=" + Functions.Label(r.MatchFunction));
                if (!string.IsNullOrEmpty(r.MatchSite)) m.Add("网站=" + r.MatchSite);
                if (!string.IsNullOrEmpty(r.MatchClient)) { var c = ConfigStore.FindClient(r.MatchClient); m.Add("客户端=" + (c != null ? c.Name : r.MatchClient)); }
                if (!string.IsNullOrEmpty(r.MatchProject)) { var pr = ConfigStore.Config.Projects.FirstOrDefault(x => x.Id == r.MatchProject); m.Add("项目=" + (pr != null ? pr.Name : r.MatchProject)); }
                if (m.Count == 0) m.Add("(全局)");
                var t = r.TargetId == "direct" ? "直连" : (PolicyEngine.FindResource(r.TargetId) != null ? PolicyEngine.FindResource(r.TargetId).Name : r.TargetId);
                int i = g.Rows.Add(r.Name, string.Join(" · ", m.ToArray()), ModeLabel(r.Mode), t, MemLabel(r.MemoryScope), r.Priority, r.Enabled ? "✔" : "");
                g.Rows[i].Tag = r.Id;
            }
            var b1 = Theme.B("新建规则", (s, e) => RuleDialog(null));
            var b2 = Theme.B("编辑选中", (s, e) => RuleDialog(SelectedId(g)));
            var b3 = Theme.B("删除选中", (s, e) =>
            {
                var r = ConfigStore.Config.Rules.FirstOrDefault(x => x.Id == SelectedId(g)); if (r == null) return;
                ConfigStore.Config.Rules.Remove(r); ConfigStore.Save(); Nav("rules");
            }, Color.FromArgb(90, 32, 32), Theme.Text);
            AddRow(p, 32, b1, b2, b3);
            var note = Theme.L("优先级：匹配字段越多越优先，其次优先级数值越大越优先，再按创建时间。锁定的功能（安全模式或 lock 模式）AI 无权更换线路。", Theme.Muted, Theme.FSmall);
            note.MaximumSize = new Size(1000, 0); note.Location = new Point(20, _y); p.Controls.Add(note);
            return p;
        }

        private void RuleDialog(string id)
        {
            var cfg = ConfigStore.Config;
            var r = cfg.Rules.FirstOrDefault(x => x.Id == id);
            bool isNew = r == null;
            if (isNew) r = new RouteRule { Id = "r_" + Json.RandomHex(4), Name = "新规则", Priority = 100, CreatedAt = Json.NowMs() };
            var f = Dialog(isNew ? "新建线路规则" : "编辑线路规则", 560, 560);

            string[] fnLabels = new string[] { "（任意）", "网页抓取", "文件下载", "Git 操作", "浏览器操作", "API 请求" };
            string[] fnVals = new string[] { "", "fetch", "download", "git", "browser", "api" };
            string[] modes = new string[] { "lock", "pin", "ai-auto", "auto-latency", "failover", "region", "group", "ask" };
            string[] modeLabels = modes.Select(x => ModeLabel(x)).ToArray();
            string[] mems = new string[] { "inherit", "none", "task", "session", "run", "timed", "permanent" };

            int y = 16;
            Func<string, TextBox> field = (label) =>
            {
                var l = Theme.L(label, Theme.Muted); l.Location = new Point(16, y + 4); f.Controls.Add(l);
                var t = Theme.T("", 320); t.Location = new Point(120, y); f.Controls.Add(t); y += 36; return t;
            };

            var tName = field("名称");
            tName.Text = r.Name;
            var lFn = Theme.L("功能", Theme.Muted); lFn.Location = new Point(16, y + 4); f.Controls.Add(lFn);
            var cFn = Theme.C(fnLabels, null, 320); cFn.Location = new Point(120, y); f.Controls.Add(cFn);
            int fi = Array.IndexOf(fnVals, r.MatchFunction ?? ""); cFn.SelectedIndex = fi >= 0 ? fi : 0; y += 36;

            var tSite = field("网站(host)"); tSite.Text = r.MatchSite;
            var lCl = Theme.L("客户端", Theme.Muted); lCl.Location = new Point(16, y + 4); f.Controls.Add(lCl);
            var clItems = new List<string> { "（任意）" };
            foreach (var c in cfg.Clients) clItems.Add(c.Name);
            var cCl = Theme.C(clItems.ToArray(), null, 320); cCl.Location = new Point(120, y); f.Controls.Add(cCl);
            if (!string.IsNullOrEmpty(r.MatchClient)) { var c0 = ConfigStore.FindClient(r.MatchClient); if (c0 != null) cCl.SelectedItem = c0.Name; }
            y += 36;

            var lPr = Theme.L("项目", Theme.Muted); lPr.Location = new Point(16, y + 4); f.Controls.Add(lPr);
            var prItems = new List<string> { "（任意）" };
            foreach (var x in cfg.Projects) prItems.Add(x.Name);
            var cPr = Theme.C(prItems.ToArray(), null, 320); cPr.Location = new Point(120, y); f.Controls.Add(cPr);
            if (!string.IsNullOrEmpty(r.MatchProject)) { var p0 = cfg.Projects.FirstOrDefault(x => x.Id == r.MatchProject); if (p0 != null) cPr.SelectedItem = p0.Name; }
            y += 36;

            var lMode = Theme.L("模式", Theme.Muted); lMode.Location = new Point(16, y + 4); f.Controls.Add(lMode);
            var cMode = Theme.C(modeLabels, ModeLabel(r.Mode), 320); cMode.Location = new Point(120, y); f.Controls.Add(cMode); y += 36;

            var lTarget = Theme.L("目标线路", Theme.Muted); lTarget.Location = new Point(16, y + 4); f.Controls.Add(lTarget);
            var resItems = new List<string> { "（无）" };
            var resIds = new List<string> { "" };
            foreach (var x in PolicyEngine.AllResources()) { resItems.Add(x.Name); resIds.Add(x.Id); }
            var cTarget = Theme.C(resItems.ToArray(), null, 320); cTarget.Location = new Point(120, y); f.Controls.Add(cTarget);
            int ti = resIds.IndexOf(r.TargetId ?? ""); if (ti >= 0) cTarget.SelectedIndex = ti;
            y += 36;

            var tFallback = field("备用节点 id"); tFallback.Text = string.Join(",", (r.FallbackIds ?? new List<string>()).ToArray());
            var tRegion = field("地区(region 模式)"); tRegion.Text = r.Region;
            var tGroup = field("分组(group 模式)"); tGroup.Text = r.Group;

            var lMem = Theme.L("记忆", Theme.Muted); lMem.Location = new Point(16, y + 4); f.Controls.Add(lMem);
            var cMem = Theme.C(mems.Select(x => MemLabel(x)).ToArray(), MemLabel(r.MemoryScope), 320); cMem.Location = new Point(120, y); f.Controls.Add(cMem); y += 36;

            var tMin = field("有效期(分钟)"); tMin.Text = r.MemoryMinutes.ToString();
            var tPrio = field("优先级"); tPrio.Text = r.Priority.ToString();
            var chk = Theme.Chk("启用", r.Enabled); chk.Location = new Point(120, y); f.Controls.Add(chk); y += 34;

            var ok = Theme.B("保存", null, Theme.Accent, Color.White, 100); ok.Location = new Point(120, y);
            ok.Click += (s, e) =>
            {
                r.Name = tName.Text.Trim();
                r.MatchFunction = fnVals[cFn.SelectedIndex];
                r.MatchSite = tSite.Text.Trim();
                r.MatchClient = cCl.SelectedIndex > 0 ? cfg.Clients[cCl.SelectedIndex - 1].Id : "";
                r.MatchProject = cPr.SelectedIndex > 0 ? cfg.Projects[cPr.SelectedIndex - 1].Id : "";
                r.Mode = modes[cMode.SelectedIndex];
                r.TargetId = resIds[cTarget.SelectedIndex];
                r.FallbackIds = tFallback.Text.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToList();
                r.Region = tRegion.Text.Trim();
                r.Group = tGroup.Text.Trim();
                r.MemoryScope = mems[cMem.SelectedIndex];
                int mi; int.TryParse(tMin.Text.Trim(), out mi); r.MemoryMinutes = mi;
                int pi; int.TryParse(tPrio.Text.Trim(), out pi); r.Priority = pi;
                r.Enabled = chk.Checked;
                if (isNew) cfg.Rules.Add(r);
                ConfigStore.Save(); f.Close(); Nav("rules");
            };
            f.Controls.Add(ok);
            f.ShowDialog(this);
        }

        // ---------- Function policies ----------

        private Panel PageFuncs()
        {
            var p = NewPage("功能策略");
            var cfg = ConfigStore.Config;
            AddSection(p, "每个功能可单独设置安全模式与记忆范围；安全模式“跟随全局”时取安全中心总开关。");
            string[] safeOpts = { "inherit", "on", "off" };
            string[] safeLabels = { "跟随全局", "强制开启", "独立关闭" };
            string[] memOpts = { "none", "task", "session", "run", "timed", "permanent" };

            var combos = new Dictionary<string, ComboBox[]>();
            foreach (var fn in Functions.All)
            {
                if (!cfg.Functions.ContainsKey(fn)) cfg.Functions[fn] = new FunctionSetting();
                if (!cfg.Safe.FunctionOverride.ContainsKey(fn)) cfg.Safe.FunctionOverride[fn] = "inherit";
                var fs = cfg.Functions[fn];
                var l1 = Theme.L(Functions.Label(fn), Theme.Text, Theme.FB);
                string curSafe = cfg.Safe.FunctionOverride[fn]; if (Array.IndexOf(safeOpts, curSafe) < 0) curSafe = "inherit";
                var c1 = Theme.C(safeLabels, safeLabels[Math.Max(0, Array.IndexOf(safeOpts, curSafe))], 120);
                var c2 = Theme.C(memOpts.Select(x => MemLabel(x)).ToArray(), MemLabel(fs.MemoryScope), 130);
                var t = Theme.T(fs.MemoryMinutes.ToString(), 60);
                var last = Theme.L("上次: " + (string.IsNullOrEmpty(fs.LastNodeId) ? "-" : fs.LastNodeId), Theme.Muted, Theme.FSmall);
                var clr = Theme.B("清除记忆", (s, e) => { PolicyEngine.ClearMemory(fn); Nav("funcs"); });
                AddRow(p, 30, l1, c1, c2, Theme.L("分钟", Theme.Muted), t, last, clr);
                combos[fn] = new[] { c1, c2 };
            }
            var save = Theme.B("保存功能策略", null, Theme.Accent, Color.White, 130);
            AddRow(p, 32, save);
            save.Click += (s, e) =>
            {
                foreach (var fn in Functions.All)
                {
                    var fs = cfg.Functions[fn];
                    cfg.Safe.FunctionOverride[fn] = safeOpts[combos[fn][0].SelectedIndex];
                    fs.MemoryScope = memOpts[combos[fn][1].SelectedIndex];
                }
                ConfigStore.Save(); Toast("功能策略已保存");
            };
            return p;
        }

        // ---------- Sites ----------

        private Panel PageSites()
        {
            var p = NewPage("敏感网站");
            var g = Theme.G("域名", "含子域", "锁定节点", "固定出口", "启用", "备注");
            AddBlock(p, g, 260);
            foreach (var s in ConfigStore.Config.Sites)
            {
                var node = s.LockedNodeId.Length > 0 ? (PolicyEngine.FindResource(s.LockedNodeId) != null ? PolicyEngine.FindResource(s.LockedNodeId).Name : s.LockedNodeId) : "(未锁定)";
                int i = g.Rows.Add(s.Domain, s.MatchSubdomains ? "✔" : "", node, s.RequireFixedEgress ? "✔" : "", s.Enabled ? "✔" : "", s.Note);
                g.Rows[i].Tag = s.Id;
            }
            var b1 = Theme.B("添加敏感网站", (s, e) => SiteDialog(null));
            var b2 = Theme.B("编辑选中", (s, e) => SiteDialog(SelectedId(g)));
            var b3 = Theme.B("删除选中", (s, e) =>
            {
                var x = ConfigStore.Config.Sites.FirstOrDefault(v => v.Id == SelectedId(g)); if (x == null) return;
                ConfigStore.Config.Sites.Remove(x); ConfigStore.Save(); Nav("sites");
            }, Color.FromArgb(90, 32, 32), Theme.Text);
            AddRow(p, 32, b1, b2, b3);
            return p;
        }

        private void SiteDialog(string id)
        {
            var cfg = ConfigStore.Config;
            var s = cfg.Sites.FirstOrDefault(x => x.Id == id);
            bool isNew = s == null;
            if (isNew) s = new SiteRule { Id = "site_" + Json.RandomHex(4), MatchSubdomains = true, Enabled = true };
            var f = Dialog(isNew ? "添加敏感网站" : "编辑敏感网站", 500, 320);
            var l1 = Theme.L("域名", Theme.Muted); l1.Location = new Point(16, 20);
            var t1 = Theme.T("", 300); t1.Text = s.Domain; t1.Location = new Point(110, 18);
            var chkSub = Theme.Chk("包含子域名", s.MatchSubdomains); chkSub.Location = new Point(110, 56);
            var chkFix = Theme.Chk("要求固定出口 IP（需在安全中心配置预期 IP）", s.RequireFixedEgress); chkFix.Location = new Point(110, 88);
            var chkEn = Theme.Chk("启用", s.Enabled); chkEn.Location = new Point(110, 120);
            var l2 = Theme.L("锁定节点", Theme.Muted); l2.Location = new Point(16, 156);
            var items = new List<string> { "（不锁定）" }; var ids = new List<string> { "" };
            foreach (var r in PolicyEngine.AllResources()) { items.Add(r.Name); ids.Add(r.Id); }
            var c = Theme.C(items.ToArray(), null, 300); c.Location = new Point(110, 154);
            int idx = ids.IndexOf(s.LockedNodeId ?? ""); if (idx >= 0) c.SelectedIndex = idx;
            var l3 = Theme.L("备注", Theme.Muted); l3.Location = new Point(16, 196);
            var t3 = Theme.T("", 300); t3.Text = s.Note; t3.Location = new Point(110, 194);
            var ok = Theme.B("保存", null, Theme.Accent, Color.White, 90); ok.Location = new Point(110, 240);
            ok.Click += (x, e) =>
            {
                if (t1.Text.Trim().Length == 0) { MessageBox.Show(f, "域名不能为空"); return; }
                s.Domain = t1.Text.Trim(); s.MatchSubdomains = chkSub.Checked; s.RequireFixedEgress = chkFix.Checked; s.Enabled = chkEn.Checked;
                s.LockedNodeId = ids[c.SelectedIndex]; s.Note = t3.Text.Trim();
                if (isNew) cfg.Sites.Add(s);
                ConfigStore.Save(); f.Close(); Nav("sites");
            };
            f.Controls.AddRange(new Control[] { l1, t1, chkSub, chkFix, chkEn, l2, c, l3, t3, ok });
            f.ShowDialog(this);
        }

        // ---------- Tasks ----------

        private Panel PageTasks()
        {
            var p = NewPage("任务与下载");
            var g = Theme.G("时间", "类型", "状态", "线路", "主机", "字节", "文件", "错误");
            _tasksGrid = g;
            AddBlock(p, g, 400);
            foreach (var t in ConfigStore.Config.Tasks.AsEnumerable().Reverse().Take(60))
            {
                var node = t.NodeId == "direct" ? "直连" : (ConfigStore.FindNode(t.NodeId) != null ? ConfigStore.FindNode(t.NodeId).DisplayName : (ConfigStore.FindProxy(t.NodeId) != null ? ConfigStore.FindProxy(t.NodeId).Name : t.NodeId));
                int i = g.Rows.Add(FmtTime(t.CreatedAt), t.Kind, t.State, node, t.TargetHost, t.Bytes, t.FilePath, t.Error);
                g.Rows[i].Tag = t.Id;
            }
            var b1 = Theme.B("取消选中任务", (s, e) => { var id = SelectedId(g); if (id != null) { TaskManager.Instance.Cancel(id); Toast("已请求取消"); } });
            var b2 = Theme.B("刷新", (s, e) => Nav("tasks"));
            AddRow(p, 32, b1, b2);
            return p;
        }

        // ---------- Security ----------

        private Panel PageSecurity()
        {
            var p = NewPage("安全控制中心");
            var cfg = ConfigStore.Config;
            var s = cfg.Safe;
            bool blocked = s.EmergencyBlocked || s.BlockAll || s.Locked;

            AddSection(p, "安全状态");
            var st = Theme.L((blocked ? "🔴 " : (s.GlobalEnabled ? "🟢 " : "⚪ ")) + SafeMode.Summary() + (s.Locked && s.LockReason.Length > 0 ? "  —  " + s.LockReason : ""), blocked ? Theme.Bad : (s.GlobalEnabled ? Theme.Good : Theme.Muted), Theme.FB);
            _secStatus = st;
            st.Location = new Point(20, _y); p.Controls.Add(st); _y += 30;

            var bToggle = Theme.B(s.GlobalEnabled ? "关闭安全模式" : "开启安全模式", null, s.GlobalEnabled ? Theme.Card : Theme.Accent, s.GlobalEnabled ? Theme.Text : Color.White, 140);
            _secToggle = bToggle;
            bToggle.Click += (x, e) =>
            {
                if (ConfigStore.Config.Safe.GlobalEnabled && ConfigStore.Config.Settings.ConfirmBeforeDisableSafe)
                {
                    if (MessageBox.Show(this, "关闭安全模式后，将不再强制锁线与防直连，恢复你配置的普通策略。\n确认关闭？", "AILink 安全确认", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                }
                SafeMode.SetGlobal(!ConfigStore.Config.Safe.GlobalEnabled);
                Nav("security");
            };
            var bEmergency = Theme.B("紧急封锁网络", (x, e) => { SafeMode.EmergencyBlock(); Nav("security"); }, Color.FromArgb(140, 34, 34), Color.White, 140);
            var bUnlock = Theme.B("解除封锁（需确认）", (x, e) =>
            {
                if (MessageBox.Show(this, "将解除全部安全封锁并清除故障线路锁定。\n受保护任务不会自动续跑，需要你重新发起。\n确认解除？", "AILink 安全确认", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
                SafeMode.Unlock(); Nav("security");
            }, null, null, 160);
            AddRow(p, 32, bToggle, bEmergency, bUnlock);

            AddSection(p, "封锁范围与防漏选项");
            var cScope = Theme.C(new[] { "仅当前任务", "当前故障线路", "全部专线任务" }, s.BlockScope == "task" ? "仅当前任务" : (s.BlockScope == "line" ? "当前故障线路" : "全部专线任务"), 180);
            var chkFix = Theme.Chk("所有受保护任务要求固定出口（默认锁节点；敏感任务需固定出口）", s.FixedEgressRequired);
            AddRow(p, 32, Theme.L("异常封锁范围", Theme.Muted), cScope, chkFix);
            cScope.SelectedIndexChanged += (x, e) => { s.BlockScope = cScope.SelectedIndex == 0 ? "task" : (cScope.SelectedIndex == 1 ? "line" : "all"); ConfigStore.Save(); };
            chkFix.CheckedChanged += (x, e) => { s.FixedEgressRequired = chkFix.Checked; ConfigStore.Save(); };

            AddSection(p, "每功能安全模式（覆盖总开关）");
            string[] safeOpts = { "inherit", "on", "off" };
            string[] safeLabels = { "跟随全局", "强制开启", "独立关闭" };
            foreach (var fn in Functions.All)
            {
                if (!s.FunctionOverride.ContainsKey(fn)) s.FunctionOverride[fn] = "inherit";
                string cur = s.FunctionOverride[fn];
                int ci = Array.IndexOf(safeOpts, cur); if (ci < 0) ci = 0;
                var c = Theme.C(safeLabels, safeLabels[ci], 150);
                var fname = fn;
                c.SelectedIndexChanged += (x, e) => { s.FunctionOverride[fname] = safeOpts[c.SelectedIndex]; ConfigStore.Save(); };
                AddRow(p, 30, Theme.L(Functions.Label(fn), Theme.Text), c);
            }

            AddSection(p, "固定出口预期 IP（节点 → 预期公网 IP）");
            var g = Theme.G("节点", "预期出口 IP（双击编辑）");
            g.ReadOnly = false;
            AddBlock(p, g, 150);
            foreach (var n in cfg.Nodes)
            {
                string ip; s.ExpectedExitIpByNode.TryGetValue(n.Id, out ip);
                int i = g.Rows.Add(n.DisplayName, ip ?? "");
                g.Rows[i].Tag = n.Id;
            }
            var saveIp = Theme.B("保存预期出口 IP", null, Theme.Accent, Color.White, 140);
            saveIp.Click += (x, e) =>
            {
                foreach (DataGridViewRow row in g.Rows)
                {
                    var id = row.Tag as string; if (id == null) continue;
                    var ip = Convert.ToString(row.Cells[1].Value ?? "").Trim();
                    if (ip.Length == 0) s.ExpectedExitIpByNode.Remove(id); else s.ExpectedExitIpByNode[id] = ip;
                }
                ConfigStore.Save(); Toast("预期出口 IP 已保存");
            };
            AddRow(p, 32, saveIp);

            AddSection(p, "系统级防漏保护（独立辅助程序 + Windows 防火墙按程序出站封锁）");
            var gl = Theme.L(s.GuardApplied ? ("已启用：" + s.GuardMessage) : ("未启用。" + (s.GuardMessage.Length > 0 ? s.GuardMessage : "启用后需管理员确认（UAC）；只封锁受保护程序路径的出站，回环网关不受影响。")), s.GuardApplied ? Theme.Good : Theme.Muted, Theme.FSmall);
            gl.MaximumSize = new Size(1000, 0); gl.Location = new Point(20, _y); p.Controls.Add(gl); _y += 30;
            var bGuardOn = Theme.B("启用系统级保护", (x, e) => GuardApply(true), null, null, 140);
            var bGuardOff = Theme.B("解除系统级保护", (x, e) => GuardApply(false), null, null, 140);
            AddRow(p, 32, bGuardOn, bGuardOff);
            return p;
        }

        private void GuardApply(bool on)
        {
            try
            {
                var exe = AppPaths.GuardExe;
                if (!File.Exists(exe)) { MessageBox.Show(this, "未找到 AILink.Guard.exe"); return; }
                string args;
                if (on)
                {
                    var paths = new List<string>();
                    if (File.Exists(AppPaths.GitExe)) paths.Add(AppPaths.GitExe);
                    if (!string.IsNullOrEmpty(ConfigStore.Config.Settings.ProtectedBrowserPath) && File.Exists(ConfigStore.Config.Settings.ProtectedBrowserPath)) paths.Add(ConfigStore.Config.Settings.ProtectedBrowserPath);
                    if (paths.Count == 0) { MessageBox.Show(this, "没有可隔离的受保护程序路径（需随附 git\\cmd\\git.exe 或设置受保护浏览器路径）。"); return; }
                    args = "apply --paths \"" + string.Join(";", paths.ToArray()) + "\"";
                }
                else args = "remove";
                var psi = new ProcessStartInfo { FileName = exe, Arguments = args, UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
                var pr = Process.Start(psi);
                pr.WaitForExit(60000);
                ConfigStore.Config.Safe.GuardApplied = on && pr.ExitCode == 0;
                ConfigStore.Config.Safe.GuardMessage = on ? (pr.ExitCode == 0 ? "防火墙规则已应用" : "应用失败，退出码 " + pr.ExitCode) : "已解除";
                ConfigStore.Save();
                Nav("security");
            }
            catch (Exception ex) { MessageBox.Show(this, "系统级保护操作失败（可能取消了 UAC）: " + ex.Message); }
        }

        // ---------- Schemes ----------

        private Panel PageSchemes()
        {
            var p = NewPage("方案管理");
            var cfg = ConfigStore.Config;
            var g = Theme.G("方案名称", "保存时间", "当前");
            AddBlock(p, g, 200);
            foreach (var sc in cfg.Schemes)
            {
                int i = g.Rows.Add(sc.Name, FmtTime(sc.CreatedAt), sc.Name == cfg.ActiveScheme ? "●" : "");
                g.Rows[i].Tag = sc.Name;
            }
            var name = Theme.T("", 240);
            var b1 = Theme.B("保存当前为方案", (s, e) =>
            {
                var n = name.Text.Trim(); if (n.Length == 0) { Toast("请输入方案名称"); return; }
                ConfigStore.SaveScheme(n); Nav("schemes");
            }, Theme.Accent, Color.White);
            AddRow(p, 32, Theme.L("方案名称", Theme.Muted), name, b1);
            var b2 = Theme.B("应用选中方案", (s, e) =>
            {
                var n = SelectedId(g); if (n == null) return;
                if (MessageBox.Show(this, "应用方案会覆盖当前权限、规则、敏感网站、功能策略与安全设置，继续？", "AILink", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
                ConfigStore.ApplyScheme(n); Nav("schemes");
            });
            var b3 = Theme.B("删除选中", (s, e) => { var n = SelectedId(g); if (n == null) return; cfg.Schemes.RemoveAll(x => x.Name == n); ConfigStore.Save(); Nav("schemes"); }, Color.FromArgb(90, 32, 32), Theme.Text);
            var b4 = Theme.B("导出方案", (s, e) => ExportScheme(SelectedId(g)));
            var b5 = Theme.B("导入方案", (s, e) => ImportScheme());
            AddRow(p, 32, b2, b3, b4, b5);
            return p;
        }

        private void ExportScheme(string name)
        {
            var sc = ConfigStore.Config.Schemes.FirstOrDefault(x => x.Name == name); if (sc == null) { Toast("先选中一个方案"); return; }
            using (var sfd = new SaveFileDialog { Filter = "方案文件|*.json", FileName = name + ".scheme.json" })
            {
                if (sfd.ShowDialog(this) != DialogResult.OK) return;
                File.WriteAllText(sfd.FileName, Json.To(sc));
                Toast("已导出: " + sfd.FileName);
            }
        }

        private void ImportScheme()
        {
            using (var ofd = new OpenFileDialog { Filter = "方案文件|*.json" })
            {
                if (ofd.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var sc = Json.From<Scheme>(File.ReadAllText(ofd.FileName));
                    if (sc == null || string.IsNullOrEmpty(sc.Name)) { Toast("方案文件无效"); return; }
                    ConfigStore.Config.Schemes.RemoveAll(x => x.Name == sc.Name);
                    ConfigStore.Config.Schemes.Add(sc); ConfigStore.Save(); Nav("schemes");
                }
                catch (Exception ex) { Toast("导入失败: " + ex.Message); }
            }
        }

        // ---------- Logs ----------

        private Panel PageLogs()
        {
            var p = NewPage("日志");
            var bar = new Panel { Height = 34 };
            AddBlock(p, bar, 34);
            bar.Controls.Add(Theme.B("打开 mihomo 内核日志", (s, e) =>
            {
                try
                {
                    var logDir = Path.Combine(AppPaths.DataDir, "logs");
                    Directory.CreateDirectory(logDir);
                    var logFile = Path.Combine(logDir, "mihomo.log");
                    if (!File.Exists(logFile)) File.WriteAllText(logFile, "");
                    Process.Start(new ProcessStartInfo { FileName = "notepad.exe", Arguments = "\"" + logFile + "\"", UseShellExecute = false });
                }
                catch (Exception ex) { Toast("打开失败: " + ex.Message); }
            }));
            var g = Theme.G("时间", "级别", "类别", "内容");
            AddBlock(p, g, 560);
            foreach (var l in ConfigStore.Config.Logs.AsEnumerable().Reverse().Take(200))
                g.Rows.Add(FmtTime(l.Time), l.Level, l.Category, l.Message);
            return p;
        }

        // ---------- Settings ----------

        private Panel PageSettings()
        {
            var p = NewPage("设置");
            var cfg = ConfigStore.Config;
            var s = cfg.Settings;
            Func<string, string, TextBox> row = (label, value) =>
            {
                var l = Theme.L(label, Theme.Muted); l.Location = new Point(20, _y + 4); p.Controls.Add(l);
                var t = Theme.T(value, 320); t.Location = new Point(220, _y); p.Controls.Add(t); _y += 36; return t;
            };
            var tHttp = row("HTTP 代理端口", s.HttpPort.ToString());
            var tSocks = row("SOCKS5 端口", s.SocksPort.ToString());
            var tCtl = row("控制 API 端口", s.ControlPort.ToString());
            var tApi = row("内核 API 端口", s.CoreApiPort.ToString());
            var tEgress = row("出口 IP 检测 URL", s.EgressCheckUrl);
            var tLat = row("延迟测试 URL", s.LatencyTestUrl);
            var tTimeout = row("测速超时(ms)", s.LatencyTimeoutMs.ToString());
            var tDl = row("下载目录", s.DownloadDir);
            var tGit = row("Git 路径（留空用随附 MinGit）", s.GitPath);
            var tBrowser = row("浏览器路径（留空用 Edge）", s.BrowserPath);
            var tPBrowser = row("受保护浏览器路径（安全模式需独立路径）", s.ProtectedBrowserPath);
            var tDebug = row("浏览器调试端口", s.BrowserDebugPort.ToString());

            var c1 = Theme.Chk("启动时最小化到托盘", s.StartMinimized); c1.Location = new Point(220, _y); p.Controls.Add(c1); _y += 28;
            var c2 = Theme.Chk("关闭窗口时最小化到托盘（不退出）", s.CloseToTray); c2.Location = new Point(220, _y); p.Controls.Add(c2); _y += 28;
            var c3 = Theme.Chk("关闭安全模式前二次确认", s.ConfirmBeforeDisableSafe); c3.Location = new Point(220, _y); p.Controls.Add(c3); _y += 28;
            var c4 = Theme.Chk("启动时自动启动 mihomo 内核", s.AutoStartCore); c4.Location = new Point(220, _y); p.Controls.Add(c4); _y += 36;

            var save = Theme.B("保存并重启服务", null, Theme.Accent, Color.White, 160); save.Location = new Point(220, _y); p.Controls.Add(save); _y += 44;
            var data = Theme.L("数据目录：" + AppPaths.DataDir, Theme.Muted, Theme.FSmall); data.Location = new Point(20, _y); p.Controls.Add(data); _y += 24;
            var ver = Theme.L("AILink V14 · 作者 Zylas · GitHub: github.com/ZylasZylasin · zzoppi.top · 本软件不修改系统全局代理，仅处理交给它的任务。", Theme.Muted, Theme.FSmall); ver.Location = new Point(20, _y); p.Controls.Add(ver);

            save.Click += (x, e) =>
            {
                int v;
                if (int.TryParse(tHttp.Text.Trim(), out v)) s.HttpPort = v;
                if (int.TryParse(tSocks.Text.Trim(), out v)) s.SocksPort = v;
                if (int.TryParse(tCtl.Text.Trim(), out v)) s.ControlPort = v;
                if (int.TryParse(tApi.Text.Trim(), out v)) s.CoreApiPort = v;
                s.EgressCheckUrl = tEgress.Text.Trim();
                s.LatencyTestUrl = tLat.Text.Trim();
                if (int.TryParse(tTimeout.Text.Trim(), out v)) s.LatencyTimeoutMs = v;
                s.DownloadDir = tDl.Text.Trim();
                s.GitPath = tGit.Text.Trim();
                s.BrowserPath = tBrowser.Text.Trim();
                s.ProtectedBrowserPath = tPBrowser.Text.Trim();
                if (int.TryParse(tDebug.Text.Trim(), out v)) s.BrowserDebugPort = v;
                s.StartMinimized = c1.Checked; s.CloseToTray = c2.Checked; s.ConfirmBeforeDisableSafe = c3.Checked; s.AutoStartCore = c4.Checked;
                ConfigStore.Save();
                LocalGateway.Instance.Start();
                ControlServer.Instance.Start();
                Task.Run(() => CoreManager.Instance.Sync());
                Toast("设置已保存");
            };
            return p;
        }
    }
}
