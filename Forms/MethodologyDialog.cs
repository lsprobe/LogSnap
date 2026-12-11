using System;
using System.Drawing;
using System.Windows.Forms;
using ITDiagnosticsTool.Helpers;

namespace ITDiagnosticsTool.Forms
{
    // Opened by the hidden 4-click gesture on a section title. Shows how that
    // section's data is collected: source, the actual query/API, and a PowerShell
    // equivalent the audience can run to verify.
    public class MethodologyDialog : Form
    {
        private static readonly Color BgPage    = Color.FromArgb(246, 248, 250);
        private static readonly Color BgCard    = Color.White;
        private static readonly Color BorderClr = Color.FromArgb(218, 222, 232);
        private static readonly Color TextPri   = Color.FromArgb(20, 26, 48);
        private static readonly Color TextSec   = Color.FromArgb(92, 102, 128);
        private static readonly Color AccBlue   = Color.FromArgb(0, 120, 212);
        private static readonly Color CodeBg    = Color.FromArgb(244, 246, 249);

        public MethodologyDialog(MethodologyEntry entry)
        {
            Text = "How this is collected";
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = BgPage;
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            ClientSize = new Size(600, 552);

            // ── Header ────────────────────────────────────────────────────────
            var header = new Panel { Dock = DockStyle.Top, Height = 58, BackColor = BgCard };
            header.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var p = new Pen(BorderClr))
                    e.Graphics.DrawLine(p, 0, header.Height - 1, header.Width, header.Height - 1);
            };
            header.Controls.Add(new Label
            {
                AutoSize = false, Size = new Size(36, 36), Location = new Point(18, 11),
                ForeColor = AccBlue, Font = new Font("Segoe UI", 16f),
                Text = "ⓘ", TextAlign = ContentAlignment.MiddleCenter
            });
            header.Controls.Add(new Label
            {
                AutoSize = true, Location = new Point(60, 11),
                ForeColor = TextPri, Font = new Font("Segoe UI", 11f, FontStyle.Bold),
                Text = "How this is collected"
            });
            header.Controls.Add(new Label
            {
                AutoSize = true, Location = new Point(61, 34),
                ForeColor = TextSec, Font = new Font("Segoe UI", 8.5f),
                Text = entry.Title
            });
            Controls.Add(header);

            int y = 74;

            // ── Data source ───────────────────────────────────────────────────
            y = SectionLabel("Data source", y);
            var src = new Label
            {
                AutoSize = false, Size = new Size(560, 66), Location = new Point(20, y),
                ForeColor = TextPri, Font = new Font("Segoe UI", 9f), Text = entry.Source
            };
            Controls.Add(src);
            y += 74;

            // ── Query / API ───────────────────────────────────────────────────
            y = SectionLabel("Query / API", y);
            AddCode(entry.Query, ref y, 66);

            // ── PowerShell ────────────────────────────────────────────────────
            int psLabelY = y;
            SectionLabel("PowerShell equivalent (run it yourself to verify)", psLabelY);
            var copyBtn = new Button
            {
                Text = "Copy", Size = new Size(70, 24), Location = new Point(510, psLabelY - 2),
                BackColor = BgCard, ForeColor = TextSec, FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5f), Cursor = Cursors.Hand
            };
            copyBtn.FlatAppearance.BorderColor = BorderClr;
            string psText = entry.PowerShell ?? "";
            copyBtn.Click += delegate
            {
                try { if (psText.Length > 0) Clipboard.SetText(psText); copyBtn.Text = "Copied"; }
                catch { }
            };
            Controls.Add(copyBtn);
            y += 26;
            AddCode(entry.PowerShell, ref y, 92);

            // ── Close ─────────────────────────────────────────────────────────
            var close = new Button
            {
                Text = "Close", Size = new Size(110, 32), Location = new Point(470, ClientSize.Height - 44),
                BackColor = AccBlue, ForeColor = Color.White, FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold), Cursor = Cursors.Hand,
                DialogResult = DialogResult.OK
            };
            close.FlatAppearance.BorderSize = 0;
            Controls.Add(close);
            AcceptButton = close;
            CancelButton = close;
        }

        private int SectionLabel(string text, int y)
        {
            Controls.Add(new Label
            {
                AutoSize = true, Location = new Point(20, y),
                ForeColor = AccBlue, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold), Text = text
            });
            return y + 22;
        }

        private void AddCode(string code, ref int y, int height)
        {
            var box = new TextBox
            {
                Location = new Point(20, y), Size = new Size(560, height),
                Multiline = true, ReadOnly = true, WordWrap = false,
                ScrollBars = ScrollBars.Vertical,
                BackColor = CodeBg, ForeColor = TextPri, BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Consolas", 9f),
                Text = (code ?? "").Replace("\n", "\r\n")
            };
            Controls.Add(box);
            y += height + 12;
        }
    }
}
