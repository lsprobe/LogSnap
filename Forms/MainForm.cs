using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;
using ITDiagnosticsTool.Collectors;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Forms
{
    public class MainForm : Form
    {
        // ── Fields ────────────────────────────────────────────────────────────
        private AppSettings _settings;
        private CollectedData _data;
        private CollectionMode _mode;

        private Panel _pnlToolbar;
        private TextBox _txtIp, _txtUser, _txtPass;
        private Button _btnConnect;
        private Label _lblConnStatus;
        private Button _btnSwitchMode;
        private Button _btnPerfTest;
        private Button _btnRemotePs;
        private Panel _perfFill;                       // blue progress line under the perf-test button
        private System.Windows.Forms.Timer _perfTimer;
        private DateTime _perfStart;
        private const double PerfEstMs = 40000;        // estimated total run (latency benches + 30s CPU load)

        // Landing scan buttons (turn into a progress bar with live step text while scanning)
        private Panel _landingStdBtn, _landingDeepBtn;
        private Label _landingStdLbl, _landingDeepLbl;
        private Panel _landingActiveBtn;
        private Label _landingActiveLbl;
        private System.Windows.Forms.Timer _landingTimer;
        private string _landingBaseText;
        private string _lastStep;                      // latest collection step, for the live label
        private int _stepNum;                          // live progress: current step number
        private int _stepTotal;                        // live progress: total steps this run

        private Panel _pnlSidebar;
        private Button[] _navBtns;
        private BadgeLabel[] _navBadges;
        private Panel[] _navRows;

        private Panel _pnlContent;
        private Panel[] _panels;

        private Panel _pnlBottom;
        private Label _lblFolderPath;
        private Button _btnChangePath;
        private Button _btnOpenFolder;
        private Button _btnExportAI;

        private int _currentNav = 21;   // land on Overview
        private EventHandler _sysResizeHandler;

        // ── Colors ────────────────────────────────────────────────────────────
        private static readonly Color SidebarBg      = Color.FromArgb(24, 27, 40);
        private static readonly Color SidebarText    = Color.FromArgb(148, 155, 180);
        private static readonly Color SidebarActiveBg= Color.FromArgb(35, 56, 88);
        private static readonly Color SidebarActiveFg= Color.White;
        private static readonly Color ContentBg      = Color.White;
        private static readonly Color ToolbarBg      = Color.FromArgb(246, 248, 250);
        private static readonly Color ToolbarBorder  = Color.FromArgb(218, 222, 230);
        private static readonly Color BottomBg       = Color.FromArgb(238, 242, 248);
        private static readonly Color BottomBorder   = Color.FromArgb(208, 214, 224);
        private static readonly Color TextPrimary    = Color.FromArgb(20, 26, 48);
        private static readonly Color TextSecond     = Color.FromArgb(92, 102, 128);
        private static readonly Color BadgeClr       = Color.FromArgb(218, 60, 20);
        private static readonly Color AccentBlue     = Color.FromArgb(0, 120, 212);
        private static readonly Color AccentGreen    = Color.FromArgb(0, 138, 55);
        private static readonly Color CardBg         = Color.FromArgb(247, 249, 252);
        private static readonly Color CardBorder     = Color.FromArgb(220, 226, 235);
        private static readonly Color AlertRedBg     = Color.FromArgb(255, 236, 236);
        private static readonly Color AlertRedFg     = Color.FromArgb(180, 38, 38);
        private static readonly Color AlertRedBdr    = Color.FromArgb(200, 80, 80);
        private static readonly Color AlertYelBg     = Color.FromArgb(255, 248, 220);
        private static readonly Color AlertYelFg     = Color.FromArgb(148, 98, 18);
        private static readonly Color AlertYelBdr    = Color.FromArgb(196, 150, 40);
        private static readonly Color GridHdrBg      = Color.FromArgb(244, 246, 250);
        private static readonly Color GridRowAlt     = Color.FromArgb(249, 251, 255);
        private static readonly Color GridBorder     = Color.FromArgb(226, 230, 238);

        // ── Nav items ─────────────────────────────────────────────────────────
        private static readonly string[] NavIcons = {
            "▣", "◈", "↺", "☰", "⚙", "▷", "◷",
            "≡", "◎", "△", "∿", "▦", "⚠", "⏻", "⊞", "✸", "⊗", "☾", "▮", "⚡", "❖", "⌂", "⟳", "▥"
        };
        private static readonly string[] NavKeys = {
            "nav.sistema","nav.tinklas","nav.updates","nav.programos",
            "nav.tvark","nav.startup","nav.tasks",
            "nav.services","nav.processes","nav.crash","nav.reliability",
            "nav.diskhealth","nav.bsod","nav.shutdowns","nav.store","nav.whea","nav.devices",
            "nav.power","nav.battery","nav.performance","nav.security","nav.overview","nav.recent",
            "nav.diskspace"
        };
        // Sidebar display order — flat list, no section headers, related items adjacent.
        // Values are panel/badge indices (unchanged); only the visual arrangement differs.
        // 20 = Security, 21 = Overview, 22 = Recent Changes.
        private static readonly int[][] NavGroups = {
            new int[] { 21, 0, 1, 19, 20, 11, 23, 18, 15, 4, 16 }, // overview, system, network, perf, security, disk health, disk space, hardware
            new int[] { 3, 14, 2, 22, 5, 6, 7, 8 }, // installed / running software + recent changes
            new int[] { 9, 12, 13, 17, 10 }       // crashes & stability
        };

        // ── Constructor ───────────────────────────────────────────────────────
        public MainForm(CollectionMode mode, AppSettings settings)
        {
            _mode = mode;
            _settings = settings ?? new AppSettings { Mode = mode };
            if (string.IsNullOrEmpty(_settings.OutputFolder))
                _settings.OutputFolder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "ITDiag");
            Localization.SetLanguage(_settings.Language);
            InitializeComponent();
            BuildSidebar();
            BuildContentPanels();
            ShowPanel(21);   // Overview is the landing page
            ApplyLocalization();
        }

        // Render the pre-scan landing once the form has its real size (ClientSize is
        // only valid after the window is shown - doing it in the ctor mis-sizes the cards).
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_data == null) PopulateOverview();
        }

        // ── InitializeComponent ───────────────────────────────────────────────
        private void InitializeComponent()
        {
            Text = BrandHelper.AppTitle;
            if (BrandHelper.AppIcon != null) Icon = BrandHelper.AppIcon;
            Size = new Size(1150, 880);
            MinimumSize = new Size(940, 600);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = ContentBg;
            Font = new Font("Segoe UI", 9f);

            _pnlToolbar = new Panel { Dock = DockStyle.Top, Height = 52, BackColor = ToolbarBg };
            _pnlToolbar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var p = new Pen(ToolbarBorder))
                    e.Graphics.DrawLine(p, 0, _pnlToolbar.Height - 1, _pnlToolbar.Width, _pnlToolbar.Height - 1);
            };
            BuildToolbar();

            // AutoScroll so the nav list stays reachable at small window heights
            _pnlSidebar = new Panel
            {
                Dock = DockStyle.Left, Width = 200, BackColor = SidebarBg, AutoScroll = true
            };

            _pnlContent = new Panel { Dock = DockStyle.Fill, BackColor = ContentBg };

            _pnlBottom = new Panel { Dock = DockStyle.Bottom, Height = 46, BackColor = BottomBg };
            _pnlBottom.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var p = new Pen(BottomBorder))
                    e.Graphics.DrawLine(p, 0, 0, _pnlBottom.Width, 0);
            };
            BuildBottomBar();

            Controls.Add(_pnlContent);
            Controls.Add(_pnlSidebar);
            BuildAdminBanner();   // Dock=Top, added before toolbar so it sits just below it
            Controls.Add(_pnlToolbar);
            Controls.Add(_pnlBottom);
        }

        // Amber strip below the toolbar shown only when NOT elevated, with a one-click
        // relaunch. Admin unlocks disk wear/temp, slow-boot culprits, BitLocker, sleep study.
        private void BuildAdminBanner()
        {
            if (IsElevatedProcess()) return;

            var banner = new Panel { Dock = DockStyle.Top, Height = 28, BackColor = Color.FromArgb(253, 243, 226) };
            banner.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var p = new Pen(Color.FromArgb(240, 217, 168)))
                    e.Graphics.DrawLine(p, 0, banner.Height - 1, banner.Width, banner.Height - 1);
            };
            banner.Controls.Add(new Label
            {
                AutoSize = false, Dock = DockStyle.Fill, ForeColor = Color.FromArgb(107, 74, 18),
                Font = new Font("Segoe UI", 8.5f), TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(12, 0, 0, 0),
                Text = "Running without administrator — disk wear/temperature, slow-boot culprits, BitLocker and sleep study are limited."
            });
            var relaunch = new Button
            {
                Text = "Relaunch as admin", Dock = DockStyle.Right, Width = 150,
                BackColor = Color.FromArgb(133, 79, 11), ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat, Font = new Font("Segoe UI", 8.5f), Cursor = Cursors.Hand
            };
            relaunch.FlatAppearance.BorderSize = 0;
            relaunch.Click += delegate { RelaunchAsAdmin(); };
            banner.Controls.Add(relaunch);
            relaunch.BringToFront();

            Controls.Add(banner);
        }

        private void RelaunchAsAdmin()
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo(Application.ExecutablePath)
                { UseShellExecute = true, Verb = "runas" };
                System.Diagnostics.Process.Start(psi);
                Application.Exit();
            }
            catch (Exception ex)
            {
                // User declined the UAC prompt, or launch failed
                Logger.Log("RelaunchAsAdmin: " + ex.Message);
            }
        }

        private static bool IsElevatedProcess()
        {
            try
            {
                using (var id = System.Security.Principal.WindowsIdentity.GetCurrent())
                    return new System.Security.Principal.WindowsPrincipal(id)
                        .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        // ── Toolbar ───────────────────────────────────────────────────────────
        private void BuildToolbar()
        {
            int x = 12, y = 11;

            if (_mode == CollectionMode.Network)
            {
                TbLabel("IP:", ref x, y);
                _txtIp   = TbBox(ref x, y, 110); _txtIp.Text = _settings.TargetIp ?? "";
                TbLabel(Localization.T("tb.user") + ":", ref x, y);
                _txtUser = TbBox(ref x, y, 105); _txtUser.Text = _settings.Username ?? "";
                TbLabel(Localization.T("tb.pass") + ":", ref x, y);
                _txtPass = TbBox(ref x, y, 105); _txtPass.PasswordChar = '•'; _txtPass.Text = _settings.Password ?? "";

                x += 4;
                _btnConnect = TbBtn("↻  " + Localization.T("tb.connect"), AccentBlue, ref x, y, 162);
                _btnConnect.Click += BtnConnect_Click;
            }
            else
            {
                var desc = new Label
                {
                    AutoSize = false, Size = new Size(210, 30),
                    Location = new Point(x, y), ForeColor = TextSecond,
                    TextAlign = ContentAlignment.MiddleLeft,
                    Text = Localization.T("tb.local_desc")
                };
                _pnlToolbar.Controls.Add(desc);
                x += 218;
                _btnConnect = TbBtn("▶  " + Localization.T("tb.collect"), AccentGreen, ref x, y, 150);
                _btnConnect.Click += BtnConnect_Click;
            }

            // Status label (both modes) — shows Connecting / Connected / Collecting: ...
            x += 8;
            _lblConnStatus = new Label
            {
                AutoSize = false, AutoEllipsis = true,
                Location = new Point(x, y + 8), Height = 18, Width = 200,
                ForeColor = TextSecond,
                Font = new Font("Segoe UI", 8.5f),
                Text = ""
            };
            _pnlToolbar.Controls.Add(_lblConnStatus);

            // Enter key in any toolbar field triggers Connect & Collect
            AcceptButton = _btnConnect;

            _btnSwitchMode = new Button
            {
                Size = new Size(130, 28), Anchor = AnchorStyles.Top | AnchorStyles.Right,
                BackColor = ToolbarBg, ForeColor = TextSecond,
                FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand
            };
            _btnSwitchMode.FlatAppearance.BorderColor = ToolbarBorder;
            _btnSwitchMode.Click += BtnSwitchMode_Click;
            _pnlToolbar.Controls.Add(_btnSwitchMode);

            // Live latency test - local only (needs to run on the machine itself)
            if (_mode == CollectionMode.Local)
            {
                _btnPerfTest = new Button
                {
                    Size = new Size(150, 28), Anchor = AnchorStyles.Top | AnchorStyles.Right,
                    BackColor = AccentBlue, ForeColor = Color.White,
                    FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
                    Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                    Text = "⏱  " + Localization.T("pf.testbtn"), Enabled = false
                };
                _btnPerfTest.FlatAppearance.BorderSize = 0;
                _btnPerfTest.Click += BtnPerfTest_Click;
                _pnlToolbar.Controls.Add(_btnPerfTest);

                // Blue progress line that fills left->right under the button during the test
                _perfFill = new Panel
                {
                    Size = new Size(0, 3), Visible = false,
                    BackColor = Color.FromArgb(0, 120, 215),
                    Anchor = AnchorStyles.Top | AnchorStyles.Right
                };
                _pnlToolbar.Controls.Add(_perfFill);

                _perfTimer = new System.Windows.Forms.Timer { Interval = 100 };
                _perfTimer.Tick += PerfTimer_Tick;
            }

            // Remote PowerShell - network only (run AI-suggested read-only commands via WMI+SMB)
            if (_mode == CollectionMode.Network)
            {
                _btnRemotePs = new Button
                {
                    Size = new Size(160, 28), Anchor = AnchorStyles.Top | AnchorStyles.Right,
                    BackColor = AccentBlue, ForeColor = Color.White,
                    FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
                    Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                    Text = "Remote PowerShell"
                };
                _btnRemotePs.FlatAppearance.BorderSize = 0;
                _btnRemotePs.Click += BtnRemotePs_Click;
                _pnlToolbar.Controls.Add(_btnRemotePs);
            }

            _pnlToolbar.Resize += delegate { PosToolbarRight(); };
            Load += delegate { PosToolbarRight(); };
        }

        private void PosToolbarRight()
        {
            int r = _pnlToolbar.Width - 10, y = 12;
            _btnSwitchMode.Location = new Point(r - _btnSwitchMode.Width, y);
            if (_btnPerfTest != null)
                _btnPerfTest.Location = new Point(_btnSwitchMode.Location.X - _btnPerfTest.Width - 8, y);
            if (_btnRemotePs != null)
                _btnRemotePs.Location = new Point(_btnSwitchMode.Location.X - _btnRemotePs.Width - 8, y);
            if (_perfFill != null && _btnPerfTest != null)
                _perfFill.Location = new Point(_btnPerfTest.Location.X, _btnPerfTest.Bottom + 1);

            // Clamp the status label so a long "Collecting: X..." can't run under the right buttons.
            if (_lblConnStatus != null)
            {
                int leftmostRight = _btnRemotePs != null ? _btnRemotePs.Location.X
                                  : (_btnPerfTest != null ? _btnPerfTest.Location.X : _btnSwitchMode.Location.X);
                _lblConnStatus.Width = Math.Max(60, leftmostRight - _lblConnStatus.Left - 12);
            }
        }

        private void PerfTimer_Tick(object sender, EventArgs e)
        {
            if (_perfFill == null || _btnPerfTest == null) return;
            double el = (DateTime.UtcNow - _perfStart).TotalMilliseconds;
            double frac = el / PerfEstMs; if (frac > 0.97) frac = 0.97;   // hold near-full until it really finishes
            _perfFill.Width = (int)(_btnPerfTest.Width * frac);
            int rem = (int)Math.Ceiling((PerfEstMs - el) / 1000.0); if (rem < 0) rem = 0;
            _btnPerfTest.Text = "⏱  Testing… " + rem + "s";
        }

        private void BtnPerfTest_Click(object sender, EventArgs e)
        {
            if (_btnPerfTest == null) return;

            // Reassuring, non-scary heads-up: the test briefly maxes the CPU on purpose.
            DialogResult go = MessageBox.Show(this,
                "The performance test runs a 30-second all-core CPU load to check whether the " +
                "processor is really being throttled.\r\n\r\n" +
                "This briefly pushes CPU usage to ~100% — it is safe, temporary, and stops on its own. " +
                "The machine may feel busy for about half a minute.\r\n\r\nStart the test?",
                "Performance test", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
            if (go != DialogResult.OK) return;

            _btnPerfTest.Enabled = false;
            _btnPerfTest.Text = "⏱  Testing… " + (int)(PerfEstMs / 1000) + "s";
            StartPerfProgress();
            ShowPanel(19);

            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                LatencyTest result = null;
                try { result = new LatencyBenchmark().Run(); }
                catch (Exception ex) { Logger.LogError("LatencyBenchmark", ex); }

                Invoke(new Action(delegate
                {
                    StopPerfProgress();

                    if (result != null && _data != null)
                    {
                        _data.LatencyTest = result;
                        try { QualifyThrottleWithLoadTest(_data); } catch { }
                        try { ComputeSlownessVerdict(_data); } catch { }
                        PopulatePerformance();
                        UpdateBadges(_data);
                    }
                    _btnPerfTest.Enabled = true;
                    _btnPerfTest.Text = "⏱  " + Localization.T("pf.testbtn");
                }));
            });
        }

        private void StartPerfProgress()
        {
            _perfStart = DateTime.UtcNow;
            if (_perfFill != null) { _perfFill.Width = 0; _perfFill.Visible = true; _perfFill.BringToFront(); }
            if (_perfTimer != null) _perfTimer.Start();
        }

        private void StopPerfProgress()
        {
            if (_perfTimer != null) _perfTimer.Stop();
            if (_perfFill != null) _perfFill.Visible = false;
            // PerfTimer_Tick hijacks the Performance-test button text ("Testing… Ns") - restore
            // it here so a deep scan doesn't leave the button frozen mid-countdown.
            if (_btnPerfTest != null) { _btnPerfTest.Text = "⏱  " + Localization.T("pf.testbtn"); _btnPerfTest.Enabled = true; }
        }

        // After the active CPU load test, turn the ambiguous passive Event 37 row into a
        // confirmed / cleared verdict based on what the CPU actually did under load.
        private void QualifyThrottleWithLoadTest(CollectedData d)
        {
            if (d == null || d.SystemPerf == null || d.LatencyTest == null || !d.LatencyTest.CpuTestRun) return;

            PerfItem row = null;
            foreach (var it in d.SystemPerf) if (it.Name == "CPU throttling") { row = it; break; }
            if (row == null) return;

            LatencyTest lt = d.LatencyTest;
            if (lt.CpuPeakMhz <= 0) return;

            // Facts only - append the measured clocks to the Event 37 finding, no verdict.
            // If the load test never saturated the CPU, say so instead of a misleading number.
            if (lt.CpuLoadInconclusive)
            {
                row.Value += ". 30s load test inconclusive - CPU reached only " +
                             Math.Round(lt.CpuLoadPct) + "% load (machine busy); clocks not a valid throttle signal";
            }
            else
            {
                double basem = lt.CpuBaseMhz;
                int peakPct = basem > 0 ? (int)Math.Round(lt.CpuPeakMhz / basem * 100) : 0;
                row.Value += ". 30s all-core load test: base " + Math.Round(basem) + " MHz, peak " +
                             Math.Round(lt.CpuPeakMhz) + " MHz (" + peakPct + "% of base), sustained " +
                             Math.Round(lt.CpuSustainedMhz) + " MHz at " + Math.Round(lt.CpuLoadPct) + "% load";
                row.Level = lt.CpuDrooped ? "warn" : "ok";
            }
            row.Source = "System event log · Kernel-Processor-Power 37 + live CPU load test";
        }

        private void TbLabel(string text, ref int x, int y)
        {
            var l = new Label
            {
                AutoSize = true, Location = new Point(x, y + 7),
                ForeColor = TextSecond, Font = new Font("Segoe UI", 8.5f), Text = text
            };
            _pnlToolbar.Controls.Add(l);
            x += l.PreferredWidth + 4;
        }

        private TextBox TbBox(ref int x, int y, int w)
        {
            var tb = new TextBox
            {
                Size = new Size(w, 26), Location = new Point(x, y + 1),
                BackColor = Color.White, ForeColor = TextPrimary,
                BorderStyle = BorderStyle.FixedSingle, Font = new Font("Segoe UI", 9f)
            };
            _pnlToolbar.Controls.Add(tb);
            x += w + 8;
            return tb;
        }

        private Button TbBtn(string text, Color bg, ref int x, int y, int w)
        {
            var btn = new Button
            {
                Size = new Size(w, 30), Location = new Point(x, y),
                BackColor = bg, ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat, Text = text,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), Cursor = Cursors.Hand
            };
            btn.FlatAppearance.BorderSize = 0;
            _pnlToolbar.Controls.Add(btn);
            x += w + 6;
            return btn;
        }

        // ── Bottom bar ────────────────────────────────────────────────────────
        private void BuildBottomBar()
        {
            int x = 12, y = 9;

            Image barLogo = BrandHelper.LogoLs ?? BrandHelper.LogoMark;
            if (barLogo != null)
            {
                var ico = new PictureBox
                {
                    Size = new Size(24, 24), Location = new Point(x, y),
                    SizeMode = PictureBoxSizeMode.Zoom, Image = barLogo,
                    BackColor = Color.Transparent
                };
                _pnlBottom.Controls.Add(ico);
            }
            else
            {
                var ico = new Label
                {
                    AutoSize = true, Location = new Point(x, y + 3),
                    ForeColor = TextSecond, Font = new Font("Segoe UI", 11f), Text = "◫"
                };
                _pnlBottom.Controls.Add(ico);
            }
            x += 26;

            _lblFolderPath = new Label
            {
                AutoSize = false, Size = new Size(340, 26),
                Location = new Point(x, y + 2), ForeColor = TextSecond,
                Font = new Font("Segoe UI", 8.5f),
                TextAlign = ContentAlignment.MiddleLeft,
                Text = _settings.OutputFolder
            };
            _pnlBottom.Controls.Add(_lblFolderPath);
            x += 346;

            _btnChangePath = MkBtn(ref x, y, 68, Localization.T("tb.change_output"), ToolbarBg, TextSecond);
            _btnChangePath.FlatAppearance.BorderColor = ToolbarBorder;
            _btnChangePath.Click += BtnChangePath_Click;

            // Right-anchored buttons
            _btnExportAI = new Button
            {
                Size = new Size(190, 28), Anchor = AnchorStyles.Top | AnchorStyles.Right,
                BackColor = AccentGreen, ForeColor = Color.White, FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold), Cursor = Cursors.Hand,
                Enabled = false
            };
            _btnExportAI.FlatAppearance.BorderSize = 0;
            _btnExportAI.Click += BtnExportAI_Click;

            _btnOpenFolder = new Button
            {
                Size = new Size(108, 28), Anchor = AnchorStyles.Top | AnchorStyles.Right,
                BackColor = ToolbarBg, ForeColor = TextSecond, FlatStyle = FlatStyle.Flat,
                Text = "↗  Open", Font = new Font("Segoe UI", 8.5f), Cursor = Cursors.Hand,
                Enabled = false
            };
            _btnOpenFolder.FlatAppearance.BorderColor = ToolbarBorder;
            _btnOpenFolder.Click += delegate
            {
                if (Directory.Exists(_settings.OutputFolder))
                    System.Diagnostics.Process.Start("explorer.exe", _settings.OutputFolder);
            };

            _pnlBottom.Controls.AddRange(new Control[] { _btnExportAI, _btnOpenFolder });
            _pnlBottom.Resize += delegate { PosBotRight(); };
            Load += delegate { PosBotRight(); };
        }

        private Button MkBtn(ref int x, int y, int w, string text, Color bg, Color fg)
        {
            var b = new Button
            {
                Size = new Size(w, 28), Location = new Point(x, y),
                BackColor = bg, ForeColor = fg, FlatStyle = FlatStyle.Flat,
                Text = text, Font = new Font("Segoe UI", 8.5f), Cursor = Cursors.Hand
            };
            b.FlatAppearance.BorderColor = ToolbarBorder;
            _pnlBottom.Controls.Add(b);
            x += w + 6;
            return b;
        }

        private void PosBotRight()
        {
            int r = _pnlBottom.Width - 12, y = 9;
            _btnExportAI.Location = new Point(r - _btnExportAI.Width, y);
            r -= _btnExportAI.Width + 8;
            _btnOpenFolder.Location = new Point(r - _btnOpenFolder.Width, y);
        }

        // ── Sidebar ───────────────────────────────────────────────────────────
        private void BuildSidebar()
        {
            int n = NavKeys.Length;
            _navBtns   = new Button[n];
            _navBadges = new BadgeLabel[n];
            _navRows   = new Panel[n];

            int y = 12;
            for (int g = 0; g < NavGroups.Length; g++)
            {
                if (g > 0) y += 10;  // subtle gap between logical groups (no header text)
                foreach (int idx in NavGroups[g])
                    y = AddNavRow(idx, y);
            }
        }

        private int AddNavRow(int idx, int y)
        {
            // 183 wide leaves room for the scrollbar so no horizontal one ever appears
            var row = new Panel
            {
                Location = new Point(0, y), Size = new Size(183, 29),
                BackColor = SidebarBg
            };

            var btn = new Button
            {
                Dock = DockStyle.Fill,
                Text = "   " + NavIcons[idx] + "  " + Localization.T(NavKeys[idx]),
                TextAlign = ContentAlignment.MiddleLeft,
                BackColor = SidebarBg, ForeColor = SidebarText,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9f), Cursor = Cursors.Hand,
                Tag = idx
            };
            btn.FlatAppearance.BorderSize = 0;
            btn.FlatAppearance.MouseOverBackColor = Color.FromArgb(34, 38, 56);
            btn.Click += NavClick;

            var badge = new BadgeLabel { Location = new Point(150, 5), Visible = false };

            _navBtns[idx]   = btn;
            _navBadges[idx] = badge;
            _navRows[idx]   = row;

            row.Controls.Add(btn);
            row.Controls.Add(badge);
            badge.BringToFront();
            _pnlSidebar.Controls.Add(row);
            return y + 29;
        }

        private void NavClick(object sender, EventArgs e) { ShowPanel((int)((Button)sender).Tag); }

        // ── Content panels ────────────────────────────────────────────────────
        private void BuildContentPanels()
        {
            _panels = new Panel[NavKeys.Length];
            for (int i = 0; i < NavKeys.Length; i++)
            {
                _panels[i] = new Panel
                {
                    Dock = DockStyle.Fill, AutoScroll = true,
                    BackColor = ContentBg, Visible = false
                };
                _pnlContent.Controls.Add(_panels[i]);
            }
        }

        private void ShowPanel(int idx)
        {
            for (int i = 0; i < _panels.Length; i++)
            {
                _panels[i].Visible = (i == idx);
                bool act = (i == idx);
                _navRows[i].BackColor = act ? SidebarActiveBg : SidebarBg;
                _navBtns[i].BackColor = act ? SidebarActiveBg : SidebarBg;
                _navBtns[i].ForeColor = act ? SidebarActiveFg : SidebarText;
                _navBtns[i].FlatAppearance.MouseOverBackColor =
                    act ? SidebarActiveBg : Color.FromArgb(34, 38, 56);
            }
            _currentNav = idx;
        }

        // ── Localization ──────────────────────────────────────────────────────
        private void ApplyLocalization()
        {
            for (int i = 0; i < _navBtns.Length; i++)
                _navBtns[i].Text = "   " + NavIcons[i] + "  " + Localization.T(NavKeys[i]);

            if (_btnConnect != null)
                _btnConnect.Text = _mode == CollectionMode.Network
                    ? "↻  " + Localization.T("tb.connect")
                    : "▶  " + Localization.T("tb.collect");

            if (_btnSwitchMode != null)  _btnSwitchMode.Text  = "⟲  " + Localization.T("tb.switch_mode");
            if (_btnExportAI != null)    _btnExportAI.Text    = "▤  " + Localization.T("tb.ai");
            if (_btnChangePath != null)  _btnChangePath.Text  = Localization.T("tb.change_output");
            if (_lblFolderPath != null)  _lblFolderPath.Text  = _settings.OutputFolder;
        }

        // ── Badge update ──────────────────────────────────────────────────────
        private void UpdateBadges(CollectedData d)
        {
            if (d == null) return;

            SetBadge(0, 0);
            SetBadge(1, 0);

            int badUpd = 0;
            if (d.Updates != null)
                foreach (var u in d.Updates)
                    if (u.Status != null && (u.Status.StartsWith("Failed") || u.Status.StartsWith("Aborted")))
                        badUpd++;
            SetBadge(2, badUpd);

            int susProg = 0;
            if (d.Programs != null) foreach (var p in d.Programs) if (p.IsSuspicious) susProg++;
            SetBadge(3, susProg);

            int oldDrv = 0;
            if (d.Drivers != null) foreach (var dr in d.Drivers) if (dr.IsOld) oldDrv++;
            SetBadge(4, oldDrv);

            int susStart = 0;
            if (d.StartupItems != null) foreach (var si in d.StartupItems) if (si.IsSuspicious) susStart++;
            SetBadge(5, 0);

            int recTasks = 0;
            if (d.ScheduledTasks != null) foreach (var t in d.ScheduledTasks) if (t.IsRecent) recTasks++;
            SetBadge(6, recTasks);

            int probSvc = 0;
            if (d.Services != null) foreach (var svc in d.Services) if (svc.IsProblematic) probSvc++;
            SetBadge(7, probSvc);

            int hiCpu = 0;
            if (d.Processes != null) foreach (var pr in d.Processes) if (pr.IsHighCpu) hiCpu++;
            SetBadge(8, hiCpu);

            SetBadge(9, d.CrashEvents != null ? d.CrashEvents.Count : 0);
            SetBadge(10, 0);

            int badDisks = 0;
            if (d.Disks != null) foreach (var dk in d.Disks) if (dk.HasWarning) badDisks++;
            SetBadge(11, badDisks);

            SetBadge(12, d.Minidumps != null ? d.Minidumps.Count : 0);

            int badShut = 0;
            if (d.Shutdowns != null) foreach (var sh in d.Shutdowns) if (sh.IsBad) badShut++;
            SetBadge(13, badShut);

            int badStore = 0;
            if (d.StoreApps != null) foreach (var sa in d.StoreApps) if (sa.HasFailure) badStore++;
            SetBadge(14, badStore);

            SetBadge(15, (d.HardwareErrors != null ? d.HardwareErrors.Count : 0)
                + (d.MemoryTest != null && d.MemoryTest.WasRun && d.MemoryTest.HasErrors ? 1 : 0)
                + (d.Gpu != null ? d.Gpu.DriverCrashes + d.Gpu.VideoHwErrors : 0));
            SetBadge(16, d.ProblemDevices != null ? d.ProblemDevices.Count : 0);

            int badPower = 0;
            if (d.PowerSessions != null) foreach (var ps in d.PowerSessions) if (ps.IsBad) badPower++;
            SetBadge(17, badPower);

            int wornBat = 0;
            if (d.Batteries != null) foreach (var bt in d.Batteries) if (bt.HasWarning) wornBat++;
            SetBadge(18, wornBat);

            int perfBad = 0;
            if (d.SystemPerf != null) foreach (var p in d.SystemPerf) if (p.Level == "bad") perfBad++;
            if (d.ProfileDiag != null)
            {
                if (d.ProfileDiag.Items != null) foreach (var p in d.ProfileDiag.Items) if (p.Level == "bad") perfBad++;
                if (d.ProfileDiag.RegistryHealth != null) foreach (var p in d.ProfileDiag.RegistryHealth) if (p.Level == "bad") perfBad++;
                if (d.ProfileDiag.MappedDrives != null) foreach (var m in d.ProfileDiag.MappedDrives) if (!m.Ok) perfBad++;
            }
            SetBadge(19, perfBad);

            int secBad = 0;
            if (d.Security != null) foreach (var p in d.Security) if (p.Level == "bad" || p.Level == "warn") secBad++;
            SetBadge(20, secBad);
        }

        private void SetBadge(int idx, int count)
        {
            if (idx < 0 || idx >= _navBadges.Length) return;
            if (InvokeRequired) { Invoke(new Action<int, int>(SetBadge), idx, count); return; }
            _navBadges[idx].Visible = count > 0;
            _navBadges[idx].Text = count > 99 ? "99" : count.ToString();
        }

        // ── Data collection ───────────────────────────────────────────────────
        private bool _scanning;

        private void BtnConnect_Click(object sender, EventArgs e) { RunScan(false); }

        // Standard scan (deep=false) = the collectors only. Deep scan (deep=true, local)
        // adds the 30s CPU load test + per-user profile sizing.
        private async void RunScan(bool deep)
        {
            if (_scanning) return;

            if (deep && _mode == CollectionMode.Local)
            {
                DialogResult go = MessageBox.Show(this,
                    "Deep scan also runs a 30-second all-core CPU load test (throttle check) and " +
                    "measures each user profile's size.\r\n\r\n" +
                    "The CPU test briefly pushes usage to ~100% — it is safe, temporary, and stops on " +
                    "its own. The whole scan takes about 2–3 minutes.\r\n\r\nStart the deep scan?",
                    "Deep scan", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
                if (go != DialogResult.OK) return;
            }

            _scanning = true;
            _btnConnect.Enabled = false;
            _btnConnect.Text = _mode == CollectionMode.Network ? "↻  Connecting..." : "▶  Collecting...";
            SetConnStatus("● " + (_mode == CollectionMode.Network ? "Connecting..." : "Collecting..."), AccentBlue);
            StartLandingProgress(deep);

            try
            {
                if (_mode == CollectionMode.Network)
                {
                    _settings.TargetIp  = _txtIp.Text.Trim();
                    _settings.Username  = _txtUser.Text.Trim();
                    _settings.Password  = _txtPass.Text;
                    if (string.IsNullOrEmpty(_settings.TargetIp))
                    {
                        MessageBox.Show(Localization.T("err.no_ip"), "Error",
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                }

                AppSettings cap = _settings; bool capDeep = deep;
                _data = await Task.Run(() => CollectAll(cap, capDeep));
                PopulateAllPanels();
                UpdateBadges(_data);
                _btnExportAI.Enabled = true;
                _btnOpenFolder.Enabled = true;
                if (_btnPerfTest != null) _btnPerfTest.Enabled = true;

                // Deep scan already ran the CPU load test - turn the passive throttle row
                // into a confirmed/cleared verdict, same as the Performance test button.
                if (deep && _data != null && _data.LatencyTest != null)
                {
                    try { QualifyThrottleWithLoadTest(_data); } catch { }
                    PopulatePerformance();
                    UpdateBadges(_data);
                }

                string doneName = (_data != null && _data.SystemInfo != null && _data.SystemInfo.ComputerName != null)
                    ? _data.SystemInfo.ComputerName
                    : (_mode == CollectionMode.Network ? _settings.TargetIp : "this PC");
                SetConnStatus("● Done — " + doneName, AccentGreen);
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                SetConnStatus("● Failed", Color.FromArgb(200, 60, 40));
            }
            finally
            {
                StopPerfProgress();
                StopLandingProgress();
                _scanning = false;
                _btnConnect.Enabled = true;
                ApplyLocalization();
            }
        }

        // Turn the clicked landing card button into a progress bar with live step text.
        private void StartLandingProgress(bool deep)
        {
            if (_data != null) return;   // only on the pre-scan landing
            Panel btn   = deep ? _landingDeepBtn : _landingStdBtn;
            Label lbl   = deep ? _landingDeepLbl : _landingStdLbl;
            Panel other = deep ? _landingStdBtn  : _landingDeepBtn;
            if (btn == null || btn.IsDisposed || lbl == null) return;

            _landingActiveBtn = btn;
            _landingActiveLbl = lbl;
            _landingBaseText  = deep ? "Running deep scan" : "Running standard scan";
            _lastStep         = "";
            lbl.Text = _landingBaseText + "…";
            if (other != null && !other.IsDisposed) other.Enabled = false;

            if (_landingTimer == null)
            {
                _landingTimer = new System.Windows.Forms.Timer { Interval = 200 };
                _landingTimer.Tick += LandingTimer_Tick;
            }
            _landingTimer.Start();
        }

        private void LandingTimer_Tick(object sender, EventArgs e)
        {
            if (_landingActiveBtn == null || _landingActiveBtn.IsDisposed || _landingActiveLbl == null) return;
            string step = _lastStep;
            _landingActiveLbl.Text = _landingBaseText + (string.IsNullOrEmpty(step) ? "…" : " — " + step);
        }

        private void StopLandingProgress()
        {
            if (_landingTimer != null) _landingTimer.Stop();
            _landingActiveBtn = null; _landingActiveLbl = null;
            // Failure / cancel leaves the landing up - re-render it so the buttons reset.
            if (_data == null && _panels != null && _panels[21] != null) PopulateOverview();
        }

        private void SetConnStatus(string text, Color color)
        {
            if (InvokeRequired) { Invoke(new Action<string, Color>(SetConnStatus), text, color); return; }
            if (_lblConnStatus != null) { _lblConnStatus.Text = text; _lblConnStatus.ForeColor = color; }
        }

        // In-progress step status (blue), shown live during collection. The button already
        // says "Collecting..."; here we show only WHAT is being collected (no duplicate word).
        private void Status(string step)
        {
            _stepNum++;
            if (_stepNum > _stepTotal) _stepTotal = _stepNum;   // never show e.g. 25/24
            string labeled = _stepTotal > 0
                ? "(" + _stepNum + "/" + _stepTotal + ")  " + step
                : step;
            _lastStep = labeled;
            SetConnStatus("● " + labeled, AccentBlue);
        }

        private CollectedData CollectAll(AppSettings s, bool deep)
        {
            Logger.Init(s.OutputFolder);
            Logger.Log("CollectAll started. Mode=" + s.Mode + " deep=" + deep +
                (s.Mode == CollectionMode.Network ? " IP=" + s.TargetIp + " User=" + s.Username : ""));

            var data = new CollectedData { Settings = s, CollectedAt = DateTime.Now };

            // Live "(n/total)" progress. Network runs no local-only steps, so 24 is exact;
            // local is padded to the most its branches can add, so the counter never overshoots.
            _stepNum = 0;
            _stepTotal = 24;
            if (s.Mode == CollectionMode.Local)
            {
                _stepTotal += 3;            // power config + battery report (if a battery) + profile analysis
                if (deep) _stepTotal += 1;  // live performance test
            }

            System.Management.ManagementScope scope;
            if (s.Mode == CollectionMode.Local)
            {
                Logger.Log("Connecting local WMI");
                scope = new System.Management.ManagementScope(@"\\.\root\cimv2");
                scope.Connect();
                Logger.Log("Local WMI OK");
                SetConnStatus("● Connected (local)", AccentGreen);
            }
            else
            {
                Logger.Log("SMB connect to " + s.TargetIp);
                try { SmbHelper.Connect(s.TargetIp, s.Username, s.Password); }
                catch (Exception ex) { Logger.LogError("SMB", ex); throw; }

                Logger.Log("WMI scope connect");
                scope = SmbHelper.GetWmiScope(s.TargetIp, s.Username, s.Password);
                SetConnStatus("● Connected — " + s.TargetIp, AccentGreen);
                // Connected - the button was showing "Connecting..."; switch it to "Collecting...".
                try { Invoke(new Action(delegate { if (_btnConnect != null) _btnConnect.Text = "↻  Collecting..."; })); } catch { }

                // Show user profile picker on UI thread
                string selSid = null, selUser = null, tip = s.TargetIp;
                Invoke(new Action(() =>
                {
                    using (var dlg = new UserProfileDialog(scope, tip))
                    {
                        if (dlg.ShowDialog(this) == DialogResult.OK)
                        {
                            selSid  = dlg.SelectedSid;
                            selUser = dlg.SelectedUsername;
                        }
                    }
                }));
                s.SelectedUserSid  = selSid;
                s.SelectedUsername = selUser;
                Logger.Log("User profile: " + (selUser ?? "all") + " SID=" + (selSid ?? "none"));
            }

            try
            {
                Status("System info...");
                try { data.SystemInfo = new SystemInfoCollector(scope).Collect(); Logger.Log("SystemInfo OK"); }
                catch (Exception ex) { Logger.LogError("SystemInfoCollector", ex); }

                Status("Network...");
                try { data.NetworkAdapters = new NetworkCollector(scope).Collect(); Logger.Log("Network OK " + data.NetworkAdapters.Count); }
                catch (Exception ex) { Logger.LogError("NetworkCollector", ex); }

                Status("Windows Updates...");
                try { data.Updates = new UpdatesCollector(scope, s.Mode == CollectionMode.Network ? s.TargetIp : null).Collect(); Logger.Log("Updates OK " + data.Updates.Count); }
                catch (Exception ex) { Logger.LogError("UpdatesCollector", ex); }

                Status("Programs...");
                try { data.Programs = new ProgramsCollector(scope, s.SelectedUserSid).Collect(); Logger.Log("Programs OK " + data.Programs.Count); }
                catch (Exception ex) { Logger.LogError("ProgramsCollector", ex); }

                Status("Drivers...");
                try { data.Drivers = new DriversCollector(scope).Collect(); Logger.Log("Drivers OK " + data.Drivers.Count); }
                catch (Exception ex) { Logger.LogError("DriversCollector", ex); }

                Status("Startup apps...");
                try { data.StartupItems = new StartupCollector(scope, s.SelectedUserSid, s).Collect(); Logger.Log("Startup OK " + data.StartupItems.Count); }
                catch (Exception ex) { Logger.LogError("StartupCollector", ex); }

                Status("Scheduled tasks...");
                try { data.ScheduledTasks = new ScheduledTasksCollector(scope, s).Collect(); Logger.Log("Tasks OK " + data.ScheduledTasks.Count); }
                catch (Exception ex) { Logger.LogError("ScheduledTasksCollector", ex); }

                Status("Services...");
                try { data.Services = new ServicesCollector(scope).Collect(); Logger.Log("Services OK " + data.Services.Count); }
                catch (Exception ex) { Logger.LogError("ServicesCollector", ex); }

                Status("Processes...");
                try { data.Processes = new ProcessesCollector(scope).Collect(); Logger.Log("Processes OK " + data.Processes.Count); }
                catch (Exception ex) { Logger.LogError("ProcessesCollector", ex); }

                bool isLocal = s.Mode == CollectionMode.Local;
                var crash = new CrashLogsCollector(isLocal ? null : s.TargetIp, isLocal, s.EventLogHours, isLocal ? null : scope);
                Status("Crash logs...");
                try { data.CrashEvents = crash.CollectEvents(); Logger.Log("CrashEvents OK " + data.CrashEvents.Count); }
                catch (Exception ex) { Logger.LogError("CrashEvents", ex); }
                try { data.DumpFiles = crash.CollectDumpFiles(); Logger.Log("Dumps OK " + data.DumpFiles.Count); }
                catch (Exception ex) { Logger.LogError("Dumps", ex); }

                Status("BSOD analysis...");
                try { data.Minidumps = new MinidumpAnalyzer().Analyze(data.DumpFiles); Logger.Log("Minidumps OK " + data.Minidumps.Count); }
                catch (Exception ex) { Logger.LogError("MinidumpAnalyzer", ex); }

                Status("Shutdowns...");
                try { data.Shutdowns = new ShutdownCollector(isLocal ? null : s.TargetIp, isLocal, 30, isLocal ? null : scope).Collect(); Logger.Log("Shutdowns OK " + data.Shutdowns.Count); }
                catch (Exception ex) { Logger.LogError("ShutdownCollector", ex); }

                Status("Disk health...");
                try { data.Disks = new DiskHealthCollector(scope, s).Collect(); Logger.Log("DiskHealth OK " + data.Disks.Count); }
                catch (Exception ex) { Logger.LogError("DiskHealthCollector", ex); }

                Status("Disk space...");
                try { data.DiskSpace = new DiskSpaceCollector(scope, isLocal, deep).Collect(); }
                catch (Exception ex) { Logger.LogError("DiskSpaceCollector", ex); }

                Status("Store apps...");
                try { data.StoreApps = new StoreAppsCollector(isLocal).Collect(); Logger.Log("StoreApps OK " + data.StoreApps.Count); }
                catch (Exception ex) { Logger.LogError("StoreAppsCollector", ex); }

                Status("Hardware errors...");
                try { data.HardwareErrors = new WheaCollector(isLocal ? null : s.TargetIp, isLocal, 90, isLocal ? null : scope).Collect(); Logger.Log("WHEA OK " + data.HardwareErrors.Count); }
                catch (Exception ex) { Logger.LogError("WheaCollector", ex); }

                try { data.MemoryTest = new MemoryDiagnosticCollector(isLocal ? null : s.TargetIp, isLocal, isLocal ? null : scope).Collect(); }
                catch (Exception ex) { Logger.LogError("MemoryDiagnosticCollector", ex); }

                try { data.Gpu = new GpuCollector(scope, isLocal ? null : s.TargetIp, isLocal, s.ReliabilityDays).Collect(); }
                catch (Exception ex) { Logger.LogError("GpuCollector", ex); }

                Status("Problem devices...");
                try { data.ProblemDevices = new ProblemDevicesCollector(scope).Collect(); Logger.Log("ProblemDevices OK " + data.ProblemDevices.Count); }
                catch (Exception ex) { Logger.LogError("ProblemDevicesCollector", ex); }

                string outPath = BuildOutputPath(data);
                try { crash.CopyDumpsToOutput(data.DumpFiles, outPath, 30); } catch { }   // 5 newest .dmp within 30 days

                Status("Power events...");
                try
                {
                    data.PowerSessions = new PowerEventsCollector(
                        isLocal ? null : s.TargetIp, isLocal, s.ReliabilityDays,
                        isLocal ? null : scope).Collect();
                    Logger.Log("PowerSessions OK " + data.PowerSessions.Count);
                }
                catch (Exception ex) { Logger.LogError("PowerEventsCollector", ex); }

                Status("Battery...");
                try
                {
                    data.Batteries = new BatteryCollector(scope, s).Collect();
                    Logger.Log("Battery OK " + data.Batteries.Count);
                }
                catch (Exception ex) { Logger.LogError("BatteryCollector", ex); }

                // powercfg has to run on the machine itself - local mode only
                if (isLocal)
                {
                    Status("Power configuration...");
                    try
                    {
                        bool hasBattery = data.Batteries != null && data.Batteries.Count > 0;
                        var pcc = new PowerConfigCollector(outPath, hasBattery);
                        data.PowerConfig = pcc.Collect();
                        data.SleepStudyPath = pcc.ReportPath;
                        Logger.Log("PowerConfig OK " + data.PowerConfig.Count);
                    }
                    catch (Exception ex) { Logger.LogError("PowerConfigCollector", ex); }

                    // Only worth running when the machine actually has a battery
                    if (data.Batteries != null && data.Batteries.Count > 0)
                    {
                        Status("Battery report...");
                        try
                        {
                            var brc = new BatteryReportCollector(outPath);
                            data.BatteryHistory = brc.Collect();
                            data.BatteryReportPath = brc.ReportPath;
                            Logger.Log("BatteryHistory OK " + data.BatteryHistory.Count);
                        }
                        catch (Exception ex) { Logger.LogError("BatteryReportCollector", ex); }
                    }
                }

                Status("Reliability...");
                try
                {
                    var rsc = BuildRelScope(s, scope);
                    data.ReliabilityRecords = new ReliabilityCollector(rsc, s.ReliabilityDays).Collect();
                    Logger.Log("Reliability OK " + data.ReliabilityRecords.Count);
                }
                catch (Exception ex) { Logger.LogError("Reliability", ex); }

                Status("Performance...");
                try
                {
                    var pfc = new PerformanceCollector(s, s.ReliabilityDays);
                    data.SystemPerf = pfc.Collect();
                    data.SlowStartItems = pfc.SlowStart;
                    data.SlowShutdownItems = pfc.SlowShutdown;
                    Logger.Log("Performance OK " + data.SystemPerf.Count);
                }
                catch (Exception ex) { Logger.LogError("PerformanceCollector", ex); }

                if (isLocal)
                {
                    Status("Profile analysis...");
                    try
                    {
                        data.ProfileDiag = new ProfileDiagCollector(s).Collect();
                        Logger.Log("ProfileDiag OK");
                    }
                    catch (Exception ex) { Logger.LogError("ProfileDiagCollector", ex); }
                }

                Status("Security...");
                try
                {
                    data.Security = new SecurityCollector(s).Collect();
                    Logger.Log("Security OK " + data.Security.Count);
                }
                catch (Exception ex) { Logger.LogError("SecurityCollector", ex); }

                Status("Recent changes...");
                try
                {
                    data.RecentChanges = new RecentChangesCollector(s, s.ReliabilityDays).Collect(data);
                    Logger.Log("RecentChanges OK " + data.RecentChanges.Count);
                }
                catch (Exception ex) { Logger.LogError("RecentChangesCollector", ex); }

                // Deep scan (local): the 30s all-core CPU load + latency benchmarks that the
                // Performance test button runs on demand. Show the blue progress bar for the
                // silent CPU-test stretch so the machine never looks hung.
                if (deep && s.Mode == CollectionMode.Local)
                {
                    Status("Performance test — CPU load (30s)...");
                    try { Invoke(new Action(StartPerfProgress)); } catch { }
                    try { data.LatencyTest = new LatencyBenchmark().Run(); }
                    catch (Exception ex) { Logger.LogError("LatencyBenchmark", ex); }
                    try { Invoke(new Action(StopPerfProgress)); } catch { }
                }

                try { ComputeSlownessVerdict(data); } catch (Exception ex) { Logger.LogError("Verdict", ex); }

                Status("Saving...");
                SaveRawData(data, outPath);
                Logger.Log("Done. Log: " + Logger.GetLogPath());
            }
            finally
            {
                if (s.Mode == CollectionMode.Network)
                    try { SmbHelper.Disconnect(s.TargetIp); } catch { }
            }
            return data;
        }

        private System.Management.ManagementScope BuildRelScope(
            AppSettings s, System.Management.ManagementScope existing)
        {
            if (s.Mode == CollectionMode.Local)
            {
                var r = new System.Management.ManagementScope(@"\\.\root\cimv2");
                r.Connect(); return r;
            }
            var opts = new System.Management.ConnectionOptions
            {
                Username = s.Username, Password = s.Password,
                Impersonation  = System.Management.ImpersonationLevel.Impersonate,
                Authentication = System.Management.AuthenticationLevel.PacketPrivacy
            };
            var ms = new System.Management.ManagementScope(
                @"\\" + s.TargetIp + @"\root\cimv2", opts);
            ms.Connect(); return ms;
        }

        private string BuildOutputPath(CollectedData d)
        {
            string comp = (d.SystemInfo != null && d.SystemInfo.ComputerName != null)
                ? d.SystemInfo.ComputerName : (_settings.TargetIp ?? "local");
            string ts = d.CollectedAt.ToString("yyyy-MM-dd_HH-mm");
            string path = Path.Combine(_settings.OutputFolder, comp, ts);
            Directory.CreateDirectory(path);
            if (_lblFolderPath != null)
                Invoke(new Action(() => _lblFolderPath.Text = path));
            return path;
        }

        private void SaveRawData(CollectedData d, string outPath)
        {
            try
            {
                File.WriteAllText(Path.Combine(outPath, "collection_info.txt"),
                    "Collected: " + d.CollectedAt + "\r\n" +
                    "Computer: "  + (d.SystemInfo != null ? d.SystemInfo.ComputerName : "") + "\r\n" +
                    "Updates: "   + d.Updates.Count + "\r\n" +
                    "Programs: "  + d.Programs.Count + "\r\n" +
                    "Crashes: "   + d.CrashEvents.Count + "\r\n");
            }
            catch { }
        }

        // ── Populate all panels ───────────────────────────────────────────────
        private void PopulateAllPanels()
        {
            if (InvokeRequired) { Invoke(new Action(PopulateAllPanels)); return; }
            PopulateSystem();
            PopulateNetwork();
            PopulateUpdates();
            PopulatePrograms();
            PopulateDrivers();
            PopulateStartup();
            PopulateTasks();
            PopulateServices();
            PopulateProcesses();
            PopulateCrash();
            PopulateReliability();
            PopulateDiskHealth();
            PopulateDiskSpace();
            PopulateBsod();
            PopulateShutdowns();
            PopulateStore();
            PopulateWhea();
            PopulateDevices();
            PopulatePower();
            PopulateBattery();
            PopulatePerformance();
            PopulateSecurity();
            PopulateRecentChanges();
            PopulateOverview();
            ShowPanel(_currentNav);
        }

        // ── Sistema panel ─────────────────────────────────────────────────────
        private void PopulateSystem()
        {
            var panel = _panels[0];
            panel.Controls.Clear();
            if (_sysResizeHandler != null) { panel.Resize -= _sysResizeHandler; _sysResizeHandler = null; }

            var si = _data != null ? _data.SystemInfo : null;
            if (si == null) return;

            int y = 24;
            PanelTitle(panel, Localization.T("nav.sistema"), ref y);

            bool diskLow = IsDiskLow(si.DiskCFreePercent);
            bool longUp  = IsUptimeLong(si.Uptime);

            string diskVal = (si.DiskCFree ?? "") + " free / " + (si.DiskCTotal ?? "") +
                             (string.IsNullOrEmpty(si.DiskCFreePercent) ? "" : " (" + si.DiskCFreePercent + " free)");

            string ramVal = si.RAM ?? "";
            if (!string.IsNullOrEmpty(si.RAMFree))
                ramVal += " (" + si.RAMFree + " free)";

            var pairs = new string[,]
            {
                { "OS",                          si.OS ?? "",              "" },
                { "Build",                       si.OSBuild ?? "",         "" },
                { Localization.T("si.model"),    ((si.Manufacturer ?? "") + " " + (si.Model ?? "")).Trim(), "" },
                { "CPU",                         si.CPU ?? "",             "" },
                { "RAM",                         ramVal,                   "" },
                { "Disk C:",                     diskVal,                  diskLow ? "red" : "" },
                { "Uptime",                      si.Uptime ?? "",          longUp ? "orange" : "" },
                { Localization.T("si.lastboot"), si.LastBoot ?? "",        "" }
            };

            const int cellH  = 82;   // card height + bottom gap
            const int margin = 16;
            int rowCount = pairs.GetLength(0) / 2;

            // TableLayoutPanel fills panel width dynamically; resize handler keeps it in sync
            int tblW = Math.Max(300, panel.ClientSize.Width - margin * 2);

            var tbl = new TableLayoutPanel
            {
                Location    = new Point(margin, y),
                Width       = tblW,
                Height      = rowCount * cellH,
                ColumnCount = 2,
                RowCount    = rowCount,
                CellBorderStyle = TableLayoutPanelCellBorderStyle.None,
                BackColor   = ContentBg
            };
            tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            tbl.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            for (int r = 0; r < rowCount; r++)
                tbl.RowStyles.Add(new RowStyle(SizeType.Absolute, cellH));

            for (int i = 0; i < pairs.GetLength(0); i++)
            {
                string lbl  = pairs[i, 0];
                string val  = pairs[i, 1];
                string flag = pairs[i, 2];
                Color vc = flag == "red"    ? AlertRedFg
                         : flag == "orange" ? AlertYelFg
                         : TextPrimary;

                bool leftCol = (i % 2 == 0);
                var card = new InfoCard
                {
                    Dock      = DockStyle.Fill,
                    Margin    = new Padding(0, 0, leftCol ? 4 : 0, 8),
                    BackColor = CardBg
                };
                card.Controls.Add(new Label
                {
                    AutoSize  = true, Location  = new Point(12, 10),
                    ForeColor = TextSecond, Font = new Font("Segoe UI", 8.5f), Text = lbl
                });
                card.Controls.Add(new Label
                {
                    AutoSize  = true, Location  = new Point(12, 30),
                    ForeColor = vc, Font = new Font("Segoe UI", 13f, FontStyle.Bold), Text = val
                });
                tbl.Controls.Add(card, i % 2, i / 2);
            }
            panel.Controls.Add(tbl);
            y += tbl.Height + 8;

            // Alert banners
            var alertList = new List<Panel>();
            if (diskLow)
            {
                string msg = "Disk C: only " + (si.DiskCFreePercent ?? "?") +
                             " free — a common cause of instability";
                var a = MakeAlert(AlertRedBg, AlertRedFg, AlertRedBdr, "⚠  " + msg, y, tblW);
                panel.Controls.Add(a);
                alertList.Add(a);
                y += 42;
            }
            if (longUp)
            {
                string days = GetUptimeDays(si.Uptime);
                string msg  = "Computer has not been rebooted for " + days + " days";
                var a = MakeAlert(AlertYelBg, AlertYelFg, AlertYelBdr, "⚠  " + msg, y, tblW);
                panel.Controls.Add(a);
                alertList.Add(a);
            }

            // Keep table and alerts at correct width when panel is resized
            _sysResizeHandler = delegate(object s, EventArgs e)
            {
                var pnl = (Panel)s;
                if (tbl.IsDisposed) return;
                int w = Math.Max(300, pnl.ClientSize.Width - margin * 2);
                tbl.Width = w;
                foreach (var ap in alertList)
                    if (!ap.IsDisposed) { ap.Width = w; ap.Invalidate(); }
            };
            panel.Resize += _sysResizeHandler;
        }

        private Panel MakeAlert(Color bg, Color fg, Color bdr, string text, int y, int initialW = 0)
        {
            int w = initialW > 0 ? initialW : 680;
            var p = new Panel
            {
                Location = new Point(16, y), Size = new Size(w, 36),
                BackColor = bg
            };
            p.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var pen = new Pen(bdr))
                {
                    e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
                    using (var br = new SolidBrush(bdr))
                        e.Graphics.FillRectangle(br, 0, 0, 4, p.Height);
                }
            };
            var lbl = new Label
            {
                AutoSize = false, Dock = DockStyle.Fill,
                ForeColor = fg, Font = new Font("Segoe UI", 9f),
                Text = text, TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(10, 0, 0, 0)
            };
            p.Controls.Add(lbl);
            return p;
        }

        // ── Other panels ──────────────────────────────────────────────────────
        private void PopulateNetwork()
        {
            var panel = _panels[1];
            panel.Controls.Clear();
            if (_data == null || _data.NetworkAdapters == null) return;

            int y = 24;
            PanelTitle(panel, Localization.T("nav.tinklas"), ref y);

            foreach (var a in _data.NetworkAdapters)
            {
                var pairs = new KeyValuePair<string,string>[]
                {
                    KV(Localization.T("net.status"),  a.Status),
                    KV(Localization.T("net.speed"),   a.LinkSpeed),
                    KV("IP / Subnet",                 a.IpAddress + " / " + a.SubnetMask),
                    KV(Localization.T("net.gateway"), a.Gateway),
                    KV("DNS",                         a.DnsPrimary + "  " + a.DnsSecondary),
                    KV("MAC",                         a.MacAddress)
                };
                y = AddInfoBlock(panel, a.Name, pairs, y);
            }
        }

        private void PopulateUpdates()
        {
            if (_data == null || _data.Updates == null) return;
            var cols = new string[] {
                Localization.T("upd.status"), Localization.T("upd.date"), "KB", Localization.T("upd.desc") };
            var rows = new List<string[]>();
            foreach (var u in _data.Updates)
            {
                bool failed = u.Status != null && (u.Status.StartsWith("Failed") || u.Status.StartsWith("Aborted"));
                rows.Add(new string[] {
                    (failed ? "[!] " : "") + (u.Status ?? ""),
                    u.Date, u.HotFixId, u.Description });
            }
            GridPanel(_panels[2], Localization.T("nav.updates"), cols, rows, new int[] { 110, 90, 90, 0 });
        }

        private void PopulatePrograms()
        {
            if (_data == null || _data.Programs == null) return;
            var cols = new string[] { Localization.T("prog.name"), Localization.T("prog.ver"), Localization.T("prog.date"), Localization.T("prog.note") };
            var rows = new List<string[]>();
            foreach (var p in _data.Programs)
                rows.Add(new string[] {
                    (p.IsSuspicious ? "[!] " : "") + p.Name,
                    p.Version, p.InstallDate,
                    p.IsSuspicious ? "SUSPICIOUS" : "" });
            GridPanel(_panels[3], Localization.T("nav.programos"), cols, rows, new int[] { 280, 100, 90, 0 });
        }

        private void PopulateDrivers()
        {
            if (_data == null || _data.Drivers == null) return;
            var cols = new string[] { Localization.T("drv.device"), Localization.T("drv.ver"), Localization.T("drv.date"), Localization.T("drv.status") };
            var rows = new List<string[]>();
            foreach (var d in _data.Drivers)
                rows.Add(new string[] {
                    (d.IsOld ? "[!] " : "") + d.DeviceName,
                    d.DriverVersion, d.DriverDate, d.IsOld ? "OLD" : "OK" });
            GridPanel(_panels[4], Localization.T("nav.tvark"), cols, rows, new int[] { 280, 120, 90, 0 });
        }

        private void PopulateStartup()
        {
            if (_data == null || _data.StartupItems == null) return;
            var cols = new string[] { Localization.T("sta.name"), Localization.T("sta.status"),
                Localization.T("sta.cmd"), Localization.T("sta.loc"), Localization.T("sta.user") };
            var rows = new List<string[]>();
            foreach (var s in _data.StartupItems)
                rows.Add(new string[] {
                    (s.IsSuspicious ? "[!] " : "") + s.Name,
                    s.Status, s.Command, s.Location, s.User });
            GridPanel(_panels[5], Localization.T("nav.startup"), cols, rows, new int[] { 160, 70, 280, 130, 0 });
        }

        private void PopulateTasks()
        {
            if (_data == null || _data.ScheduledTasks == null) return;
            var cols = new string[] {
                Localization.T("tsk.name"), Localization.T("tsk.status"),
                Localization.T("tsk.last"), Localization.T("tsk.next"),
                Localization.T("tsk.result"), Localization.T("tsk.created") };
            var rows = new List<string[]>();
            foreach (var t in _data.ScheduledTasks)
            {
                string prefix = t.LastResultFailed ? "[!] " : (t.IsRecent ? "[NEW] " : "");
                rows.Add(new string[] {
                    prefix + t.TaskName,
                    t.Status, t.LastRunTime, t.NextRunTime, t.LastResult, t.CreatedDate });
            }
            GridPanel(_panels[6], Localization.T("nav.tasks"), cols, rows,
                new int[] { 0, 75, 120, 120, 170, 120 });
        }

        private void PopulateServices()
        {
            if (_data == null || _data.Services == null) return;
            var cols = new string[] { Localization.T("svc.name"), Localization.T("svc.sname"), Localization.T("svc.status"), Localization.T("svc.start") };
            var rows = new List<string[]>();
            foreach (var s in _data.Services)
                rows.Add(new string[] {
                    (s.IsProblematic ? "[!] " : "") + s.DisplayName,
                    s.ServiceName, s.Status, s.StartType });
            GridPanel(_panels[7], Localization.T("nav.services"), cols, rows, new int[] { 250, 140, 80, 0 });
        }

        private void PopulateProcesses()
        {
            if (_data == null || _data.Processes == null) return;
            var cols = new string[] { Localization.T("prc.name"), Localization.T("prc.ram"), "PID" };
            var rows = new List<string[]>();
            foreach (var p in _data.Processes)
                rows.Add(new string[] {
                    (p.IsHighCpu ? "[!] " : "") + p.Name,
                    p.RamMb, p.Pid.ToString() });
            GridPanel(_panels[8], Localization.T("nav.processes"), cols, rows, new int[] { 280, 100, 0 });
        }

        private void PopulateCrash()
        {
            var panel = _panels[9];
            panel.Controls.Clear();
            if (_data == null || _data.CrashEvents == null) return;

            var cols = new string[] { Localization.T("crs.dt"), "×", Localization.T("crs.desc"), Localization.T("crs.type"), Localization.T("crs.id") };
            var rows = new List<string[]>();
            foreach (var c in _data.CrashEvents)
                rows.Add(new string[] { c.DateTime, c.Count > 1 ? "×" + c.Count : "", c.Description, c.Type, c.EventId });
            GridPanel(panel, Localization.T("nav.crash"), cols, rows, new int[] { 130, 44, 380, 80, 0 });

            if (_data.DumpFiles != null && _data.DumpFiles.Count > 0)
            {
                var lbl = new Label
                {
                    AutoSize = true, ForeColor = TextSecond,
                    Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                    Text = Localization.T("crs.dumps") + " (" + _data.DumpFiles.Count + ")"
                };
                // position below grid — approximate
                lbl.Location = new Point(20, panel.Height - 120);
                panel.Controls.Add(lbl);
            }
        }

        private void PopulateReliability()
        {
            if (_data == null || _data.ReliabilityRecords == null) return;
            var cols = new string[] { Localization.T("rel.date"), "×", Localization.T("rel.source"), Localization.T("rel.desc"), Localization.T("rel.type") };
            var rows = new List<string[]>();
            foreach (var r in _data.ReliabilityRecords)
                rows.Add(new string[] { r.Date, r.Count > 1 ? "×" + r.Count : "", r.SourceName, r.Description, r.EventType });
            GridPanel(_panels[10], Localization.T("nav.reliability"), cols, rows, new int[] { 100, 44, 150, 380, 0 });
        }

        private void PopulateDiskHealth()
        {
            if (_data == null || _data.Disks == null) return;
            var cols = new string[] {
                Localization.T("dsk.model"), Localization.T("dsk.type"),
                Localization.T("dsk.size"), Localization.T("dsk.health"),
                Localization.T("dsk.wear"), Localization.T("dsk.temp"),
                Localization.T("dsk.smart") };
            var rows = new List<string[]>();
            foreach (var dk in _data.Disks)
            {
                string type = dk.MediaType;
                if (!string.IsNullOrEmpty(dk.BusType) && dk.BusType != "n/a")
                    type = (string.IsNullOrEmpty(type) || type == "n/a" ? "" : dk.MediaType + " · ") + dk.BusType;
                rows.Add(new string[] {
                    (dk.HasWarning ? "[!] " : "") + dk.Model,
                    type, dk.Size, dk.HealthStatus, dk.Wear, dk.Temperature, dk.SmartStatus });
            }
            GridPanel(_panels[11], Localization.T("nav.diskhealth"), cols, rows,
                new int[] { 240, 110, 80, 90, 90, 70, 0 });
        }

        // ── Disk space forensics (nav 23) ─────────────────────────────────────
        private void PopulateDiskSpace()
        {
            var panel = _panels[23];
            panel.Controls.Clear();
            if (_data == null) return;

            int y = 24;
            PanelTitle(panel, Localization.T("nav.diskspace"), ref y);

            var ds = _data.DiskSpace;
            if (ds == null)
            {
                panel.Controls.Add(new Label
                {
                    AutoSize = true, Location = new Point(20, y),
                    ForeColor = TextSecond, Font = new Font("Segoe UI", 9.5f),
                    Text = "No disk-space data — run Collect Data."
                });
                return;
            }

            // Per-volume usage bars
            if (ds.Volumes != null)
                foreach (var v in ds.Volumes)
                {
                    panel.Controls.Add(new Label
                    {
                        AutoSize = true, Location = new Point(20, y),
                        ForeColor = TextPrimary, Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                        Text = v.Drive + (string.IsNullOrEmpty(v.Label) ? "" : "  " + v.Label) +
                               "   " + v.Free + " free of " + v.Total + "  (" + v.UsedPercent + "% used)"
                    });
                    y += 24;

                    int barW = Math.Max(200, panel.Width - 60);
                    var track = new Panel
                    {
                        Location = new Point(24, y), Size = new Size(barW, 12),
                        BackColor = Color.FromArgb(226, 230, 238),
                        Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
                    };
                    var fill = new Panel
                    {
                        Location = new Point(0, 0), Size = new Size(barW * v.UsedPercent / 100, 12),
                        BackColor = v.Low ? AlertRedFg : AccentBlue
                    };
                    track.Controls.Add(fill);
                    panel.Controls.Add(track);
                    y += 24;
                }

            y += 8;
            panel.Controls.Add(new Label
            {
                AutoSize = true, Location = new Point(20, y),
                ForeColor = AccentBlue, Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                Text = "Largest reclaimable space consumers"
            });
            y += 28;

            // WinSxS first (largest, from DISM) - UI shows the rich text with the reclaim command.
            if (ds.WinSxsAnalyzed)
            {
                panel.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(260, 20), Location = new Point(28, y),
                    ForeColor = TextPrimary, Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                    AutoEllipsis = true, Text = "Component store (WinSxS)"
                });
                panel.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(120, 20), Location = new Point(292, y),
                    ForeColor = AlertYelFg, Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                    Text = ds.WinSxsSize
                });
                y += 20;
                panel.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(panel.Width - 56, 16), Location = new Point(28, y),
                    ForeColor = TextSecond, Font = new Font("Segoe UI", 7.5f),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true,
                    Text = "↳ " + ds.WinSxsPath
                });
                y += 18;
                panel.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(panel.Width - 56, 32), Location = new Point(28, y),
                    ForeColor = TextSecond, Font = new Font("Segoe UI", 8f),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                    Text = ds.WinSxsUiText
                });
                y += 38;
            }

            if (ds.Consumers == null || ds.Consumers.Count == 0)
            {
                panel.Controls.Add(new Label
                {
                    AutoSize = true, Location = new Point(28, y),
                    ForeColor = AccentGreen, Font = new Font("Segoe UI", 9.5f),
                    Text = "✓  No notable reclaimable caches found."
                });
                y += 26;
            }
            else
            {
                foreach (var c in ds.Consumers)
                {
                    panel.Controls.Add(new Label
                    {
                        AutoSize = false, Size = new Size(260, 20), Location = new Point(28, y),
                        ForeColor = TextPrimary, Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                        AutoEllipsis = true, Text = c.Name
                    });
                    panel.Controls.Add(new Label
                    {
                        AutoSize = false, Size = new Size(120, 20), Location = new Point(292, y),
                        ForeColor = c.Level == "warn" ? AlertYelFg : TextPrimary,
                        Font = new Font("Segoe UI", 9f, FontStyle.Bold), Text = c.Size
                    });
                    y += 20;
                    panel.Controls.Add(new Label
                    {
                        AutoSize = false, Size = new Size(panel.Width - 440, 18), Location = new Point(416, y - 20),
                        ForeColor = TextSecond, Font = new Font("Segoe UI", 8f),
                        Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true,
                        Text = c.Hint
                    });
                    panel.Controls.Add(new Label
                    {
                        AutoSize = false, Size = new Size(panel.Width - 56, 16), Location = new Point(28, y),
                        ForeColor = TextSecond, Font = new Font("Segoe UI", 7.5f),
                        Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true,
                        Text = "↳ " + c.Path
                    });
                    y += 20;
                }
            }

            if (ds.Profiles != null && ds.Profiles.Count > 0)
            {
                y += 12;
                panel.Controls.Add(new Label
                {
                    AutoSize = true, Location = new Point(20, y),
                    ForeColor = AccentBlue, Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                    Text = "User profiles (largest first)"
                });
                y += 28;
                foreach (var p in ds.Profiles)
                {
                    panel.Controls.Add(new Label
                    {
                        AutoSize = false, Size = new Size(260, 20), Location = new Point(28, y),
                        ForeColor = TextPrimary, Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                        AutoEllipsis = true, Text = p.Name
                    });
                    panel.Controls.Add(new Label
                    {
                        AutoSize = false, Size = new Size(120, 20), Location = new Point(292, y),
                        ForeColor = p.Level == "warn" ? AlertYelFg : TextPrimary,
                        Font = new Font("Segoe UI", 9f, FontStyle.Bold), Text = p.Size
                    });
                    panel.Controls.Add(new Label
                    {
                        AutoSize = false, Size = new Size(panel.Width - 56, 16), Location = new Point(28, y + 20),
                        ForeColor = TextSecond, Font = new Font("Segoe UI", 7.5f),
                        Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true,
                        Text = "↳ " + p.Path
                    });
                    y += 40;
                }
            }

            // When WinSxS was analyzed it is shown as a row above; only show the note for the
            // skip cases (not measured / requires admin / failed).
            if (!ds.WinSxsAnalyzed && !string.IsNullOrEmpty(ds.ComponentStoreNote))
            {
                y += 10;
                panel.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(panel.Width - 48, 40), Location = new Point(24, y),
                    ForeColor = TextSecond, Font = new Font("Segoe UI", 8f),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                    Text = "Note: " + ds.ComponentStoreNote
                });
                y += 44;
            }
        }

        private void PopulateBsod()
        {
            var panel = _panels[12];
            panel.Controls.Clear();
            if (_data == null) return;

            if (_data.Minidumps == null || _data.Minidumps.Count == 0)
            {
                int y0 = 24;
                PanelTitle(panel, Localization.T("nav.bsod"), ref y0);
                panel.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(560, 24), Location = new Point(20, y0),
                    ForeColor = AccentGreen, Font = new Font("Segoe UI", 9.5f),
                    Text = "✓  " + Localization.T("bsod.none")
                });
                return;
            }

            var cols = new string[] {
                Localization.T("bsod.time"), Localization.T("bsod.code"),
                Localization.T("bsod.name"), Localization.T("bsod.cause"), Localization.T("bsod.file") };
            var rows = new List<string[]>();
            foreach (var m in _data.Minidumps)
                rows.Add(new string[] {
                    "[!] " + m.CrashTime, m.BugCheckCode, m.BugCheckName, m.ProbableCause, m.FileName });
            GridPanel(panel, Localization.T("nav.bsod"), cols, rows, new int[] { 130, 95, 250, 0, 150 });
        }

        private void PopulateShutdowns()
        {
            if (_data == null || _data.Shutdowns == null) return;
            var cols = new string[] {
                Localization.T("shd.time"), Localization.T("shd.id"),
                Localization.T("shd.type"), Localization.T("shd.desc") };
            var rows = new List<string[]>();
            foreach (var sh in _data.Shutdowns)
                rows.Add(new string[] {
                    (sh.IsBad ? "[!] " : "") + sh.DateTime, sh.EventId, sh.Type, sh.Description });
            GridPanel(_panels[13], Localization.T("nav.shutdowns"), cols, rows, new int[] { 130, 60, 180, 0 });
        }

        private void PopulateStore()
        {
            if (_data == null || _data.StoreApps == null) return;

            // Store apps need PowerShell on the box, so network mode collects nothing -
            // say so instead of showing a bare "Store Apps (0)".
            if (_mode != CollectionMode.Local && _data.StoreApps.Count == 0)
            {
                var panel = _panels[14];
                panel.Controls.Clear();
                int y = 24;
                PanelTitle(panel, Localization.T("nav.store"), ref y);
                panel.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(720, 40), Location = new Point(20, y + 2),
                    ForeColor = TextSecond, Font = new Font("Segoe UI", 9.5f),
                    Text = "ⓘ  " + Localization.T("st.local_only")
                });
                return;
            }

            var cols = new string[] {
                Localization.T("st.name"), Localization.T("st.ver"),
                Localization.T("st.pub"), Localization.T("st.status"), Localization.T("st.last") };
            var rows = new List<string[]>();
            foreach (var sa in _data.StoreApps)
                rows.Add(new string[] {
                    (sa.HasFailure ? "[!] " : "") + sa.Name,
                    sa.Version, sa.Publisher, sa.UpdateStatus, sa.LastUpdate });
            GridPanel(_panels[14], Localization.T("nav.store"), cols, rows, new int[] { 0, 110, 160, 100, 90 });
        }

        private void PopulateWhea()
        {
            var panel = _panels[15];
            panel.Controls.Clear();
            if (_data == null) return;

            int y = 24;
            PanelTitle(panel, Localization.T("nav.whea"), ref y);

            // Windows Memory Diagnostic (RAM test) result - a hardware-health signal.
            MemTestBlock(panel, ref y);

            // Graphics (GPU) health - inventory + error-event counts.
            GpuBlock(panel, ref y);

            bool noWhea = _data.HardwareErrors == null || _data.HardwareErrors.Count == 0;
            panel.Controls.Add(new Label
            {
                AutoSize = true, Location = new Point(20, y),
                ForeColor = AccentBlue, Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                Text = "WHEA hardware errors" + (noWhea ? "" : " (" + _data.HardwareErrors.Count + ")")
            });
            y += 26;

            if (noWhea)
            {
                panel.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(620, 24), Location = new Point(28, y),
                    ForeColor = AccentGreen, Font = new Font("Segoe UI", 9.5f),
                    Text = "✓  " + Localization.T("whea.none")
                });
                return;
            }

            var cols = new string[] {
                Localization.T("whea.time"), Localization.T("whea.sev"),
                Localization.T("whea.comp"), Localization.T("whea.desc") };
            var rows = new List<string[]>();
            foreach (var he in _data.HardwareErrors)
                rows.Add(new string[] {
                    (he.IsFatal ? "[!] " : "") + he.DateTime,
                    he.Severity, he.Component, he.Description });
            AddGrid(panel, cols, rows, new int[] { 130, 130, 140, 0 }, y);
        }

        // Windows Memory Diagnostic block for the Hardware Errors panel.
        private void MemTestBlock(Panel panel, ref int y)
        {
            var md = _data.MemoryTest;
            panel.Controls.Add(new Label
            {
                AutoSize = true, Location = new Point(20, y),
                ForeColor = AccentBlue, Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                Text = "Windows Memory Diagnostic (RAM test)"
            });
            y += 26;

            string line; Color clr;
            if (md == null || !md.WasRun)
            {
                line = "Never run on this PC — start it with mdsched.exe to test the RAM.";
                clr = TextSecond;
            }
            else if (md.HasErrors)
            {
                line = "[!] " + md.Result + " — " + md.LastRun;
                clr = AlertRedFg;
            }
            else
            {
                line = "✓  " + md.Result + " — last run " + md.LastRun;
                clr = AccentGreen;
            }
            panel.Controls.Add(new Label
            {
                AutoSize = false, Size = new Size(panel.Width - 56, 20), Location = new Point(28, y),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true,
                ForeColor = clr, Font = new Font("Segoe UI", 9.5f), Text = line
            });
            y += 22;

            if (md != null && md.WasRun && !string.IsNullOrEmpty(md.Source))
            {
                panel.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(panel.Width - 56, 16), Location = new Point(28, y),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true,
                    ForeColor = TextSecond, Font = new Font("Segoe UI", 7.5f), Text = "↳ " + md.Source
                });
                y += 16;
            }
            y += 12;
        }

        // Graphics (GPU) block for the Hardware Errors panel: inventory + error counts.
        private void GpuBlock(Panel panel, ref int y)
        {
            var g = _data.Gpu;
            if (g == null) return;

            panel.Controls.Add(new Label
            {
                AutoSize = true, Location = new Point(20, y),
                ForeColor = AccentBlue, Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                Text = "Graphics (GPU)"
            });
            y += 26;

            if (g.Adapters != null)
                foreach (var a in g.Adapters)
                {
                    string drv = "";
                    if (!string.IsNullOrEmpty(a.DriverVersion)) drv = "driver " + a.DriverVersion;
                    if (!string.IsNullOrEmpty(a.DriverDate)) drv += (drv.Length > 0 ? " (" + a.DriverDate + ")" : a.DriverDate);
                    panel.Controls.Add(new Label
                    {
                        AutoSize = false, Size = new Size(panel.Width - 56, 18), Location = new Point(28, y),
                        Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true,
                        ForeColor = TextPrimary, Font = new Font("Segoe UI", 9f),
                        Text = a.Name + (drv.Length > 0 ? "  —  " + drv : "")
                    });
                    y += 20;
                }

            GpuStat(panel, "Display driver resets (TDR, Display 4101)", g.TdrCount, g.Days, ref y);
            GpuStat(panel, "GPU driver crashes (vendor driver providers)", g.DriverCrashes, g.Days, ref y);
            GpuStat(panel, "Video hardware errors (LiveKernelEvent 141)", g.VideoHwErrors, g.Days, ref y);
            y += 12;
        }

        private void GpuStat(Panel panel, string label, int count, int days, ref int y)
        {
            bool bad = count > 0;
            panel.Controls.Add(new Label
            {
                AutoSize = false, Size = new Size(panel.Width - 56, 18), Location = new Point(28, y),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true,
                ForeColor = bad ? AlertYelFg : TextSecond, Font = new Font("Segoe UI", 9f),
                Text = (bad ? "[!] " : "✓  ") + label + ": " + count + " in last " + days + " days"
            });
            y += 20;
        }

        private void PopulateDevices()
        {
            var panel = _panels[16];
            panel.Controls.Clear();
            if (_data == null) return;

            if (_data.ProblemDevices == null || _data.ProblemDevices.Count == 0)
            {
                int y0 = 24;
                PanelTitle(panel, Localization.T("nav.devices"), ref y0);
                panel.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(620, 24), Location = new Point(20, y0),
                    ForeColor = AccentGreen, Font = new Font("Segoe UI", 9.5f),
                    Text = "✓  " + Localization.T("dev.none")
                });
                return;
            }

            var cols = new string[] {
                Localization.T("dev.name"), Localization.T("dev.code"),
                Localization.T("dev.desc"), Localization.T("dev.instance") };
            var rows = new List<string[]>();
            foreach (var d in _data.ProblemDevices)
                rows.Add(new string[] {
                    "[!] " + d.Name, d.ProblemCode, d.Description, d.InstanceId });
            GridPanel(panel, Localization.T("nav.devices"), cols, rows, new int[] { 220, 200, 0, 200 });
        }

        // ── Power / Sleep panel ───────────────────────────────────────────────
        // Sessions table works in both modes; the powercfg block is local-only.
        private void PopulatePower()
        {
            var panel = _panels[17];
            panel.Controls.Clear();
            if (_data == null) return;

            int y = 24;
            int count = _data.PowerSessions != null ? _data.PowerSessions.Count : 0;
            PanelTitle(panel, Localization.T("nav.power") + " (" + count + ")", ref y);

            // ── Power configuration block ──
            if (_mode == CollectionMode.Local)
            {
                if (_data.PowerConfig != null && _data.PowerConfig.Count > 0)
                {
                    var kv = new List<KeyValuePair<string, string>>();
                    foreach (var ps in _data.PowerConfig)
                        kv.Add(new KeyValuePair<string, string>(
                            (ps.IsWarning ? "[!] " : "") + ps.Name, ps.Value));
                    y = AddInfoBlock(panel, Localization.T("pw.config"), kv.ToArray(), y);
                }
            }
            else
            {
                panel.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(720, 22), Location = new Point(20, y),
                    ForeColor = TextSecond, Font = new Font("Segoe UI", 8.5f),
                    Text = "ⓘ  " + Localization.T("pw.local_only")
                });
                y += 30;
            }

            // ── Sessions table ──
            if (count == 0)
            {
                panel.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(620, 24), Location = new Point(20, y + 6),
                    ForeColor = TextSecond, Font = new Font("Segoe UI", 9.5f),
                    Text = Localization.T("pw.none")
                });
                return;
            }

            var lbl = new Label
            {
                AutoSize = true, Location = new Point(20, y + 4),
                ForeColor = AccentBlue, Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                Text = Localization.T("pw.sessions")
            };
            panel.Controls.Add(lbl);
            y += 30;

            var cols = new string[] {
                Localization.T("pw.sleep"), Localization.T("pw.state"),
                Localization.T("pw.trigger"), Localization.T("pw.wake"),
                Localization.T("pw.dur"), Localization.T("pw.source"),
                Localization.T("pw.result") };

            var rows = new List<string[]>();
            foreach (var ps in _data.PowerSessions)
                rows.Add(new string[] {
                    (ps.IsBad ? "[!] " : "") + ps.SleepTime,
                    ps.SleepState, ps.SleepTrigger, ps.WakeTime,
                    ps.Duration, ps.WakeSource, ps.ResumeResult });

            // Trigger + Wake source are the long, variable-length columns - make them Fill (0)
            // so the table always fits the panel width and their text wraps instead of forcing
            // a horizontal scroll that cut off the later columns.
            AddGrid(panel, cols, rows, new int[] { 115, 105, 0, 115, 60, 0, 95 }, y);
        }

        // ── Battery panel ─────────────────────────────────────────────────────
        // Health works in both modes; capacity history is powercfg (local only).
        private void PopulateBattery()
        {
            var panel = _panels[18];
            panel.Controls.Clear();
            if (_data == null) return;

            int y = 24;
            PanelTitle(panel, Localization.T("nav.battery"), ref y);

            if (_data.Batteries == null || _data.Batteries.Count == 0)
            {
                panel.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(620, 24), Location = new Point(20, y),
                    ForeColor = TextSecond, Font = new Font("Segoe UI", 9.5f),
                    Text = Localization.T("bt.none")
                });
                return;
            }

            foreach (var bt in _data.Batteries)
            {
                var kv = new List<KeyValuePair<string, string>>();
                kv.Add(new KeyValuePair<string, string>("Health", bt.HealthPercent));
                kv.Add(new KeyValuePair<string, string>("Design capacity", bt.DesignCapacity));
                kv.Add(new KeyValuePair<string, string>("Full charge capacity", bt.FullChargeCapacity));
                kv.Add(new KeyValuePair<string, string>("Cycle count", bt.CycleCount));
                kv.Add(new KeyValuePair<string, string>("Current charge", bt.ChargeRemaining));
                kv.Add(new KeyValuePair<string, string>("Status", bt.Status));
                kv.Add(new KeyValuePair<string, string>("Estimated runtime", bt.EstimatedRuntime));
                kv.Add(new KeyValuePair<string, string>("Voltage", bt.Voltage));
                kv.Add(new KeyValuePair<string, string>("Chemistry", bt.Chemistry));
                kv.Add(new KeyValuePair<string, string>("Manufacturer", bt.Manufacturer));
                kv.Add(new KeyValuePair<string, string>("Serial number", bt.SerialNumber));

                string head = bt.Name;
                if (bt.IsCritical)     head += "   [!] worn out - replacement recommended";
                else if (bt.HasWarning) head += "   [!] noticeably worn";

                y = AddInfoBlock(panel, head, kv.ToArray(), y);
            }

            // ── Capacity history ──
            if (_mode != CollectionMode.Local)
            {
                panel.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(720, 22), Location = new Point(20, y + 4),
                    ForeColor = TextSecond, Font = new Font("Segoe UI", 8.5f),
                    Text = "ⓘ  " + Localization.T("bt.hist_local")
                });
                return;
            }

            if (_data.BatteryHistory == null || _data.BatteryHistory.Count == 0) return;

            var lbl = new Label
            {
                AutoSize = true, Location = new Point(20, y + 4),
                ForeColor = AccentBlue, Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                Text = Localization.T("bt.history")
            };
            panel.Controls.Add(lbl);
            y += 30;

            var cols = new string[] {
                Localization.T("bt.period"), Localization.T("bt.full"),
                Localization.T("bt.design"), Localization.T("bt.health") };

            var rows = new List<string[]>();
            foreach (var h in _data.BatteryHistory)
                rows.Add(new string[] { h.Period, h.FullCharge, h.DesignCapacity, h.Health });

            AddGrid(panel, cols, rows, new int[] { 200, 140, 140, 0 }, y);
        }

        // ── Security panel ────────────────────────────────────────────────────
        private void PopulateSecurity()
        {
            var panel = _panels[20];
            panel.Controls.Clear();
            if (_data == null) return;

            int y = 24;
            PanelTitle(panel, Localization.T("nav.security"), ref y);

            if (_data.Security == null || _data.Security.Count == 0)
            {
                panel.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(620, 24), Location = new Point(20, y),
                    ForeColor = TextSecond, Font = new Font("Segoe UI", 9.5f),
                    Text = "No security data collected."
                });
                return;
            }
            PerfBlock(panel, Localization.T("nav.security"), _data.Security, y);
        }

        // ── Recent Changes panel ──────────────────────────────────────────────
        private void PopulateRecentChanges()
        {
            var panel = _panels[22];
            panel.Controls.Clear();
            if (_data == null) return;

            int count = _data.RecentChanges != null ? _data.RecentChanges.Count : 0;
            if (count == 0)
            {
                int y0 = 24;
                PanelTitle(panel, Localization.T("nav.recent"), ref y0);
                panel.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(620, 24), Location = new Point(20, y0),
                    ForeColor = TextSecond, Font = new Font("Segoe UI", 9.5f),
                    Text = Localization.T("rc.none")
                });
                return;
            }

            var cols = new string[] { Localization.T("rc.date"), Localization.T("rc.type"), Localization.T("rc.desc") };
            var rows = new List<string[]>();
            foreach (var c in _data.RecentChanges)
                rows.Add(new string[] { c.Date, c.Type, c.Description });
            GridPanel(panel, Localization.T("nav.recent"), cols, rows, new int[] { 130, 90, 0 });
        }

        // ── Pre-scan landing (shown on Overview until data is collected) ──────
        private void RenderLanding(Panel panel)
        {
            int y = 24;
            PanelTitle(panel, "Welcome to LogSnap", ref y);

            if (_mode != CollectionMode.Local)
            {
                panel.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(panel.ClientSize.Width - 48, 42), Location = new Point(20, y),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                    ForeColor = TextSecond, Font = new Font("Segoe UI", 9.5f),
                    Text = "Network mode: enter the target machine's IP and credentials in the toolbar, then Connect to collect. " +
                           "It runs over WMI + SMB - no agent to install, and nothing on the target machine is changed."
                });
                y += 50;

                int ngap = 20;
                int ncardW = (panel.ClientSize.Width - 40 - ngap) / 2;
                if (ncardW < 240) ncardW = 240;

                string[] gets = {
                    "Crashes, BSOD + minidumps, unexpected shutdowns",
                    "Disk health (SMART), hardware errors (WHEA), RAM test",
                    "Services, drivers, scheduled tasks, startup, processes",
                    "Windows updates, installed programs, problem devices",
                    "Power / sleep history, battery health, network config"
                };
                string[] needsLocal = {
                    "Store Apps inventory",
                    "Live Performance test (CPU load + latency)",
                    "Power configuration (lid, hibernate, wake, sleep study)",
                    "Battery capacity history",
                    "User profile analysis (folder sizes, WinSxS)"
                };

                int hGet  = BuildLandingInfoCard(panel, 20, y, ncardW,
                    AnchorStyles.Top | AnchorStyles.Left, "Collected over the network", AccentGreen, gets);
                int hNeed = BuildLandingInfoCard(panel, 20 + ncardW + ngap, y, ncardW,
                    AnchorStyles.Top | AnchorStyles.Right, "Needs local mode", AlertYelFg, needsLocal);

                int tipY = y + Math.Max(hGet, hNeed) + 16;
                panel.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(panel.ClientSize.Width - 48, 42), Location = new Point(20, tipY),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                    ForeColor = TextSecond, Font = new Font("Segoe UI", 8.5f),
                    Text = "Tip: when the scan finishes, click \"Prepare for AI Analysis\" (bottom right) to export a " +
                           "Markdown report you can paste into ChatGPT or Claude and ask what is wrong with the machine."
                });
                return;
            }

            panel.Controls.Add(new Label
            {
                AutoSize = false, Size = new Size(panel.ClientSize.Width - 48, 44), Location = new Point(20, y),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                ForeColor = TextSecond, Font = new Font("Segoe UI", 9.5f),
                Text = "Read-only diagnostics for this PC — nothing is changed. Pick how deep to scan, then read " +
                       "the results here or export a Markdown report for AI analysis."
            });
            y += 54;

            int gap = 20;
            int cardW = (panel.ClientSize.Width - 40 - gap) / 2;
            if (cardW < 240) cardW = 240;

            string[] stdBullets = {
                "System & hardware — info, disks (SMART), RAM test, WHEA",
                "Storage — disk space & reclaimable caches",
                "Security — antivirus, firewall, BitLocker",
                "Stability — BSOD, shutdowns, crash logs",
                "Software — programs, drivers, startup, services"
            };
            string[] deepBullets = {
                "Everything in Standard, plus:",
                "+  Performance test — 30s all-core CPU load (throttle check) + latency",
                "+  Profile sizes — per-user folder sizes under C:\\Users",
                "+  WinSxS analysis — real component-store size via DISM"
            };
            // Pin both cards' buttons to the same Y so the two cards are exactly the same height.
            int buttonTop = Math.Max(54 + stdBullets.Length * 30,
                                     54 + deepBullets.Length * 30 + 42);

            int hStd = BuildLandingCard(panel, 20, y, cardW, AnchorStyles.Top | AnchorStyles.Left,
                "Standard scan", "~1 min", AccentGreen, false, stdBullets,
                "▶  Run standard scan", null, buttonTop);

            int hDeep = BuildLandingCard(panel, 20 + cardW + gap, y, cardW, AnchorStyles.Top | AnchorStyles.Right,
                "Deep scan", "~2–3 min", AccentBlue, true, deepBullets,
                "⚙  Run deep scan",
                "⚠  Briefly pushes the CPU to ~100% for 30s — safe and temporary.", buttonTop);

            int noteY = y + Math.Max(hStd, hDeep) + 16;
            panel.Controls.Add(new Label
            {
                AutoSize = false, Size = new Size(panel.ClientSize.Width - 48, 20), Location = new Point(20, noteY),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                ForeColor = TextSecond, Font = new Font("Segoe UI", 8f),
                Text = "Some checks need administrator — an amber banner will offer to relaunch if needed."
            });
        }

        private int BuildLandingCard(Panel parent, int x, int y, int w, AnchorStyles anchor,
            string title, string time, Color accent, bool deep, string[] bullets, string btnText, string warn,
            int buttonTop)
        {
            const int pad = 18;
            int cy = pad;

            var card = new Panel
            {
                Location = new Point(x, y), Size = new Size(w, 10),
                BackColor = Color.FromArgb(251, 252, 254), Anchor = anchor
            };
            Color bdr = deep ? accent : CardBorder;
            int bw = deep ? 2 : 1;
            card.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var p = new Pen(bdr, bw))
                    e.Graphics.DrawRectangle(p, bw / 2, bw / 2, card.Width - bw, card.Height - bw);
            };

            card.Controls.Add(new Label
            {
                AutoSize = true, Location = new Point(pad, cy),
                ForeColor = TextPrimary, Font = new Font("Segoe UI", 12f, FontStyle.Bold), Text = title
            });
            card.Controls.Add(new Label
            {
                AutoSize = true, Location = new Point(w - 92, cy + 4),
                ForeColor = TextSecond, Font = new Font("Segoe UI", 8f), Text = time
            });
            cy += 36;

            foreach (string b in bullets)
            {
                card.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(w - pad * 2, 30), Location = new Point(pad, cy),
                    ForeColor = TextSecond, Font = new Font("Segoe UI", 8.5f), Text = b
                });
                cy += 30;
            }

            if (!string.IsNullOrEmpty(warn))
            {
                card.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(w - pad * 2, 34), Location = new Point(pad, cy),
                    ForeColor = AlertYelFg, BackColor = AlertYelBg, Padding = new Padding(6, 0, 6, 0),
                    Font = new Font("Segoe UI", 8f), Text = warn, TextAlign = ContentAlignment.MiddleLeft
                });
                cy += 42;
            }

            // Pin the button to the shared Y so both cards end up the same height.
            cy = buttonTop;
            var btn = new Panel
            {
                Location = new Point(pad, cy), Size = new Size(w - pad * 2, 34),
                BackColor = accent, Cursor = Cursors.Hand
            };
            var btl = new Label
            {
                Dock = DockStyle.Fill, ForeColor = Color.White, TextAlign = ContentAlignment.MiddleCenter,
                Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), Text = btnText, Cursor = Cursors.Hand
            };
            btn.Controls.Add(btl);
            if (deep) { _landingDeepBtn = btn; _landingDeepLbl = btl; }
            else      { _landingStdBtn = btn;  _landingStdLbl = btl; }
            bool capDeep = deep;
            EventHandler run = delegate { RunScan(capDeep); };
            Color hoverC = ControlPaint.Dark(accent, 0.04f);
            EventHandler en = delegate { btn.BackColor = hoverC; };
            EventHandler lv = delegate { btn.BackColor = accent; };
            btn.Click += run; btl.Click += run;
            btn.MouseEnter += en; btn.MouseLeave += lv; btl.MouseEnter += en; btl.MouseLeave += lv;
            card.Controls.Add(btn);
            cy += 34 + pad;

            card.Height = cy;
            parent.Controls.Add(card);
            return cy;
        }

        // A titled, button-less info card for the network landing: what runs over the
        // wire vs. what needs local mode, so the tech has something to read while the
        // scan is in progress. Returns the card height so the caller can stack below it.
        private int BuildLandingInfoCard(Panel parent, int x, int y, int w, AnchorStyles anchor,
            string title, Color accent, string[] bullets)
        {
            const int pad = 18;
            int cy = pad;

            var card = new Panel
            {
                Location = new Point(x, y), Size = new Size(w, 10),
                BackColor = Color.FromArgb(251, 252, 254), Anchor = anchor
            };
            Color stripe = accent;
            card.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var b = new SolidBrush(stripe))
                    e.Graphics.FillRectangle(b, 0, 0, 4, card.Height);          // accent stripe, left edge
                using (var p = new Pen(CardBorder, 1))
                    e.Graphics.DrawRectangle(p, 0, 0, card.Width - 1, card.Height - 1);
            };

            card.Controls.Add(new Label
            {
                AutoSize = true, Location = new Point(pad, cy),
                ForeColor = TextPrimary, Font = new Font("Segoe UI", 11f, FontStyle.Bold), Text = title
            });
            cy += 34;

            foreach (string b in bullets)
            {
                card.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(w - pad * 2, 32), Location = new Point(pad, cy),
                    ForeColor = TextSecond, Font = new Font("Segoe UI", 8.5f), Text = "•  " + b
                });
                cy += 32;
            }

            cy += pad - 6;
            card.Height = cy;
            parent.Controls.Add(card);
            return cy;
        }

        // ── Overview panel (health summary) ───────────────────────────────────
        private void PopulateOverview()
        {
            var panel = _panels[21];
            panel.Controls.Clear();
            if (_data == null) { RenderLanding(panel); return; }

            int y = 24;
            PanelTitle(panel, Localization.T("nav.overview") + " — " + Localization.T("ov.summary"), ref y);

            int okCount;
            List<string[]> issues = GatherIssues(_data, out okCount);   // {level,title,section,rec}
            int bad = 0, warn = 0;
            foreach (var it in issues) { if (it[0] == "bad") bad++; else warn++; }

            int score = 100 - (bad * 10 + warn * 3);
            if (score < 0) score = 0;

            string verdict; string level;
            if (bad > 0) { verdict = Localization.T("ov.verdict_bad"); level = "bad"; }
            else if (warn > 0) { verdict = Localization.T("ov.verdict_warn"); level = "warn"; }
            else { verdict = Localization.T("ov.verdict_good"); level = "ok"; }

            // Verdict card
            Color bg, fg; VerdictColors(level, out bg, out fg);
            var card = new Panel
            {
                Location = new Point(20, y), Size = new Size(panel.Width - 40, 78),
                BackColor = bg, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            var scoreLbl = new Label
            {
                AutoSize = false, Size = new Size(96, 40), Location = new Point(4, 8),
                ForeColor = fg, Font = new Font("Segoe UI", 22f, FontStyle.Bold),
                Text = score.ToString(), TextAlign = ContentAlignment.MiddleCenter
            };
            var scoreCap = new Label
            {
                AutoSize = false, Size = new Size(96, 16), Location = new Point(4, 50),
                ForeColor = fg, Font = new Font("Segoe UI", 7.5f),
                Text = Localization.T("ov.score"), TextAlign = ContentAlignment.MiddleCenter
            };
            var vLbl = new Label
            {
                AutoSize = true, Location = new Point(110, 14),
                ForeColor = fg, Font = new Font("Segoe UI", 14f, FontStyle.Bold), Text = verdict
            };
            var sub = new Label
            {
                AutoSize = true, Location = new Point(112, 44),
                ForeColor = fg, Font = new Font("Segoe UI", 9f),
                Text = bad + " " + Localization.T("ov.problems") + ", " + warn + " " + Localization.T("ov.warnings") +
                       " · " + okCount + " " + Localization.T("ov.passed")
            };
            card.Controls.AddRange(new Control[] { scoreLbl, scoreCap, vLbl, sub });
            panel.Controls.Add(card);
            y += 90;

            // Network scans skip the local-only areas; make that explicit at the top.
            if (_mode != CollectionMode.Local)
            {
                var netNote = new Label
                {
                    AutoSize = false, Size = new Size(panel.Width - 40, 38), Location = new Point(20, y),
                    ForeColor = TextSecond, Font = new Font("Segoe UI", 8.5f),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                    Text = "ⓘ  " + Localization.T("ov.net_limited")
                };
                panel.Controls.Add(netNote);
                y += 44;
            }

            if (issues.Count == 0)
            {
                panel.Controls.Add(new Label
                {
                    AutoSize = true, Location = new Point(20, y + 4),
                    ForeColor = AccentGreen, Font = new Font("Segoe UI", 10f),
                    Text = "✓  " + Localization.T("ov.allgood")
                });
                return;
            }

            panel.Controls.Add(new Label
            {
                AutoSize = true, Location = new Point(20, y),
                ForeColor = TextPrimary, Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                Text = Localization.T("ov.top")
            });
            y += 28;

            int shown = 0;
            foreach (var it in issues)
            {
                if (shown >= 12) break;
                bool isBad = it[0] == "bad";
                int navTarget = SectionToNav(it[2]);
                string searchKey = it.Length > 4 ? it[4] : "";

                var row = new Panel
                {
                    Location = new Point(20, y), Size = new Size(panel.Width - 40, 42),
                    BackColor = Color.Transparent,
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
                };
                var dot = new Label
                {
                    AutoSize = false, Size = new Size(10, 10), Location = new Point(4, 4),
                    BackColor = isBad ? Color.FromArgb(192, 57, 43) : Color.FromArgb(208, 138, 26)
                };
                var title = new Label
                {
                    AutoSize = false, Size = new Size(row.Width - 30, 20), Location = new Point(22, 0),
                    ForeColor = TextPrimary, Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true,
                    Text = it[1] + "   · " + it[2]
                };
                var rec = new Label
                {
                    AutoSize = false, Size = new Size(row.Width - 30, 20), Location = new Point(22, 19),
                    ForeColor = TextSecond, Font = new Font("Segoe UI", 8.5f),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true,
                    Text = "→ " + it[3]
                };
                row.Controls.AddRange(new Control[] { dot, title, rec });

                if (navTarget >= 0)
                {
                    row.Cursor = Cursors.Hand;
                    int nav = navTarget; string key = searchKey;
                    Panel rowRef = row;
                    EventHandler click = delegate { ShowPanel(nav); ScrollToIssue(nav, key); };
                    EventHandler enter = delegate { rowRef.BackColor = Color.FromArgb(235, 241, 252); };
                    EventHandler leave = delegate {
                        Point pt = rowRef.PointToClient(Cursor.Position);
                        if (!rowRef.ClientRectangle.Contains(pt))
                            rowRef.BackColor = Color.Transparent;
                    };
                    row.Click += click; row.MouseEnter += enter; row.MouseLeave += leave;
                    foreach (Control child in row.Controls)
                    {
                        child.Click += click;
                        child.Cursor = Cursors.Hand;
                        child.MouseEnter += enter;
                        child.MouseLeave += leave;
                    }
                }

                panel.Controls.Add(row);
                y += 44;
                shown++;
            }
            if (issues.Count > shown)
                panel.Controls.Add(new Label
                {
                    AutoSize = true, Location = new Point(42, y),
                    ForeColor = TextSecond, Font = new Font("Segoe UI", 8.5f),
                    Text = "+" + (issues.Count - shown) + " more"
                });
        }

        // Collect every bad/warn finding across sections into a ranked list.
        private List<string[]> GatherIssues(CollectedData d, out int okCount)
        {
            var bad = new List<string[]>();
            var warn = new List<string[]>();
            okCount = 0;

            AddIssues(d.Security, "Security", bad, warn, ref okCount);
            AddIssues(d.SystemPerf, "Performance", bad, warn, ref okCount);
            if (d.ProfileDiag != null)
            {
                AddIssues(d.ProfileDiag.Items, "Profile", bad, warn, ref okCount);
                AddIssues(d.ProfileDiag.RegistryHealth, "Registry", bad, warn, ref okCount);
                if (d.ProfileDiag.MappedDrives != null)
                    foreach (var m in d.ProfileDiag.MappedDrives)
                    {
                        if (m.Ok) { okCount++; continue; }
                        bad.Add(new string[] { "bad", "Dead mapped drive " + m.Letter, "Profile",
                            Recommend("Profile", "mapped drive", m.Path), "" });
                    }
            }
            if (d.LatencyTest != null && d.LatencyTest.WasRun)
                AddIssues(d.LatencyTest.Latencies, "Performance", bad, warn, ref okCount);

            if (d.Disks != null)
                foreach (var dk in d.Disks)
                {
                    if (!dk.HasWarning) { okCount++; continue; }
                    bad.Add(new string[] { "bad", "Disk " + dk.Model + " reports a warning", "Disk Health",
                        Recommend("Disk Health", "disk", dk.Model), "" });
                }
            if (d.Batteries != null)
                foreach (var bt in d.Batteries)
                    if (bt.HasWarning)
                        (bt.IsCritical ? bad : warn).Add(new string[] { bt.IsCritical ? "bad" : "warn",
                            "Battery worn (" + bt.HealthPercent + ")", "Battery", Recommend("Battery", "battery", ""), "" });

            AddCount(d.HardwareErrors != null ? CountFatal(d.HardwareErrors) : 0,
                "Fatal hardware (WHEA) errors", "Hardware Errors", "bad", bad, warn);
            if (d.MemoryTest != null && d.MemoryTest.WasRun && d.MemoryTest.HasErrors)
                bad.Add(new string[] { "bad", "Memory diagnostic detected errors (" + d.MemoryTest.LastRun + ")",
                    "Hardware Errors", "Failing RAM — reseat/replace the module and re-run the memory test.", "" });
            if (d.Gpu != null)
            {
                // TDR already surfaces via the Performance section, so only the GPU-specific
                // signals here to avoid double-counting.
                AddCount(d.Gpu.VideoHwErrors, "GPU video hardware errors (LiveKernelEvent 141)",
                    "Hardware Errors", "bad", bad, warn);
                AddCount(d.Gpu.DriverCrashes, "GPU driver crashes",
                    "Hardware Errors", "warn", bad, warn);
            }
            AddCount(d.ProblemDevices != null ? d.ProblemDevices.Count : 0,
                "Devices with a problem in Device Manager", "Problem Devices", "warn", bad, warn);
            AddCount(d.Minidumps != null ? d.Minidumps.Count : 0,
                "BSOD crash dumps", "BSOD Analysis", "bad", bad, warn);
            AddCount(d.Shutdowns != null ? CountBadShut(d.Shutdowns) : 0,
                "Unexpected shutdowns / bugchecks", "Shutdowns", "warn", bad, warn);

            // System: low disk space
            if (d.SystemInfo != null)
            {
                int freePct = ParseLeadingInt(d.SystemInfo.DiskCFreePercent);
                if (freePct > 0 && freePct < 12)
                    bad.Add(new string[] { "bad", "Disk C: only " + freePct + "% free", "System",
                        Recommend("System", "disk space", ""), "" });
            }

            var all = new List<string[]>();
            all.AddRange(bad);
            all.AddRange(warn);
            return all;
        }

        private void AddIssues(List<PerfItem> items, string section, List<string[]> bad, List<string[]> warn, ref int okCount)
        {
            if (items == null) return;
            foreach (var it in items)
            {
                if (it.Level == "bad") bad.Add(new string[] { "bad", it.Name + ": " + Shorten(it.Value), section, Recommend(section, it.Name, it.Value), it.Name });
                else if (it.Level == "warn") warn.Add(new string[] { "warn", it.Name + ": " + Shorten(it.Value), section, Recommend(section, it.Name, it.Value), it.Name });
                else okCount++;
            }
        }

        private void AddCount(int count, string title, string section, string level, List<string[]> bad, List<string[]> warn)
        {
            if (count <= 0) { return; }
            var target = level == "bad" ? bad : warn;
            target.Add(new string[] { level, count + " " + title, section, Recommend(section, title, ""), "" });
        }

        private static int CountFatal(List<HardwareError> l) { int c = 0; foreach (var h in l) if (h.IsFatal) c++; return c; }
        private static int CountBadShut(List<ShutdownEvent> l) { int c = 0; foreach (var s in l) if (s.IsBad) c++; return c; }
        private static string Shorten(string s) { return string.IsNullOrEmpty(s) ? "" : (s.Length > 70 ? s.Substring(0, 70) + "…" : s); }
        private static int ParseLeadingInt(string s)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            var sb = new System.Text.StringBuilder();
            foreach (char c in s) { if (char.IsDigit(c)) sb.Append(c); else if (sb.Length > 0) break; }
            int v; return int.TryParse(sb.ToString(), out v) ? v : 0;
        }

        // Plain-language "what to do" per finding (UI only - never written to the MD)
        private static string Recommend(string section, string name, string value)
        {
            string n = (name ?? "").ToLowerInvariant();
            if (n.Contains("antivirus")) return "Enable antivirus / check your security software.";
            if (n.Contains("firewall")) return "Turn the firewall back on for all profiles.";
            if (n.Contains("bitlocker")) return "Consider enabling BitLocker to protect the data on this disk.";
            if (n.Contains("pending reboot")) return "Restart the computer to finish installing updates.";
            if (n.Contains("activation")) return "Activate Windows with a valid licence.";
            if (n.Contains("disk error")) return "Back up important data and run chkdsk on the drive.";
            if (n.Contains("disk space")) return "Free up disk space — low space causes instability.";
            if (n.Contains("ram") || n.Contains("memory commit")) return "Close heavy apps, or add more RAM.";
            if (n.Contains("roaming")) return "Check the roaming-profile setup with your administrator.";
            if (n.Contains("redirect")) return "Folder redirected to the network — check share/network speed.";
            if (n.Contains("ntuser") || n.Contains("hive") || n.Contains("com classes")) return "Registry is bloated — consider a profile cleanup.";
            if (n.Contains("orphan shell")) return "Remove or repair the app that left the missing shell extension.";
            if (n.Contains("mapped drive")) return "Reconnect or remove the dead mapped drive.";
            if (n.Contains("registry read") || n.Contains("process launch") || n.Contains("file open")) return "High latency — check AV/EDR filters or the disk.";
            if (n.Contains("slow-boot")) return "Remove heavy items from startup if they are not needed.";
            if (n.Contains("slow-shutdown")) return "Update chipset/firmware (BIOS, Intel ME) and the named driver/service; a hard hang needs those updates, not a log fix.";
            if (section == "Disk Health") return "Back up data — the drive reports a health warning.";
            if (section == "Battery") return "Battery is worn — plan a replacement.";
            if (section == "Hardware Errors") return "Run hardware diagnostics (RAM / CPU).";
            if (section == "Problem Devices") return "Update or reinstall the device driver.";
            if (section == "BSOD Analysis") return "Review the BSOD analysis and update the related drivers.";
            if (section == "Shutdowns") return "Investigate power / unexpected shutdowns.";
            return "Review this item in its section.";
        }

        // ── Issue click-through (Overview → section) ──────────────────────────
        private static int SectionToNav(string section)
        {
            if (section == "System") return 0;
            if (section == "Network") return 1;
            if (section == "Performance") return 19;
            if (section == "Security") return 20;
            if (section == "Disk Health") return 11;
            if (section == "Battery") return 18;
            if (section == "Hardware Errors") return 15;
            if (section == "Problem Devices") return 16;
            if (section == "BSOD Analysis") return 12;
            if (section == "Shutdowns") return 13;
            if (section == "Profile") return 19;
            if (section == "Registry") return 19;
            return -1;
        }

        private System.Windows.Forms.Timer _issueFlash;

        private void ScrollToIssue(int navIdx, string searchKey)
        {
            if (string.IsNullOrEmpty(searchKey) || navIdx < 0 || navIdx >= _panels.Length) return;
            var panel = _panels[navIdx];
            string tag = "perf:" + searchKey;

            foreach (Control c in panel.Controls)
            {
                if (tag.Equals(c.Tag as string))
                {
                    panel.ScrollControlIntoView(c);

                    Color origBg = c.BackColor;
                    c.BackColor = Color.FromArgb(255, 248, 180);
                    Control match = c;
                    if (_issueFlash != null) { _issueFlash.Stop(); _issueFlash.Dispose(); }
                    _issueFlash = new System.Windows.Forms.Timer();
                    _issueFlash.Interval = 1800;
                    _issueFlash.Tick += delegate {
                        _issueFlash.Stop();
                        match.BackColor = origBg;
                    };
                    _issueFlash.Start();
                    return;
                }
            }
        }

        // ── Slowness verdict ──────────────────────────────────────────────────
        private void ComputeSlownessVerdict(CollectedData d)
        {
            var bad = new List<string>();
            var warn = new List<string>();

            ScanItems(d.SystemPerf, bad, warn);
            if (d.ProfileDiag != null)
            {
                ScanItems(d.ProfileDiag.Items, bad, warn);
                ScanItems(d.ProfileDiag.RegistryHealth, bad, warn);
                if (d.ProfileDiag.MappedDrives != null)
                    foreach (var m in d.ProfileDiag.MappedDrives)
                        if (!m.Ok) bad.Add("dead mapped drive " + m.Letter);
            }
            if (d.Disks != null)
                foreach (var dk in d.Disks)
                    if (dk.HasWarning) bad.Add("disk " + dk.Model + " health");
            if (d.LatencyTest != null && d.LatencyTest.WasRun)
                ScanItems(d.LatencyTest.Latencies, bad, warn);

            // "Idle but slow" recognition
            bool idle = ResourcesLookIdle(d);
            bool latencyBad = false;
            if (d.LatencyTest != null && d.LatencyTest.Latencies != null)
                foreach (var l in d.LatencyTest.Latencies) if (l.Level == "bad") latencyBad = true;

            if (bad.Count == 0 && warn.Count == 0)
            {
                d.SlownessVerdict = "No obvious slowness cause found. Resources and profile look healthy.";
                d.SlownessVerdictLevel = "ok";
                return;
            }

            string prefix = "";
            if (idle && (latencyBad || bad.Count > 0))
                prefix = "Resources look idle, yet operations are slow — this is latency, not load. ";

            var culprits = new List<string>();
            culprits.AddRange(bad);
            foreach (var w in warn) if (culprits.Count < 4) culprits.Add(w);

            d.SlownessVerdict = prefix + "Likely factors: " + string.Join("; ", culprits.ToArray()) + ".";
            d.SlownessVerdictLevel = bad.Count > 0 ? "bad" : "warn";
        }

        private static void ScanItems(List<PerfItem> items, List<string> bad, List<string> warn)
        {
            if (items == null) return;
            foreach (var it in items)
            {
                if (it.Level == "bad") bad.Add(it.Name.ToLowerInvariant());
                else if (it.Level == "warn") warn.Add(it.Name.ToLowerInvariant());
            }
        }

        private static bool ResourcesLookIdle(CollectedData d)
        {
            if (d.LatencyTest == null || d.LatencyTest.Resources == null) return false;
            foreach (var r in d.LatencyTest.Resources) if (r.Level == "bad") return false;
            return d.LatencyTest.WasRun;
        }

        // ── Performance panel ─────────────────────────────────────────────────
        private void PopulatePerformance()
        {
            var panel = _panels[19];
            panel.Controls.Clear();
            if (_data == null) return;

            int y = 24;
            PanelTitle(panel, Localization.T("nav.performance"), ref y);

            // Verdict banner
            if (!string.IsNullOrEmpty(_data.SlownessVerdict))
            {
                Color bg, fg;
                VerdictColors(_data.SlownessVerdictLevel, out bg, out fg);
                var banner = new Label
                {
                    AutoSize = false, Size = new Size(panel.Width - 40, 46),
                    Location = new Point(20, y), BackColor = bg, ForeColor = fg,
                    Font = new Font("Segoe UI", 9f), Padding = new Padding(10, 6, 10, 6),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                    Text = _data.SlownessVerdict
                };
                panel.Controls.Add(banner);
                y += 56;
            }

            // A — system
            if (_data.SystemPerf != null && _data.SystemPerf.Count > 0)
                y = PerfBlock(panel, Localization.T("pf.system"), _data.SystemPerf, y);

            if (_data.SlowStartItems != null && _data.SlowStartItems.Count > 0)
                y = SlowStartBlock(panel, Localization.T("pf.slowstart"), _data.SlowStartItems, y);

            if (_data.SlowShutdownItems != null && _data.SlowShutdownItems.Count > 0)
                y = SlowStartBlock(panel, "Slow-shutdown culprits", _data.SlowShutdownItems, y);

            // B — profile (local only)
            if (_mode != CollectionMode.Local)
            {
                panel.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(panel.Width - 40, 22), Location = new Point(20, y),
                    ForeColor = TextSecond, Font = new Font("Segoe UI", 8.5f),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                    Text = "ⓘ  " + Localization.T("pf.local_only")
                });
                return;
            }

            if (_data.ProfileDiag != null)
            {
                string head = Localization.T("pf.profile");
                if (!string.IsNullOrEmpty(_data.ProfileDiag.User)) head += ": " + _data.ProfileDiag.User;
                if (_data.ProfileDiag.Items != null && _data.ProfileDiag.Items.Count > 0)
                    y = PerfBlock(panel, head, _data.ProfileDiag.Items, y);

                if (_data.ProfileDiag.MappedDrives != null && _data.ProfileDiag.MappedDrives.Count > 0)
                {
                    var kv = new List<KeyValuePair<string, string>>();
                    foreach (var m in _data.ProfileDiag.MappedDrives)
                        kv.Add(new KeyValuePair<string, string>(
                            (m.Ok ? "" : "[!] ") + m.Letter + " " + m.Path, m.Status));
                    y = AddInfoBlock(panel, Localization.T("pf.mapped"), kv.ToArray(), y);
                }

                if (_data.ProfileDiag.RegistryHealth != null && _data.ProfileDiag.RegistryHealth.Count > 0)
                    y = PerfBlock(panel, Localization.T("pf.registry"), _data.ProfileDiag.RegistryHealth, y);
            }

            // C — live test
            var live = _data.LatencyTest;
            if (live == null || !live.WasRun)
            {
                panel.Controls.Add(new Label
                {
                    AutoSize = true, Location = new Point(20, y + 4),
                    ForeColor = AccentBlue, Font = new Font("Segoe UI", 9f, FontStyle.Italic),
                    Text = Localization.T("pf.notrun")
                });
                return;
            }
            if (live.Resources != null && live.Resources.Count > 0)
                y = PerfBlock(panel, Localization.T("pf.live") + " — " + Localization.T("pf.resources"), live.Resources, y);
            if (live.CpuLoad != null && live.CpuLoad.Count > 0)
                y = PerfBlock(panel, "Live test — CPU under load (throttle check)", live.CpuLoad, y);
            if (live.Latencies != null && live.Latencies.Count > 0)
                y = PerfBlock(panel, Localization.T("pf.latency"), live.Latencies, y);
        }

        // Slow-boot list: full name on the left (fills width), impact right-aligned
        private int SlowStartBlock(Panel panel, string title, List<SlowStartItem> items, int y)
        {
            y += 8;
            panel.Controls.Add(new Label
            {
                AutoSize = true, Location = new Point(20, y),
                ForeColor = AccentBlue, Font = new Font("Segoe UI", 10f, FontStyle.Bold), Text = title
            });
            y += 26;
            foreach (var s in items)
            {
                var name = new Label
                {
                    AutoSize = false, Size = new Size(panel.Width - 150, 22), Location = new Point(28, y),
                    ForeColor = TextPrimary, AutoEllipsis = true,
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                    Text = s.Kind + ": " + s.Name + (s.Count > 1 ? "   (×" + s.Count + " boots)" : "")
                };
                var impact = new Label
                {
                    AutoSize = false, Size = new Size(90, 22), Location = new Point(panel.Width - 112, y),
                    ForeColor = Color.FromArgb(150, 90, 15), TextAlign = ContentAlignment.MiddleRight,
                    Anchor = AnchorStyles.Top | AnchorStyles.Right,
                    Text = "+" + s.Impact
                };
                panel.Controls.Add(name);
                panel.Controls.Add(impact);
                y += 24;
            }
            return y + 6;
        }

        // A key/value block that colours each row by its Level
        private int PerfBlock(Panel panel, string title, List<PerfItem> items, int y)
        {
            y += 8;
            panel.Controls.Add(new Label
            {
                AutoSize = true, Location = new Point(20, y),
                ForeColor = AccentBlue, Font = new Font("Segoe UI", 10f, FontStyle.Bold), Text = title
            });
            y += 26;
            foreach (var it in items)
            {
                panel.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(150, 22), Location = new Point(28, y),
                    ForeColor = TextSecond, Text = it.Name, Tag = "perf:" + it.Name
                });
                panel.Controls.Add(new Label
                {
                    AutoSize = false, Size = new Size(panel.Width - 220, 22), Location = new Point(182, y),
                    ForeColor = LevelColor(it.Level),
                    Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                    Text = (it.Level == "bad" ? "[!] " : "") + it.Value
                });
                y += 24;
                // Source line (where it was taken from) - IT-admin trace, small & gray
                if (!string.IsNullOrEmpty(it.Source))
                {
                    panel.Controls.Add(new Label
                    {
                        AutoSize = false, Size = new Size(panel.Width - 220, 16), Location = new Point(182, y),
                        ForeColor = TextSecond, Font = new Font("Segoe UI", 7.5f),
                        Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true,
                        Text = "↳ " + it.Source
                    });
                    y += 16;
                }
            }
            return y + 6;
        }

        private Color LevelColor(string level)
        {
            if (level == "bad") return Color.FromArgb(185, 40, 40);
            if (level == "warn") return Color.FromArgb(150, 90, 15);
            return TextPrimary;
        }

        private void VerdictColors(string level, out Color bg, out Color fg)
        {
            if (level == "bad") { bg = Color.FromArgb(252, 234, 234); fg = Color.FromArgb(140, 30, 30); }
            else if (level == "warn") { bg = Color.FromArgb(253, 243, 226); fg = Color.FromArgb(120, 74, 18); }
            else { bg = Color.FromArgb(233, 246, 231); fg = Color.FromArgb(30, 100, 40); }
        }

        // ── UI builders ───────────────────────────────────────────────────────
        private void PanelTitle(Panel panel, string text, ref int y)
        {
            var lbl = new Label
            {
                AutoSize = true, Location = new Point(20, y),
                ForeColor = TextPrimary, Font = new Font("Segoe UI", 14f, FontStyle.Bold),
                Text = text
            };
            var sep = new Panel
            {
                Location = new Point(20, y + 30), Height = 1,
                BackColor = Color.FromArgb(225, 229, 238),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Width = 600
            };
            panel.Controls.Add(lbl);
            panel.Controls.Add(sep);

            int secIdx = Array.IndexOf(_panels, panel);
            if (secIdx >= 0) WireMethodology(lbl, secIdx);

            y += 46;
        }

        // Hidden gesture: 4 clicks on a section title (within ~1.2s each) opens the
        // "how this is collected" reference for that section.
        private void WireMethodology(Label lbl, int idx)
        {
            int[] count = { 0 };
            DateTime[] last = { DateTime.MinValue };
            lbl.Click += delegate
            {
                DateTime now = DateTime.Now;
                if ((now - last[0]).TotalMilliseconds > 1200) count[0] = 0;
                last[0] = now;
                count[0]++;
                if (count[0] >= 4)
                {
                    count[0] = 0;
                    try
                    {
                        using (var dlg = new MethodologyDialog(Methodology.Get(idx)))
                            dlg.ShowDialog(this);
                    }
                    catch (Exception ex) { Logger.Log("Methodology: " + ex.Message); }
                }
            };
        }

        private int AddInfoBlock(Panel panel, string title, KeyValuePair<string,string>[] rows, int y)
        {
            y += 8;
            var titleLbl = new Label
            {
                AutoSize = true, Location = new Point(20, y),
                ForeColor = AccentBlue, Font = new Font("Segoe UI", 10f, FontStyle.Bold),
                Text = title
            };
            panel.Controls.Add(titleLbl);
            y += 26;

            foreach (var row in rows)
            {
                var k = new Label
                {
                    AutoSize = false, Size = new Size(140, 22), Location = new Point(28, y),
                    ForeColor = TextSecond, Text = row.Key
                };
                var v = new Label
                {
                    AutoSize = false, Size = new Size(500, 22), Location = new Point(172, y),
                    ForeColor = TextPrimary, Text = row.Value ?? ""
                };
                panel.Controls.Add(k); panel.Controls.Add(v);
                y += 24;
            }
            return y + 6;
        }

        private void GridPanel(Panel panel, string title, string[] cols, List<string[]> rows, int[] widths)
        {
            panel.Controls.Clear();
            int y = 24;
            PanelTitle(panel, title + " (" + rows.Count + ")", ref y);
            AddGrid(panel, cols, rows, widths, y);
        }

        // Same grid, but placed at an arbitrary y without clearing the panel,
        // so a panel can carry an info block above the table.
        // A Dock=Fill panel that is still hidden (PopulateAllPanels fills every panel
        // up front, but only the active one is visible) reports a stale, small size, so
        // its content host - always visible and full size - is the reliable fallback.
        private Size HostSize(Panel panel)
        {
            int w = panel.ClientSize.Width;
            int h = panel.ClientSize.Height;
            if (_pnlContent != null && (!panel.Visible || w < 50))
            {
                w = _pnlContent.ClientSize.Width;
                h = _pnlContent.ClientSize.Height;
            }
            return new Size(w, h);
        }

        private void AddGrid(Panel panel, string[] cols, List<string[]> rows, int[] widths, int y)
        {
            Size host = HostSize(panel);
            var grid = new DataGridView
            {
                Location = new Point(12, y),
                Size = new Size(host.Width - 24, host.Height - y - 12),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom,
                BackgroundColor = ContentBg,
                ForeColor = TextPrimary,
                GridColor = GridBorder,
                BorderStyle = BorderStyle.None,
                RowHeadersVisible = false,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                ReadOnly = true,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells,
                EnableHeadersVisualStyles = false,
                Font = new Font("Segoe UI", 8.5f),
                DefaultCellStyle = new DataGridViewCellStyle
                {
                    BackColor = ContentBg, ForeColor = TextPrimary,
                    SelectionBackColor = Color.FromArgb(210, 228, 248),
                    SelectionForeColor = TextPrimary,
                    Padding = new Padding(4, 3, 4, 3),
                    WrapMode = DataGridViewTriState.True
                },
                AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle
                {
                    BackColor = GridRowAlt,
                    SelectionBackColor = Color.FromArgb(200, 222, 245),
                    SelectionForeColor = TextPrimary
                },
                ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
                {
                    BackColor = GridHdrBg, ForeColor = TextSecond,
                    SelectionBackColor = GridHdrBg, Font = new Font("Segoe UI", 8.5f, FontStyle.Bold)
                }
            };
            grid.ColumnHeadersHeight = 30;

            for (int i = 0; i < cols.Length; i++)
            {
                grid.Columns.Add(new DataGridViewTextBoxColumn
                {
                    HeaderText = cols[i],
                    Width = (widths != null && i < widths.Length && widths[i] > 0) ? widths[i] : 120,
                    AutoSizeMode = (widths != null && i < widths.Length && widths[i] == 0)
                        ? DataGridViewAutoSizeColumnMode.Fill
                        : DataGridViewAutoSizeColumnMode.None
                });
            }

            foreach (var row in rows)
            {
                int r = grid.Rows.Add(row);
                bool warn = row.Length > 0 && (row[0].StartsWith("[!]") || row[0].StartsWith("[NEW]"));
                if (warn)
                {
                    grid.Rows[r].DefaultCellStyle.ForeColor = Color.FromArgb(185, 40, 40);
                    grid.Rows[r].DefaultCellStyle.SelectionForeColor = Color.FromArgb(185, 40, 40);
                }
            }

            panel.Controls.Add(grid);
        }

        // ── Button handlers ───────────────────────────────────────────────────
        private void BtnExportAI_Click(object sender, EventArgs e)
        {
            if (_data == null) return;
            bool full, perf;
            using (var dlg = new ExportDialog(_settings))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                _settings.EventLogHours   = dlg.EventLogHours;
                _settings.WerReportCount  = dlg.WerCount;
                _settings.ReliabilityDays = dlg.ReliabilityDays;
                full = dlg.ExportFull;
                perf = dlg.ExportPerformance;
            }
            try
            {
                var paths = new List<string>();
                if (full) paths.Add(MarkdownExporter.SaveToFile(_data, _settings));
                if (perf) paths.Add(MarkdownExporter.SavePerformanceReport(_data, _settings));
                // Neutral AI orientation file, written alongside whichever reports were chosen.
                if (full || perf) paths.Add(MarkdownExporter.SaveStartHere(_data, _settings, full, perf));

                string first = paths.Count > 0 ? paths[0] : null;
                MessageBox.Show(Localization.T("msg.ai_saved") + "\n" + string.Join("\n", paths.ToArray()),
                    "OK", MessageBoxButtons.OK, MessageBoxIcon.Information);
                if (first != null)
                    System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + first + "\"");
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void BtnRemotePs_Click(object sender, EventArgs e)
        {
            if (_txtIp   != null) _settings.TargetIp = _txtIp.Text.Trim();
            if (_txtUser != null) _settings.Username = _txtUser.Text.Trim();
            if (_txtPass != null) _settings.Password = _txtPass.Text;
            if (string.IsNullOrEmpty(_settings.TargetIp))
            {
                MessageBox.Show(this, Localization.T("err.no_ip"), "Remote PowerShell",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            using (var f = new RemoteShellForm(_settings)) f.ShowDialog(this);
        }

        private void BtnSwitchMode_Click(object sender, EventArgs e)
        {
            if (MessageBox.Show(Localization.T("msg.switch_mode"), BrandHelper.AppName,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                Application.Restart();
        }

        private void BtnChangePath_Click(object sender, EventArgs e)
        {
            using (var dlg = new FolderBrowserDialog
            {
                Description = Localization.T("dlg.output"),
                SelectedPath = _settings.OutputFolder
            })
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    _settings.OutputFolder = dlg.SelectedPath;
                    _lblFolderPath.Text = _settings.OutputFolder;
                }
            }
        }

        // ── Helpers ───────────────────────────────────────────────────────────
        private bool IsDiskLow(string pct)
        {
            if (string.IsNullOrEmpty(pct)) return false;
            double v; string s = pct.Replace("%", "").Trim();
            if (double.TryParse(s, System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out v)) return v < 10;
            return false;
        }

        private bool IsUptimeLong(string up)
        {
            if (string.IsNullOrEmpty(up)) return false;
            int di = up.IndexOf('d');
            if (di > 0) { int days; if (int.TryParse(up.Substring(0, di).Trim(), out days)) return days >= 7; }
            return false;
        }

        private string GetUptimeDays(string up)
        {
            if (string.IsNullOrEmpty(up)) return "?";
            int di = up.IndexOf('d');
            return di > 0 ? up.Substring(0, di).Trim() : "?";
        }

        private KeyValuePair<string,string> KV(string k, string v)
        {
            return new KeyValuePair<string,string>(k, v);
        }

        // ── Inner classes ─────────────────────────────────────────────────────

        private class BadgeLabel : Label
        {
            public BadgeLabel()
            {
                Size = new Size(20, 20);
                Font = new Font("Segoe UI", 7f, FontStyle.Bold);
                TextAlign = ContentAlignment.MiddleCenter;
                BackColor = Color.Transparent;
                ForeColor = Color.White;
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var b = new SolidBrush(Color.FromArgb(218, 60, 20)))
                    g.FillEllipse(b, 0, 0, Width - 1, Height - 1);
                var sf = new StringFormat
                {
                    Alignment = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center
                };
                using (var b = new SolidBrush(Color.White))
                    g.DrawString(Text, Font, b, new RectangleF(0, 0, Width, Height), sf);
            }
        }

        private class InfoCard : Panel
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                using (var p = new Pen(Color.FromArgb(218, 225, 234)))
                    e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            }
        }
    }
}
