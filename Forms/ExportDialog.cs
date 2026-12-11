using System;
using System.Drawing;
using System.Windows.Forms;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Forms
{
    public class ExportDialog : Form
    {
        public int EventLogHours { get; private set; }
        public int WerCount { get; private set; }
        public int ReliabilityDays { get; private set; }
        public bool ExportFull { get; private set; }
        public bool ExportPerformance { get; private set; }

        private ComboBox _cmbHours;
        private ComboBox _cmbWer;
        private ComboBox _cmbRel;
        private CheckBox _chkFull;
        private CheckBox _chkPerf;

        // ── Colors matching MainForm ──────────────────────────────────────────
        private static readonly Color BgPage    = Color.FromArgb(246, 248, 250);
        private static readonly Color BgCard    = Color.White;
        private static readonly Color BorderClr = Color.FromArgb(218, 222, 232);
        private static readonly Color TextPri   = Color.FromArgb(20, 26, 48);
        private static readonly Color TextSec   = Color.FromArgb(92, 102, 128);
        private static readonly Color AccBlue   = Color.FromArgb(0, 120, 212);

        public ExportDialog(AppSettings current)
        {
            EventLogHours = current.EventLogHours;
            WerCount      = current.WerReportCount;
            ReliabilityDays = current.ReliabilityDays;
            InitializeComponent();
        }

        private void InitializeComponent()
        {
            Text = Localization.T("exp.title");
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = BgPage;
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            ClientSize = new Size(432, 446);

            // ── Header ────────────────────────────────────────────────────────
            var header = new Panel { Dock = DockStyle.Top, Height = 58, BackColor = BgCard };
            header.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var p = new Pen(BorderClr))
                    e.Graphics.DrawLine(p, 0, header.Height - 1, header.Width, header.Height - 1);
            };
            var hIco = new Label
            {
                AutoSize = false, Size = new Size(36, 36), Location = new Point(16, 11),
                ForeColor = AccBlue, Font = new Font("Segoe UI", 16f),
                Text = "▤", TextAlign = ContentAlignment.MiddleCenter
            };
            var hTitle = new Label
            {
                AutoSize = true, Location = new Point(58, 12),
                ForeColor = TextPri, Font = new Font("Segoe UI", 11f, FontStyle.Bold),
                Text = Localization.T("exp.title")
            };
            var hSub = new Label
            {
                AutoSize = true, Location = new Point(59, 35),
                ForeColor = TextSec, Font = new Font("Segoe UI", 8f),
                Text = "Select export parameters"
            };
            header.Controls.AddRange(new Control[] { hIco, hTitle, hSub });
            Controls.Add(header);

            // ── Body card ─────────────────────────────────────────────────────
            var card = new Panel
            {
                Location = new Point(16, 74), Size = new Size(400, 244),
                BackColor = BgCard
            };
            card.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var p = new Pen(BorderClr))
                    e.Graphics.DrawRectangle(p, 0, 0, card.Width - 1, card.Height - 1);
            };

            int y = 16;
            AddFieldRow(card, Localization.T("exp.log_period"), ref y, out _cmbHours,
                new string[] { "24h", "48h", "72h" },
                EventLogHours == 24 ? 0 : EventLogHours == 72 ? 2 : 1);

            AddSep(card, y); y += 10;

            AddFieldRow(card, Localization.T("exp.wer_count"), ref y, out _cmbWer,
                new string[] { "5", "10", Localization.T("exp.all") },
                WerCount == 5 ? 0 : WerCount == 0 ? 2 : 1);

            AddSep(card, y); y += 10;

            string days = Localization.T("exp.days");
            AddFieldRow(card, Localization.T("exp.rel_period"), ref y, out _cmbRel,
                new string[] { "7 " + days, "14 " + days, "30 " + days },
                ReliabilityDays == 7 ? 0 : ReliabilityDays == 30 ? 2 : 1);

            Controls.Add(card);

            // ── Which reports ─────────────────────────────────────────────────
            _chkFull = new CheckBox
            {
                Location = new Point(16, 330), Size = new Size(400, 22), Checked = true,
                ForeColor = TextPri, Font = new Font("Segoe UI", 9f),
                Text = Localization.T("exp.full")
            };
            _chkPerf = new CheckBox
            {
                Location = new Point(16, 356), Size = new Size(400, 22), Checked = true,
                ForeColor = TextPri, Font = new Font("Segoe UI", 9f),
                Text = Localization.T("exp.perf")
            };
            Controls.AddRange(new Control[] { _chkFull, _chkPerf });

            // ── Buttons ───────────────────────────────────────────────────────
            var btnOk = new Button
            {
                Text = Localization.T("btn.ok"),
                Size = new Size(196, 34),
                Location = new Point(16, 396),
                BackColor = AccBlue, ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            btnOk.FlatAppearance.BorderSize = 0;
            btnOk.Click += BtnOk_Click;

            var btnCancel = new Button
            {
                Text = Localization.T("btn.cancel"),
                Size = new Size(196, 34),
                Location = new Point(220, 396),
                BackColor = BgCard, ForeColor = TextSec,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9f),
                Cursor = Cursors.Hand,
                DialogResult = DialogResult.Cancel
            };
            btnCancel.FlatAppearance.BorderColor = BorderClr;

            Controls.AddRange(new Control[] { btnOk, btnCancel });
            AcceptButton = btnOk;
            CancelButton = btnCancel;
        }

        private void AddFieldRow(Panel parent, string label, ref int y,
            out ComboBox cmb, string[] items, int selected)
        {
            var lbl = new Label
            {
                AutoSize = false, Size = new Size(368, 18),
                Location = new Point(16, y),
                ForeColor = TextSec, Font = new Font("Segoe UI", 8.5f), Text = label
            };
            parent.Controls.Add(lbl);
            y += 22;

            cmb = new ComboBox
            {
                Location = new Point(16, y), Size = new Size(368, 26),
                DropDownStyle = ComboBoxStyle.DropDownList,
                BackColor = Color.White, ForeColor = TextPri,
                FlatStyle = FlatStyle.Flat
            };
            cmb.Items.AddRange(items);
            cmb.SelectedIndex = selected;
            parent.Controls.Add(cmb);
            y += 34;
        }

        private void AddSep(Panel parent, int y)
        {
            parent.Controls.Add(new Panel
            {
                Location = new Point(16, y), Size = new Size(368, 1),
                BackColor = Color.FromArgb(232, 236, 244)
            });
        }

        private void BtnOk_Click(object sender, EventArgs e)
        {
            EventLogHours   = _cmbHours.SelectedIndex == 0 ? 24 : _cmbHours.SelectedIndex == 2 ? 72 : 48;
            WerCount        = _cmbWer.SelectedIndex == 0 ? 5  : _cmbWer.SelectedIndex == 2 ? 0  : 10;
            ReliabilityDays = _cmbRel.SelectedIndex == 0 ? 7  : _cmbRel.SelectedIndex == 2 ? 30 : 14;
            ExportFull = _chkFull.Checked;
            ExportPerformance = _chkPerf.Checked;
            if (!ExportFull && !ExportPerformance)
            {
                MessageBox.Show("Select at least one report to export.", Localization.T("exp.title"),
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
