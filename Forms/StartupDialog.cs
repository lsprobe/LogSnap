using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using ITDiagnosticsTool.Helpers;
using ITDiagnosticsTool.Models;

namespace ITDiagnosticsTool.Forms
{
    public class StartupDialog : Form
    {
        public CollectionMode SelectedMode { get; private set; }
        public AppSettings Settings { get; private set; }

        private Panel _cardNetwork;
        private Panel _cardLocal;
        private Label _lblTitle;
        private Label _lblSubtitle;

        // Card labels populated in ApplyLocalization
        private Label _lblNetTitle, _lblNetDesc;
        private Label _lblLocTitle, _lblLocDesc;
        private Button _btnNetSel, _btnLocSel;

        // ── Colors matching MainForm ──────────────────────────────────────────
        private static readonly Color BgPage     = Color.FromArgb(246, 248, 250);
        private static readonly Color BgHeader   = Color.White;
        private static readonly Color BgCard     = Color.White;
        private static readonly Color BorderClr  = Color.FromArgb(218, 222, 232);
        private static readonly Color TextPri    = Color.FromArgb(20, 26, 48);
        private static readonly Color TextSec    = Color.FromArgb(92, 102, 128);
        private static readonly Color AccBlue    = Color.FromArgb(0, 120, 212);
        private static readonly Color AccGreen   = Color.FromArgb(0, 138, 55);
        private static readonly Color AccBlueLt  = Color.FromArgb(230, 242, 255);
        private static readonly Color AccGreenLt = Color.FromArgb(225, 248, 230);

        public StartupDialog()
        {
            InitializeComponent();
            ApplyLocalization();
        }

        private void InitializeComponent()
        {
            Text = BrandHelper.AppTitle;
            if (BrandHelper.AppIcon != null) Icon = BrandHelper.AppIcon;
            Size = new Size(560, 400);
            MinimumSize = new Size(560, 400);
            MaximumSize = new Size(560, 400);
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = BgPage;
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedSingle;

            // ── Header strip ──────────────────────────────────────────────────
            var header = new Panel
            {
                Dock = DockStyle.Top, Height = 72, BackColor = BgHeader
            };
            header.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var p = new Pen(BorderClr))
                    e.Graphics.DrawLine(p, 0, header.Height - 1, header.Width, header.Height - 1);
            };

            // Logo mark
            if (BrandHelper.LogoMark != null)
            {
                var ico = new PictureBox
                {
                    Size = new Size(44, 44),
                    Location = new Point(20, 14),
                    SizeMode = PictureBoxSizeMode.Zoom,
                    Image = BrandHelper.LogoMark,
                    BackColor = Color.Transparent
                };
                header.Controls.Add(ico);
            }
            else
            {
                var ico = new Label
                {
                    AutoSize = false, Size = new Size(44, 44),
                    Location = new Point(20, 14),
                    ForeColor = AccBlue,
                    Font = new Font("Segoe UI", 20f),
                    Text = "▣", TextAlign = ContentAlignment.MiddleCenter
                };
                header.Controls.Add(ico);
            }

            _lblTitle = new Label
            {
                AutoSize = true,
                Location = new Point(70, 16),
                ForeColor = TextPri,
                Font = new Font("Segoe UI", 13f, FontStyle.Bold)
            };
            _lblSubtitle = new Label
            {
                AutoSize = true,
                Location = new Point(71, 42),
                ForeColor = TextSec,
                Font = new Font("Segoe UI", 8.5f)
            };
            header.Controls.AddRange(new Control[] { _lblTitle, _lblSubtitle });

            // ── Card area ─────────────────────────────────────────────────────
            _cardNetwork = BuildCard(AccBlueLt, AccBlue, "◈", CollectionMode.Network);
            _cardLocal   = BuildCard(AccGreenLt, AccGreen, "▣", CollectionMode.Local);

            _cardNetwork.Location = new Point(24, 92);
            _cardLocal.Location   = new Point(284, 92);

            // ── Footer hint ───────────────────────────────────────────────────
            var footer = new Label
            {
                AutoSize = false, Size = new Size(520, 30),
                Location = new Point(20, 340),
                ForeColor = Color.FromArgb(160, 168, 190),
                Font = new Font("Segoe UI", 8f),
                TextAlign = ContentAlignment.MiddleCenter,
                Text = BrandHelper.AppTitle
            };

            Controls.AddRange(new Control[] { header, _cardNetwork, _cardLocal, footer });
        }

        private Panel BuildCard(Color cardBg, Color accentClr, string icon, CollectionMode mode)
        {
            var card = new BorderPanel { Size = new Size(248, 220), BackColor = cardBg };

            // Icon circle
            var iconLbl = new Label
            {
                AutoSize = false, Size = new Size(44, 44),
                Location = new Point(16, 18),
                ForeColor = accentClr,
                Font = new Font("Segoe UI", 20f),
                Text = icon, TextAlign = ContentAlignment.MiddleCenter,
                BackColor = Color.Transparent
            };

            var titleLbl = new Label
            {
                AutoSize = true, Location = new Point(16, 72),
                ForeColor = TextPri,
                Font = new Font("Segoe UI", 11f, FontStyle.Bold)
            };
            var descLbl = new Label
            {
                AutoSize = false, Size = new Size(216, 70),
                Location = new Point(16, 100),
                ForeColor = TextSec,
                Font = new Font("Segoe UI", 8.5f)
            };

            var selBtn = new Button
            {
                Size = new Size(216, 30),
                Location = new Point(16, 178),
                BackColor = accentClr,
                ForeColor = Color.White,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 8.5f, FontStyle.Bold),
                Cursor = Cursors.Hand
            };
            selBtn.FlatAppearance.BorderSize = 0;
            selBtn.Click += delegate { SelectMode(mode); };

            // Whole-card click
            Action click = delegate { SelectMode(mode); };
            card.Click += delegate { click(); };
            foreach (Control c in new Control[] { iconLbl, titleLbl, descLbl })
                c.Click += delegate { click(); };

            card.Controls.AddRange(new Control[] { iconLbl, titleLbl, descLbl, selBtn });

            if (mode == CollectionMode.Network)
            {
                _lblNetTitle = titleLbl;
                _lblNetDesc  = descLbl;
                _btnNetSel   = selBtn;
            }
            else
            {
                _lblLocTitle = titleLbl;
                _lblLocDesc  = descLbl;
                _btnLocSel   = selBtn;
            }
            return card;
        }

        private void ApplyLocalization()
        {
            _lblTitle.Text    = BrandHelper.AppName;
            _lblSubtitle.Text = BrandHelper.Tagline;

            if (_lblNetTitle != null) _lblNetTitle.Text = "Network";
            if (_lblNetDesc  != null) _lblNetDesc.Text  = "Connect to a remote computer by IP address (SMB / WMI)";
            if (_btnNetSel   != null) _btnNetSel.Text   = "Select  →";

            if (_lblLocTitle != null) _lblLocTitle.Text = "Local";
            if (_lblLocDesc  != null) _lblLocDesc.Text  = "Scan this computer – no network connection required";
            if (_btnLocSel   != null) _btnLocSel.Text   = "Select  →";
        }

        private void SelectMode(CollectionMode mode)
        {
            SelectedMode = mode;
            Settings = new AppSettings { Mode = mode };
            DialogResult = DialogResult.OK;
            Close();
        }

        // ── BorderPanel: draws thin card border ───────────────────────────────
        private class BorderPanel : Panel
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                using (var p = new Pen(Color.FromArgb(200, 210, 228)))
                    e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
            }
        }
    }
}
