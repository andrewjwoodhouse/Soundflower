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
        private readonly Label _lblDesc;
        private readonly Label _lblLocTitle;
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

        // Shared fonts disposed cleanly with the form
        private readonly Font _closeBtnFont = new("Segoe UI", 11f, FontStyle.Regular);
        private readonly Font _descFont = new("Segoe UI", 9.2f, FontStyle.Regular);
        private readonly Font _sectionFont = new("Segoe UI Semibold", 8.6f, FontStyle.Regular);
        private readonly Font _inputFont = new("Segoe UI", 9.3f, FontStyle.Regular);
        private readonly Font _browseFont = new("Segoe UI", 8.8f, FontStyle.Regular);
        private readonly Font _checkFont = new("Segoe UI", 8.9f, FontStyle.Regular);
        private readonly Font _statusFont = new("Segoe UI", 8.5f, FontStyle.Regular);
        private readonly Font _secondaryBtnFont = new("Segoe UI", 9f, FontStyle.Regular);
        private readonly Font _primaryBtnFont = new("Segoe UI Semibold", 9.2f, FontStyle.Regular);
        private readonly Font _headerTitleFont = new("Segoe UI Semibold", 12.5f, FontStyle.Regular);
        private readonly Font _headerSubFont = new("Segoe UI", 8.4f, FontStyle.Regular);

        private int _progressPercent;
        private bool _completed;
        private bool _busy;
        private bool _centeredOnce;

        private float DpiScale => DeviceDpi / 96f;
        private int S(float logicalPx) => (int)MathF.Round(logicalPx * DpiScale);
        private float Sf(float logicalPx) => logicalPx * DpiScale;

        public SetupForm(bool uninstallMode)
        {
            _uninstallMode = uninstallMode;

            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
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
                Font = _closeBtnFont,
                Cursor = Cursors.Hand,
                TabStop = false
            };
            _btnCloseHeader.FlatAppearance.BorderSize = 0;
            _btnCloseHeader.FlatAppearance.MouseOverBackColor = Color.FromArgb(145, 44, 48);
            _btnCloseHeader.Click += (_, _) => { if (!_busy) Close(); };
            Controls.Add(_btnCloseHeader);

            _lblDesc = new Label
            {
                Font = _descFont,
                ForeColor = TextSecondary,
                BackColor = BgWindow,
                Text = uninstallMode
                    ? $"Remove Soundflower {InstallerEngine.AppVersion}, its shortcuts, and Windows startup entry from this computer."
                    : "Choose where to install Soundflower. Administrator access is used to install cleanly into Program Files."
            };
            Controls.Add(_lblDesc);

            _lblLocTitle = new Label
            {
                Font = _sectionFont,
                ForeColor = TextPrimary,
                BackColor = BgWindow,
                Text = uninstallMode ? "Installed Location" : "Install Location"
            };
            Controls.Add(_lblLocTitle);

            _txtPath = new TextBox
            {
                BackColor = BgInput,
                ForeColor = TextPrimary,
                BorderStyle = BorderStyle.FixedSingle,
                Font = _inputFont,
                Text = InstallerEngine.GetInstalledDirectoryOrDefault(),
                ReadOnly = uninstallMode
            };
            Controls.Add(_txtPath);

            _btnBrowse = new Button
            {
                Text = "Browse...",
                FlatStyle = FlatStyle.Flat,
                BackColor = BgSurface,
                ForeColor = TextPrimary,
                Font = _browseFont,
                Cursor = Cursors.Hand,
                Visible = !uninstallMode
            };
            _btnBrowse.FlatAppearance.BorderColor = BorderSubtle;
            _btnBrowse.FlatAppearance.MouseOverBackColor = Color.FromArgb(42, 48, 60);
            _btnBrowse.Click += OnBrowseClick;
            Controls.Add(_btnBrowse);

            _chkStartMenu = CreateCheckBox("Create Start Menu shortcut", true, !uninstallMode);
            _chkDesktop = CreateCheckBox("Create Desktop shortcut", true, !uninstallMode);
            _chkAutoStart = CreateCheckBox("Start Soundflower automatically when Windows starts", false, !uninstallMode);
            _chkLaunch = CreateCheckBox("Launch Soundflower after installation", true, !uninstallMode);

            if (!uninstallMode)
            {
                Controls.AddRange([_chkStartMenu, _chkDesktop, _chkAutoStart, _chkLaunch]);
            }

            _lblStatus = new Label
            {
                Font = _statusFont,
                ForeColor = TextSecondary,
                BackColor = BgWindow,
                AutoEllipsis = true,
                Text = uninstallMode ? "Ready to uninstall." : "Ready to install."
            };
            Controls.Add(_lblStatus);

            _progressTrack = new Panel
            {
                BackColor = BgInput
            };
            _progressFill = new Panel
            {
                Location = Point.Empty,
                BackColor = uninstallMode ? DangerRed : AccentTeal
            };
            _progressTrack.Controls.Add(_progressFill);
            Controls.Add(_progressTrack);

            _btnSecondary = new Button
            {
                Text = "Cancel",
                FlatStyle = FlatStyle.Flat,
                BackColor = BgSurface,
                ForeColor = TextPrimary,
                Font = _secondaryBtnFont,
                Cursor = Cursors.Hand
            };
            _btnSecondary.FlatAppearance.BorderColor = BorderSubtle;
            _btnSecondary.FlatAppearance.MouseOverBackColor = Color.FromArgb(42, 48, 60);
            _btnSecondary.Click += (_, _) => { if (!_busy) Close(); };
            Controls.Add(_btnSecondary);

            _btnPrimary = new Button
            {
                Text = uninstallMode ? "Uninstall" : "Install",
                FlatStyle = FlatStyle.Flat,
                BackColor = uninstallMode ? DangerRed : AccentTeal,
                ForeColor = uninstallMode ? Color.White : Color.FromArgb(12, 18, 22),
                Font = _primaryBtnFont,
                Cursor = Cursors.Hand
            };
            _btnPrimary.FlatAppearance.BorderSize = 0;
            _btnPrimary.FlatAppearance.MouseOverBackColor = uninstallMode ? Color.FromArgb(228, 88, 92) : AccentTealHover;
            _btnPrimary.Click += OnPrimaryClick;
            Controls.Add(_btnPrimary);

            AcceptButton = _btnPrimary;
            CancelButton = _btnSecondary;

            ApplyDpiLayout();
        }

        private CheckBox CreateCheckBox(string text, bool isChecked, bool visible)
        {
            return new CheckBox
            {
                Text = text,
                Checked = isChecked,
                Visible = visible,
                AutoSize = false,
                AutoEllipsis = true,
                ForeColor = TextPrimary,
                BackColor = BgWindow,
                Font = _checkFont,
                Cursor = Cursors.Hand
            };
        }

        private void ApplyDpiLayout()
        {
            SuspendLayout();

            using Graphics? measureG = IsHandleCreated ? CreateGraphics() : null;
            Size Measure(string text, Font font, Size proposed, TextFormatFlags flags = TextFormatFlags.Default)
            {
                return measureG != null
                    ? TextRenderer.MeasureText(measureG, text, font, proposed, flags)
                    : TextRenderer.MeasureText(text, font, proposed, flags);
            }

            int width = S(500);
            int marginX = S(24);
            int contentW = width - (marginX * 2);
            int headerH = S(68);
            int y = headerH + S(16);

            // Description (measure wrapped height for the current DPI font)
            Size descMeasured = Measure(
                _lblDesc.Text,
                _lblDesc.Font,
                new Size(contentW, int.MaxValue),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
            int descH = Math.Max(S(34), descMeasured.Height + S(4));
            _lblDesc.SetBounds(marginX, y, contentW, descH);
            y += descH + S(12);

            // Location label
            int locTitleH = Math.Max(S(18), Measure(_lblLocTitle.Text, _lblLocTitle.Font, Size.Empty).Height + S(2));
            _lblLocTitle.SetBounds(marginX, y, contentW, locTitleH);
            y += locTitleH + S(6);

            // Path input + Browse button
            int browseW = Math.Max(S(88), Measure(_btnBrowse.Text, _btnBrowse.Font, Size.Empty).Width + S(24));
            int pathGap = S(8);
            int txtW = _uninstallMode ? contentW : Math.Max(S(160), contentW - browseW - pathGap);
            int txtH = Math.Max(S(26), _txtPath.PreferredHeight);
            int browseH = Math.Max(S(28), txtH + S(2));
            int pathRowH = Math.Max(txtH, browseH);

            _txtPath.SetBounds(marginX, y + ((pathRowH - txtH) / 2), txtW, txtH);
            _btnBrowse.SetBounds(marginX + contentW - browseW, y + ((pathRowH - browseH) / 2), browseW, browseH);
            y += pathRowH + S(14);

            // Install checkboxes
            if (!_uninstallMode)
            {
                int chkLineH = Measure("Ag", _checkFont, Size.Empty).Height;
                int chkH = Math.Max(S(24), chkLineH + S(8));
                int chkStep = chkH + S(3);

                _chkStartMenu.SetBounds(marginX, y, contentW, chkH);
                y += chkStep;
                _chkDesktop.SetBounds(marginX, y, contentW, chkH);
                y += chkStep;
                _chkAutoStart.SetBounds(marginX, y, contentW, chkH);
                y += chkStep;
                _chkLaunch.SetBounds(marginX, y, contentW, chkH);
                y += chkH + S(12);
            }
            else
            {
                y += S(4);
            }

            // Status label + progress bar
            int statusH = Math.Max(S(18), Measure("Ready", _statusFont, Size.Empty).Height + S(2));
            _lblStatus.SetBounds(marginX, y, contentW, statusH);
            y += statusH + S(6);

            int trackH = Math.Max(4, S(6));
            _progressTrack.SetBounds(marginX, y, contentW, trackH);
            _progressFill.SetBounds(0, 0, (int)Math.Round(contentW * (_progressPercent / 100.0)), trackH);
            y += trackH + S(18);

            // Footer action buttons
            int btnTextH = Math.Max(
                Measure("Uninstall", _primaryBtnFont, Size.Empty).Height,
                Measure("Cancel", _secondaryBtnFont, Size.Empty).Height);
            int btnH = Math.Max(S(32), btnTextH + S(12));
            int btnPrimaryW = Math.Max(S(96), Measure("Uninstall", _primaryBtnFont, Size.Empty).Width + S(28));
            int btnSecondaryW = Math.Max(S(90), Measure("Cancel", _secondaryBtnFont, Size.Empty).Width + S(28));
            int btnGap = S(10);

            _btnPrimary.SetBounds(width - marginX - btnPrimaryW, y, btnPrimaryW, btnH);
            _btnSecondary.SetBounds(_btnPrimary.Left - btnGap - btnSecondaryW, y, btnSecondaryW, btnH);
            y += btnH + S(18);

            // Top-right close button inside header
            int closeW = S(32);
            int closeH = S(28);
            _btnCloseHeader.SetBounds(width - closeW - S(6), S(6), closeW, closeH);

            ClientSize = new Size(width, y);

            ResumeLayout(true);
            Invalidate();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyDpiLayout();
            if (!_centeredOnce)
            {
                _centeredOnce = true;
                CenterToScreen();
            }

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

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            ApplyDpiLayout();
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

            float scale = DpiScale;
            int headerH = S(68);

            // Header bar
            using (var headerBrush = new SolidBrush(BgHeader))
            {
                g.FillRectangle(headerBrush, 0, 0, ClientSize.Width, headerH);
            }

            // Crisp vector speaker emblem scaled cleanly to current DPI
            DrawEmblem(g, new RectangleF(Sf(22), Sf(17), Sf(34), Sf(34)), scale);

            float textLeft = Sf(66);
            float textWidth = MathF.Max(Sf(100), ClientSize.Width - textLeft - Sf(48));

            using (var titleBrush = new SolidBrush(TextPrimary))
            using (var subBrush = new SolidBrush(TextSecondary))
            using (var sf = new StringFormat
            {
                Alignment = StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
                FormatFlags = StringFormatFlags.NoWrap
            })
            {
                g.DrawString(
                    _uninstallMode ? "Uninstall Soundflower" : "Soundflower Setup",
                    _headerTitleFont,
                    titleBrush,
                    new RectangleF(textLeft, Sf(11), textWidth, Sf(28)),
                    sf);

                g.DrawString(
                    $"Windows Audio Control  \u2022  v{InstallerEngine.AppVersion}",
                    _headerSubFont,
                    subBrush,
                    new RectangleF(textLeft + Sf(1), Sf(39), textWidth, Sf(19)),
                    sf);
            }

            using var dividerPen = new Pen(BorderSubtle, MathF.Max(1f, scale));
            g.DrawLine(dividerPen, 0, headerH, ClientSize.Width, headerH);
            g.DrawRectangle(dividerPen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        private static void DrawEmblem(Graphics g, RectangleF rect, float scale)
        {
            float stroke = MathF.Max(1.4f, 1.6f * scale);
            using var bgBrush = new SolidBrush(Color.FromArgb(18, 22, 29));
            using var ringPen = new Pen(AccentTeal, stroke);
            g.FillEllipse(bgBrush, rect);
            g.DrawEllipse(ringPen, rect);

            float cx = rect.X + rect.Width * 0.5f;
            float cy = rect.Y + rect.Height * 0.5f;
            float s = rect.Width * 0.56f;

            using var spkBrush = new SolidBrush(TextPrimary);
            using var wavePen = new Pen(AccentTeal, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round };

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
                try
                {
                    BeginInvoke(() => UpdateProgress(percent, message));
                }
                catch
                {
                }
                return;
            }

            _progressPercent = Math.Clamp(percent, 0, 100);
            _progressFill.Width = (int)Math.Round(_progressTrack.Width * (_progressPercent / 100.0));
            _lblStatus.Text = message;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _closeBtnFont.Dispose();
                _descFont.Dispose();
                _sectionFont.Dispose();
                _inputFont.Dispose();
                _browseFont.Dispose();
                _checkFont.Dispose();
                _statusFont.Dispose();
                _secondaryBtnFont.Dispose();
                _primaryBtnFont.Dispose();
                _headerTitleFont.Dispose();
                _headerSubFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
