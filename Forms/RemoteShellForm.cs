using System;
using System.Drawing;
using System.Management;
using System.Windows.Forms;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Forms
{
    // Run one-off PowerShell commands on the remote (network-mode) machine via WMI + SMB,
    // no WinRM. Intended for the read-only PowerShell the AI suggests for further diagnosis.
    public class RemoteShellForm : Form
    {
        private readonly AppSettings _settings;
        private ManagementScope _scope;
        private TextBox _cmd, _out;
        private Button _run, _btnCopy, _btnClear;
        private Label _status;
        private Panel _bar;
        private bool _busy;

        private static readonly Color Bg      = Color.White;
        private static readonly Color Accent  = Color.FromArgb(0, 120, 212);
        private static readonly Color WarnBg   = Color.FromArgb(255, 248, 220);
        private static readonly Color WarnFg   = Color.FromArgb(148, 98, 18);
        private static readonly Color TextSec  = Color.FromArgb(92, 102, 128);

        public RemoteShellForm(AppSettings settings)
        {
            _settings = settings;
            Build();
        }

        private void Build()
        {
            Text = "Remote PowerShell - " + _settings.TargetIp;
            try { if (BrandHelper.AppIcon != null) Icon = BrandHelper.AppIcon; } catch { }
            Size = new Size(760, 560);
            MinimumSize = new Size(560, 420);
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Bg;
            Font = new Font("Segoe UI", 9f);

            var head = new Label
            {
                Dock = DockStyle.Top, Height = 46, BackColor = WarnBg, ForeColor = WarnFg,
                Padding = new Padding(12, 6, 12, 6), Font = new Font("Segoe UI", 8.5f),
                Text = "⚠  Commands run on the REMOTE machine (" + _settings.TargetIp + ") as " +
                       (_settings.Username ?? "the connected account") + ", via WMI + SMB (no WinRM). " +
                       "Use the read-only commands the AI suggests (Get-*, Get-CimInstance, Get-WinEvent). " +
                       "EDR/AV may flag remote WMI process creation."
            };
            Controls.Add(head);

            var lblCmd = new Label
            {
                Dock = DockStyle.Top, Height = 20, ForeColor = TextSec, Padding = new Padding(12, 4, 12, 0),
                Text = "Command (Ctrl+Enter to run):"
            };

            _cmd = new TextBox
            {
                Dock = DockStyle.Top, Height = 60, Multiline = true, AcceptsReturn = true,
                Font = new Font("Consolas", 9.5f), ScrollBars = ScrollBars.Vertical
            };
            _cmd.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.Control && e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; RunCmd(); }
            };

            _bar = new Panel { Dock = DockStyle.Top, Height = 40 };
            _run = new Button
            {
                Text = "▶  Run", Location = new Point(12, 6), Size = new Size(100, 28),
                BackColor = Accent, ForeColor = Color.White, FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand
            };
            _run.FlatAppearance.BorderSize = 0;
            _run.Click += delegate { RunCmd(); };

            _btnCopy = LightBtn("Copy all", 84);  _btnCopy.Click  += delegate { CopyAll(); };
            _btnClear = LightBtn("Clear", 66);     _btnClear.Click += delegate { ClearOut(); };

            _status = new Label
            {
                AutoSize = false, AutoEllipsis = true, Location = new Point(120, 12), Height = 18, Width = 200,
                ForeColor = TextSec, Text = "Connecting..."
            };
            _bar.Controls.Add(_run); _bar.Controls.Add(_status); _bar.Controls.Add(_btnCopy); _bar.Controls.Add(_btnClear);
            _bar.Resize += delegate { LayoutBar(); };
            var bar = _bar;

            _out = new TextBox
            {
                Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, Font = new Font("Consolas", 9f),
                ScrollBars = ScrollBars.Both, WordWrap = false, BackColor = Color.FromArgb(248, 249, 252)
            };

            // Docked controls lay out in reverse add-order per edge: add the Fill first, then
            // the Top bars from bottom to top, so the final stack is head / lblCmd / cmd / bar / out.
            // (Do NOT call BringToFront here - it reorders the z-order and scrambles the layout.)
            Controls.Add(_out);
            Controls.Add(bar);
            Controls.Add(_cmd);
            Controls.Add(lblCmd);
            Controls.Add(head);

            Shown += delegate { LayoutBar(); Connect(); };
        }

        private void Connect()
        {
            try
            {
                SmbHelper.Connect(_settings.TargetIp, _settings.Username, _settings.Password);
                _scope = SmbHelper.GetWmiScope(_settings.TargetIp, _settings.Username, _settings.Password);
                _status.Text = "Connected. Type a command and press Run.";
                _run.Enabled = true;
                _cmd.Focus();
            }
            catch (Exception ex)
            {
                _status.Text = "Connect failed: " + ex.Message;
                _run.Enabled = false;
            }
        }

        private void RunCmd()
        {
            if (_busy || _scope == null) return;
            string command = _cmd.Text.Trim();
            if (command.Length == 0) return;

            _cmd.Clear();   // free the input line for the next command (it's echoed below)
            _busy = true; _run.Enabled = false;
            _status.Text = "Running on " + _settings.TargetIp + " (up to 90 s)...";
            AppendOut("PS> " + command);

            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                bool ok;
                string result;
                try { result = RemoteExec.Run(_scope, _settings.TargetIp, command, 90, out ok); }
                catch (Exception ex) { ok = false; result = "Error: " + ex.Message; }

                BeginInvoke(new Action(delegate
                {
                    AppendOut(result);
                    AppendOut("");
                    _status.Text = ok ? "Done." : "Failed.";
                    _busy = false; _run.Enabled = true; _cmd.Focus();
                }));
            });
        }

        private void AppendOut(string text)
        {
            _out.AppendText((text ?? "") + "\r\n");
        }

        private Button LightBtn(string text, int w)
        {
            var b = new Button
            {
                Text = text, Size = new Size(w, 28),
                BackColor = Color.FromArgb(246, 248, 250), ForeColor = Color.FromArgb(60, 66, 82),
                FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand, Font = new Font("Segoe UI", 8.5f)
            };
            b.FlatAppearance.BorderColor = Color.FromArgb(210, 215, 224);
            return b;
        }

        // Position Copy all / Clear at the right of the bar; the status label fills the gap.
        private void LayoutBar()
        {
            if (_bar == null || _btnClear == null || _btnCopy == null) return;
            int r = _bar.Width - 12;
            _btnClear.Location = new Point(r - _btnClear.Width, 6);
            _btnCopy.Location  = new Point(_btnClear.Left - _btnCopy.Width - 8, 6);
            if (_status != null) _status.Width = Math.Max(60, _btnCopy.Left - _status.Left - 10);
        }

        private void CopyAll()
        {
            try
            {
                if (_out.TextLength > 0) { Clipboard.SetText(_out.Text); _status.Text = "Copied all output to clipboard."; }
                else _status.Text = "Nothing to copy.";
            }
            catch (Exception ex) { _status.Text = "Copy failed: " + ex.Message; }
        }

        private void ClearOut()
        {
            _out.Clear();
            _status.Text = "Cleared.";
            _cmd.Focus();
        }
    }
}
