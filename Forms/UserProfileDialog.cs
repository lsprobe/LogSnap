using System;
using System.Collections.Generic;
using System.Drawing;
using System.Management;
using System.Windows.Forms;
using ITDiagnosticsTool.Helpers;

namespace ITDiagnosticsTool.Forms
{
    public class UserProfileDialog : Form
    {
        public string SelectedSid { get; private set; }
        public string SelectedUsername { get; private set; }

        private ListBox _list;
        private Button _btnOk;
        private Button _btnSkip;
        private Label _lblInfo;

        private static readonly Color Bg      = Color.FromArgb(30, 30, 30);
        private static readonly Color Fg      = Color.White;
        private static readonly Color SubFg   = Color.FromArgb(160, 160, 160);
        private static readonly Color ListBg  = Color.FromArgb(45, 45, 45);
        private static readonly Color AccBlue = Color.FromArgb(0, 120, 212);

        private struct ProfileEntry
        {
            public string Sid;
            public string Username;
            public string ProfilePath;
            public override string ToString()
            {
                return Username + "  (" + ProfilePath + ")";
            }
        }

        public UserProfileDialog(ManagementScope scope, string machineName)
        {
            InitializeComponent();
            LoadProfiles(scope, machineName);
        }

        private void InitializeComponent()
        {
            Text = "Select user profile";
            Size = new Size(520, 360);
            MinimumSize = new Size(520, 360);
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Bg;
            ForeColor = Fg;
            Font = new Font("Segoe UI", 9f);

            _lblInfo = new Label
            {
                AutoSize = false,
                Location = new Point(15, 15),
                Size = new Size(480, 40),
                ForeColor = SubFg,
                Text = "Choose which user the collected data belongs to.\n" +
                       "Once a profile is selected, HKCU data (programs, startup) is read from that user."
            };

            _list = new ListBox
            {
                Location = new Point(15, 60),
                Size = new Size(480, 200),
                BackColor = ListBg,
                ForeColor = Fg,
                BorderStyle = BorderStyle.None,
                Font = new Font("Segoe UI", 9.5f),
                SelectionMode = SelectionMode.One
            };

            _btnOk = new Button
            {
                Text = "Select",
                Location = new Point(180, 275),
                Size = new Size(120, 34),
                BackColor = AccBlue,
                ForeColor = Fg,
                FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold),
                Cursor = Cursors.Hand,
                Enabled = false
            };
            _btnOk.FlatAppearance.BorderSize = 0;
            _btnOk.Click += BtnOk_Click;

            _btnSkip = new Button
            {
                Text = "Skip",
                Location = new Point(315, 275),
                Size = new Size(100, 34),
                BackColor = Color.FromArgb(60, 60, 60),
                ForeColor = SubFg,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand
            };
            _btnSkip.FlatAppearance.BorderColor = Color.FromArgb(80, 80, 80);
            _btnSkip.Click += delegate { SelectedSid = null; DialogResult = DialogResult.Cancel; Close(); };

            _list.SelectedIndexChanged += delegate { _btnOk.Enabled = _list.SelectedIndex >= 0; };
            _list.DoubleClick += BtnOk_Click;

            Controls.AddRange(new Control[] { _lblInfo, _list, _btnOk, _btnSkip });
        }

        private void LoadProfiles(ManagementScope scope, string machineName)
        {
            var entries = new List<ProfileEntry>();

            try
            {
                using (var reg = new WmiRegistry(scope))
                {
                    string profileListKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";
                    string[] sids = reg.EnumKeys(WmiRegistry.HKLM, profileListKey);

                    foreach (string sid in sids)
                    {
                        // Skip system accounts
                        if (!sid.StartsWith("S-1-5-21")) continue;

                        string subKey = profileListKey + @"\" + sid;
                        string profilePath = reg.GetExpandedString(WmiRegistry.HKLM, subKey, "ProfileImagePath");
                        if (string.IsNullOrEmpty(profilePath))
                            profilePath = reg.GetString(WmiRegistry.HKLM, subKey, "ProfileImagePath");

                        if (string.IsNullOrEmpty(profilePath)) continue;

                        // Extract username from path (last component)
                        string username = profilePath;
                        int lastSlash = profilePath.LastIndexOf('\\');
                        if (lastSlash >= 0 && lastSlash < profilePath.Length - 1)
                            username = profilePath.Substring(lastSlash + 1);

                        // Try to resolve SID to DOMAIN\User
                        try
                        {
                            var sidObj = new System.Security.Principal.SecurityIdentifier(sid);
                            var acct = sidObj.Translate(typeof(System.Security.Principal.NTAccount));
                            username = acct.ToString() + "  [" + username + "]";
                        }
                        catch { }

                        entries.Add(new ProfileEntry
                        {
                            Sid = sid,
                            Username = username,
                            ProfilePath = profilePath
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Log("UserProfileDialog.LoadProfiles: " + ex.Message);
            }

            if (entries.Count == 0)
            {
                _list.Items.Add("(no profiles found or unable to read)");
                _lblInfo.Text = "Could not read user profiles. You can skip.";
            }
            else
            {
                foreach (var e in entries)
                    _list.Items.Add(e);

                // Auto-select if only one non-system profile
                if (entries.Count == 1)
                    _list.SelectedIndex = 0;
            }
        }

        private void BtnOk_Click(object sender, EventArgs e)
        {
            var selected = _list.SelectedItem as ProfileEntry?;
            // ListBox stores ProfileEntry as object via Add(e)
            if (_list.SelectedItem is ProfileEntry)
            {
                var entry = (ProfileEntry)_list.SelectedItem;
                SelectedSid      = entry.Sid;
                SelectedUsername = entry.Username;
                DialogResult = DialogResult.OK;
                Close();
            }
        }
    }
}
