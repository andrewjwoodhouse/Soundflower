using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace SoundflowerSetup
{
    internal sealed class SetupForm : Form
    {
        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HTCAPTION = 0x2;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        private const int DWMWCP_ROUND = 2;

        private static readonly Color BgWindow = Color.FromArgb(21, 23, 28);
        private static readonly Color BgHeader = Color.FromArgb(25, 28, 35);
        private static readonly Color BgSurface = Color.FromArgb(30, 34, 43);
        private static readonly Color BgInput = Color.FromArgb(14, 16, 21);
        private static readonly Color BorderSubtle = Color.FromArgb(46, 52, 66);
        private static readonly Color TextPrimary = Color.FromArgb(232, 237, 245);
        private static readonly Color TextSecondary = Color.FromArgb(144, 154, 174);
        private static readonly Color AccentTeal = Color.FromArgb(68, 188, 182);
        private static readonly Color AccentTealHover = Color.FromArgb(84, 206, 200);
        private static readonly Color DangerRed = Color.FromArgb(210, 74, 78);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private readonly bool _uninstallMode;
        private readonly TextBox _txtPath;
        private readonly Button _btnBrowse;
        private readonly CheckBox _chkStartMenu;
        private readonly CheckBox _chkDesktop;
        private readonly CheckBox _chkAutoStart;
        private readonly CheckBox _chkLaunch;
        private readonly Label _lblStatus;
        private readonly Panel _progressTrack;
        private readonly Panel _progressFill;
        private readonly Button _btnPrimary;
        private readonly Button _btnSecondary;
        private readonly Button _btnCloseHeader;

        private bool _completed;
        private bool _busy;

        public SetupForm(bool uninstallMode)
        {
            _uninstallMode = uninstallMode;

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(480, uninstallMode ? 248 : 356);
            BackColor = BgWindow;
            ForeColor = TextPrimary;
            DoubleBuffered = true;
            Text = uninstallMode ? "Uninstall Soundflower" : "Soundflower Setup";
            try
            {
                if (!string.IsNullOrWhiteSpace(Environment.ProcessPath))
                {
                    Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath);
                }
            }
            catch
            {
            }

            _btnCloseHeader = new Button
            {
                Text = "\u00D7",
                FlatStyle = FlatStyle.Flat,
                ForeColor = TextSecondary,
                BackColor = BgHeader,
                Font = new Font("Segoe UI", 11f, FontStyle.Regular),
                Bounds = new Rectangle(ClientSize.Width - 36, 4, 30, 26),
                Cursor = Cursors.Hand,
                TabStop = false
            };
            _btnCloseHeader.FlatAppearance.BorderSize = 0;
            _btnCloseHeader.FlatAppearance.MouseOverBackColor = Color.FromArgb(145, 44, 48);
            _btnCloseHeader.Click += (_, _) => { if (!_busy) Close(); };
            Controls.Add(_btnCloseHeader);

            int y = 78;

            var lblDesc = new Label
            {
                Location = new Point(24, y),
                Size = new Size(432, 34),
                Font = new Font("Segoe UI", 9.2f),
                ForeColor = TextSecondary,
                BackColor = BgWindow,
                Text = uninstallMode
                    ? $"Remove Soundflower {InstallerEngine.AppVersion}, its shortcuts, and Windows startup entry from this computer."
                    : "Choose where to install Soundflower. Administrator access is used to install cleanly into Program Files."
            };
            Controls.Add(lblDesc);
            y += 42;

            var lblLocTitle = new Label
            {
                Location = new Point(24, y),
                Size = new Size(200, 18),
                Font = new Font("Segoe UI Semibold", 8.6f),
                ForeColor = TextPrimary,
                BackColor = BgWindow,
                Text = uninstallMode ? "Installed Location" : "Install Location"
            };
            Controls.Add(lblLocTitle);
            y += 22;

            _txtPath = new TextBox
            {
                Location = new Point(24, y),
                Size = new Size(uninstallMode ? 432 : 344, 26),
                BackColor = BgInput,
                ForeColor = TextPrimary,
                BorderStyle = BorderStyle.FixedSingle,
                Font = new Font("Segoe UI", 9.3f),
                Text = InstallerEngine.GetInstalledDirectoryOrDefault(),
                ReadOnly = uninstallMode
            };
            Controls.Add(_txtPath);

            _btnBrowse = new Button
            {
                Location = new Point(376, y - 1),
                Size = new Size(80, 27),
                Text = "Browse...",
                FlatStyle = FlatStyle.Flat,
                BackColor = BgSurface,
                ForeColor = TextPrimary,
                Font = new Font("Segoe UI", 8.8f),
                Cursor = Cursors.Hand,
                Visible = !uninstallMode
            };
            _btnBrowse.FlatAppearance.BorderColor = BorderSubtle;
            _btnBrowse.FlatAppearance.MouseOverBackColor = Color.FromArgb(42, 48, 60);
            _btnBrowse.Click += OnBrowseClick;
            Controls.Add(_btnBrowse);
            y += 38;

            _chkStartMenu = CreateCheckBox("Create Start Menu shortcut", 24, y, true, !uninstallMode);
            y += 24;
            _chkDesktop = CreateCheckBox("Create Desktop shortcut", 24, y, true, !uninstallMode);
            y += 24;
            _chkAutoStart = CreateCheckBox("Start Soundflower automatically when Windows starts", 24, y, false, !uninstallMode);
            y += 24;
            _chkLaunch = CreateCheckBox("Launch Soundflower after installation", 24, y, true, !uninstallMode);

            if (!uninstallMode)
            {
                Controls.AddRange([_chkStartMenu, _chkDesktop, _chkAutoStart, _chkLaunch]);
                y += 34;
            }
            else
            {
                y = 176;
            }

            _lblStatus = new Label
            {
                Location = new Point(24, y),
                Size = new Size(432, 18),
                Font = new Font("Segoe UI", 8.5f),
                ForeColor = TextSecondary,
                BackColor = BgWindow,
                Text = uninstallMode ? "Ready to uninstall." : "Ready to install."
            };
            Controls.Add(_lblStatus);

            _progressTrack = new Panel
            {
                Location = new Point(24, y + 21),
                Size = new Size(432, 6),
                BackColor = BgInput
            };
            _progressFill = new Panel
            {
                Location = Point.Empty,
                Size = new Size(0, 6),
                BackColor = uninstallMode ? DangerRed : AccentTeal
            };
            _progressTrack.Controls.Add(_progressFill);
            Controls.Add(_progressTrack);

            int btnY = ClientSize.Height - 46;

            _btnSecondary = new Button
            {
                Location = new Point(268, btnY),
                Size = new Size(88, 30),
                Text = "Cancel",
                FlatStyle = FlatStyle.Flat,
                BackColor = BgSurface,
                ForeColor = TextPrimary,
                Font = new Font("Segoe UI", 9f),
                Cursor = Cursors.Hand
            };
            _btnSecondary.FlatAppearance.BorderColor = BorderSubtle;
            _btnSecondary.FlatAppearance.MouseOverBackColor = Color.FromArgb(42, 48, 60);
            _btnSecondary.Click += (_, _) => { if (!_busy) Close(); };
            Controls.Add(_btnSecondary);

            _btnPrimary = new Button
            {
                Location = new Point(364, btnY),
                Size = new Size(92, 30),
                Text = uninstallMode ? "Uninstall" : "Install",
                FlatStyle = FlatStyle.Flat,
                BackColor = uninstallMode ? DangerRed : AccentTeal,
                ForeColor = uninstallMode ? Color.White : Color.FromArgb(12, 18, 22),
                Font = new Font("Segoe UI Semibold", 9.2f),
                Cursor = Cursors.Hand
            };
            _btnPrimary.FlatAppearance.BorderSize = 0;
            _btnPrimary.FlatAppearance.MouseOverBackColor = uninstallMode ? Color.FromArgb(228, 88, 92) : AccentTealHover;
            _btnPrimary.Click += OnPrimaryClick;
            Controls.Add(_btnPrimary);

            AcceptButton = _btnPrimary;
            CancelButton = _btnSecondary;
        }

        private static CheckBox CreateCheckBox(string text, int x, int y, bool isChecked, bool visible)
        {
            return new CheckBox
            {
                Location = new Point(x, y),
                Size = new Size(432, 22),
                Text = text,
                Checked = isChecked,
                Visible = visible,
                ForeColor = TextPrimary,
                BackColor = BgWindow,
                Font = new Font("Segoe UI", 8.9f),
                Cursor = Cursors.Hand
            };
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int dark = 1;
                DwmSetWindowAttribute(Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
                int round = DWMWCP_ROUND;
                DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
            }
            catch
            {
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            // Header bar
            using (var headerBrush = new SolidBrush(BgHeader))
            {
                g.FillRectangle(headerBrush, 0, 0, ClientSize.Width, 64);
            }

            // Crisp vector speaker emblem
            DrawEmblem(g, new RectangleF(22, 15, 34, 34));

            using (var titleFont = new Font("Segoe UI Semibold", 12.5f))
            using (var subFont = new Font("Segoe UI", 8.3f))
            using (var titleBrush = new SolidBrush(TextPrimary))
            using (var subBrush = new SolidBrush(TextSecondary))
            {
                g.DrawString(
                    _uninstallMode ? "Uninstall Soundflower" : "Soundflower Setup",
                    titleFont,
                    titleBrush,
                    66f,
                    14f);

                g.DrawString(
                    $"Windows Audio Control  \u2022  v{InstallerEngine.AppVersion}",
                    subFont,
                    subBrush,
                    67f,
                    37f);
            }

            using var dividerPen = new Pen(BorderSubtle, 1f);
            g.DrawLine(dividerPen, 0, 64, ClientSize.Width, 64);
            g.DrawRectangle(dividerPen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        private static void DrawEmblem(Graphics g, RectangleF rect)
        {
            using var bgBrush = new SolidBrush(Color.FromArgb(18, 22, 29));
            using var ringPen = new Pen(AccentTeal, 1.6f);
            g.FillEllipse(bgBrush, rect);
            g.DrawEllipse(ringPen, rect);

            float cx = rect.X + rect.Width * 0.5f;
            float cy = rect.Y + rect.Height * 0.5f;
            float s = rect.Width * 0.56f;

            using var spkBrush = new SolidBrush(TextPrimary);
            using var wavePen = new Pen(AccentTeal, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round };

            PointF[] cone =
            [
                new PointF(cx - s * 0.36f, cy - s * 0.16f),
                new PointF(cx - s * 0.15f, cy - s * 0.16f),
                new PointF(cx + s * 0.05f, cy - s * 0.34f),
                new PointF(cx + s * 0.05f, cy + s * 0.34f),
                new PointF(cx - s * 0.15f, cy + s * 0.16f),
                new PointF(cx - s * 0.36f, cy + s * 0.16f)
            ];
            g.FillPolygon(spkBrush, cone);

            float r1 = s * 0.18f;
            float r2 = s * 0.31f;
            g.DrawArc(wavePen, cx + s * 0.01f, cy - r1, r1 * 2f, r1 * 2f, -48, 96);
            g.DrawArc(wavePen, cx - s * 0.02f, cy - r2, r2 * 2f, r2 * 2f, -48, 96);
        }

        private void OnBrowseClick(object? sender, EventArgs e)
        {
            using var dialog = new FolderBrowserDialog
            {
                Description = "Select Soundflower installation folder",
                UseDescriptionForTitle = true,
                SelectedPath = Directory.Exists(_txtPath.Text) ? _txtPath.Text : @"C:\Program Files"
            };

            if (dialog.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
            {
                string chosen = dialog.SelectedPath.TrimEnd('\\');
                if (!chosen.EndsWith("Soundflower", StringComparison.OrdinalIgnoreCase))
                {
                    chosen = Path.Combine(chosen, "Soundflower");
                }
                _txtPath.Text = chosen;
            }
        }

        private async void OnPrimaryClick(object? sender, EventArgs e)
        {
            if (_completed)
            {
                if (!_uninstallMode && _chkLaunch.Checked)
                {
                    InstallerEngine.LaunchInstalledApp(_txtPath.Text.Trim());
                }
                Close();
                return;
            }

            if (_busy) return;
            _busy = true;
            SetInputsEnabled(false);

            string installDir = _txtPath.Text.Trim();
            var options = new InstallOptions
            {
                InstallDirectory = installDir,
                CreateStartMenuShortcut = _chkStartMenu.Checked,
                CreateDesktopShortcut = _chkDesktop.Checked,
                StartWithWindows = _chkAutoStart.Checked,
                LaunchAfterInstall = _chkLaunch.Checked
            };

            try
            {
                await Task.Run(() =>
                {
                    if (_uninstallMode)
                    {
                        InstallerEngine.Uninstall(installDir, UpdateProgress);
                    }
                    else
                    {
                        InstallerEngine.Install(options, UpdateProgress);
                    }
                });

                _completed = true;
                _btnPrimary.Text = "Finish";
                _btnPrimary.BackColor = AccentTeal;
                _btnPrimary.ForeColor = Color.FromArgb(12, 18, 22);
                _btnPrimary.Enabled = true;
                _btnSecondary.Visible = false;
                _lblStatus.ForeColor = AccentTeal;
            }
            catch (Exception ex)
            {
                _lblStatus.ForeColor = DangerRed;
                _lblStatus.Text = $"Error: {ex.Message}";
                SetInputsEnabled(true);
            }
            finally
            {
                _busy = false;
            }
        }

        private void SetInputsEnabled(bool enabled)
        {
            _txtPath.Enabled = enabled && !_uninstallMode;
            _btnBrowse.Enabled = enabled;
            _chkStartMenu.Enabled = enabled;
            _chkDesktop.Enabled = enabled;
            _chkAutoStart.Enabled = enabled;
            _chkLaunch.Enabled = enabled;
            _btnPrimary.Enabled = enabled;
            _btnSecondary.Enabled = enabled;
        }

        private void UpdateProgress(int percent, string message)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                BeginInvoke(() => UpdateProgress(percent, message));
                return;
            }

            int clamped = Math.Clamp(percent, 0, 100);
            _progressFill.Width = (int)Math.Round(_progressTrack.Width * (clamped / 100.0));
            _lblStatus.Text = message;
        }
    }
}

