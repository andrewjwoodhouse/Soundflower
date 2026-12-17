using System.ComponentModel;
using System.Runtime.InteropServices;
using Soundflower.Audio;
using Soundflower.UI.Controls;

namespace Soundflower.UI
{
    internal sealed class UndockedVisualizerForm : Form
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_TRANSPARENT = 0x00000020;
        private const int WS_EX_LAYERED = 0x00080000;
        private const int WS_EX_TOOLWINDOW = 0x00000080;
        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_FRAMECHANGED = 0x0020;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        private readonly LargeVisualizerControl _visualizer;
        private readonly Action<float> _onVolumeStep;
        private readonly Action _onMuteToggle;
        private bool _allowFinalClose;
        private bool _ambientOverlay;
        private double _ambientOpacity = 0.80;
        private bool _normalAlwaysOnTop;

        public event EventHandler<int>? StyleIndexChanged;
        public event EventHandler? DockRequested;
        public event EventHandler? FullScreenToggleRequested;
        public event EventHandler? BoundsChangedByUser;
        public event EventHandler? VisibilityStateChanged;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public int StyleIndex
        {
            get => _visualizer.StyleIndex;
            set => _visualizer.StyleIndex = value;
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool GpuAcceleration
        {
            get => _visualizer.GpuAcceleration;
            set => _visualizer.GpuAcceleration = value;
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public OscilloscopeCrtOptions CrtOptions
        {
            get => _visualizer.CrtOptions;
            set => _visualizer.CrtOptions = value;
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public LargeVisualizerOptions LargeOptions
        {
            get => _visualizer.LargeOptions;
            set => _visualizer.LargeOptions = value;
        }

        public bool IsAmbientOverlay => _ambientOverlay;
        public string ActiveBackendName => _visualizer.ActiveBackendName;

        public Rectangle SaveableBounds => WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;

        public UndockedVisualizerForm(
            Rectangle initialBounds,
            int initialStyleIndex,
            bool isMuted,
            bool gpuAcceleration,
            bool alwaysOnTop,
            Icon? appIcon,
            Action<float> onVolumeStep,
            Action onMuteToggle)
        {
            _onVolumeStep = onVolumeStep;
            _onMuteToggle = onMuteToggle;
            _normalAlwaysOnTop = alwaysOnTop;

            FormBorderStyle = FormBorderStyle.Sizable;
            StartPosition = FormStartPosition.Manual;
            MinimumSize = new Size(320, 180);
            Bounds = initialBounds;
            BackColor = Color.FromArgb(6, 7, 10);
            TopMost = alwaysOnTop;
            ShowInTaskbar = true;
            MaximizeBox = true;
            MinimizeBox = true;
            KeyPreview = true;
            DoubleBuffered = true;
            Text = "Soundflower Visualizer";

            if (appIcon != null)
            {
                Icon = (Icon)appIcon.Clone();
            }

            _visualizer = new LargeVisualizerControl
            {
                Dock = DockStyle.Fill,
                IsFullScreen = false,
                IsUndocked = true,
                StyleIndex = initialStyleIndex,
                IsMuted = isMuted,
                GpuAcceleration = gpuAcceleration
            };
            _visualizer.VisualizerStyleChanged += (_, _) =>
            {
                UpdateTitle();
                StyleIndexChanged?.Invoke(this, _visualizer.StyleIndex);
            };
            _visualizer.UndockToggleRequested += (_, _) => DockRequested?.Invoke(this, EventArgs.Empty);
            _visualizer.FullScreenToggleRequested += (_, _) => FullScreenToggleRequested?.Invoke(this, EventArgs.Empty);

            Controls.Add(_visualizer);
            UpdateTitle();
        }

        private void UpdateTitle()
        {
            Text = $"Soundflower \u2014 {_visualizer.CurrentStyleName}";
        }

        public void SetNormalAlwaysOnTop(bool alwaysOnTop)
        {
            _normalAlwaysOnTop = alwaysOnTop;
            if (!_ambientOverlay && !IsDisposed)
            {
                TopMost = alwaysOnTop;
            }
        }

        public void SetAmbientOverlay(bool enabled, double opacity)
        {
            if (IsDisposed) return;

            double clampedOpacity = Math.Clamp(opacity, 0.35, 1.0);
            bool modeChanged = _ambientOverlay != enabled;
            _ambientOverlay = enabled;
            _ambientOpacity = clampedOpacity;
            _visualizer.IsAmbientOverlay = enabled;

            Rectangle preservedBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;

            if (modeChanged)
            {
                FormBorderStyle = enabled ? FormBorderStyle.None : FormBorderStyle.Sizable;
                ShowInTaskbar = !enabled;
                if (WindowState == FormWindowState.Normal && preservedBounds.Width >= MinimumSize.Width && preservedBounds.Height >= MinimumSize.Height)
                {
                    Bounds = preservedBounds;
                }
            }

            TopMost = enabled || _normalAlwaysOnTop;
            Opacity = enabled ? clampedOpacity : 1.0;
            ApplyAmbientExtendedStyle();
        }

        private void ApplyAmbientExtendedStyle()
        {
            if (!IsHandleCreated || IsDisposed) return;

            try
            {
                long exStyle = GetWindowLongPtr64(Handle, GWL_EXSTYLE).ToInt64();
                if (_ambientOverlay)
                {
                    exStyle |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW;
                }
                else
                {
                    exStyle &= ~(long)(WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW);
                }

                SetWindowLongPtr64(Handle, GWL_EXSTYLE, new IntPtr(exStyle));
                SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED);
            }
            catch
            {
                // Safely ignore on restricted window stations
            }
        }

        public void PrepareAndShow(Rectangle bounds, int styleIndex, bool isMuted, bool gpuAcceleration, bool alwaysOnTop, bool ambientOverlay = false, double ambientOpacity = 0.80)
        {
            if (IsDisposed) return;

            _normalAlwaysOnTop = alwaysOnTop;
            Bounds = bounds;
            _visualizer.StyleIndex = styleIndex;
            _visualizer.IsMuted = isMuted;
            _visualizer.GpuAcceleration = gpuAcceleration;
            UpdateTitle();

            SetAmbientOverlay(ambientOverlay, ambientOpacity);

            if (!Visible)
            {
                Show();
            }
            if (WindowState == FormWindowState.Minimized)
            {
                WindowState = FormWindowState.Normal;
            }
            if (!_ambientOverlay)
            {
                BringToFront();
                Activate();
            }
            else
            {
                ApplyAmbientExtendedStyle();
            }
        }

        public void HideUndocked()
        {
            if (IsDisposed) return;

            _visualizer.ReleaseGpuResources();
            if (Visible)
            {
                Hide();
            }
        }

        public void ReleaseGpuResources()
        {
            if (!IsDisposed)
            {
                _visualizer.ReleaseGpuResources();
            }
        }

        public void UpdateVisualizer(float deltaSeconds, VisualizerFrame frame, bool isMuted)
        {
            if (IsDisposed || !Visible || WindowState == FormWindowState.Minimized) return;
            _visualizer.IsMuted = isMuted;
            _visualizer.UpdateFrame(deltaSeconds, frame);
        }

        public void SelectStyle(int styleIndex)
        {
            if (!IsDisposed)
            {
                _visualizer.SelectStyle(styleIndex, showOverlay: !_ambientOverlay);
                UpdateTitle();
            }
        }

        public void ClosePermanently()
        {
            _allowFinalClose = true;
            if (!IsDisposed)
            {
                _visualizer.ReleaseGpuResources();
                Close();
                Dispose();
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyModernWindowChrome(Handle);
            if (_ambientOverlay)
            {
                ApplyAmbientExtendedStyle();
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (!IsDisposed && IsHandleCreated)
            {
                if (WindowState == FormWindowState.Minimized)
                {
                    _visualizer.ReleaseGpuResources();
                }
                VisibilityStateChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        protected override void OnResizeEnd(EventArgs e)
        {
            base.OnResizeEnd(e);
            if (Visible && WindowState == FormWindowState.Normal)
            {
                BoundsChangedByUser?.Invoke(this, EventArgs.Empty);
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_allowFinalClose && e.CloseReason == CloseReason.UserClosing)
            {
                // Closing the undocked window docks the visualizer cleanly back into Soundflower
                e.Cancel = true;
                DockRequested?.Invoke(this, EventArgs.Empty);
                return;
            }
            base.OnFormClosing(e);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys keyCode = keyData & Keys.KeyCode;
            switch (keyCode)
            {
                case Keys.F11:
                    FullScreenToggleRequested?.Invoke(this, EventArgs.Empty);
                    return true;

                case Keys.Right:
                case Keys.Space:
                    _visualizer.CycleStyle();
                    return true;

                case Keys.Left:
                    _visualizer.SelectStyle(_visualizer.StyleIndex - 1, showOverlay: true);
                    return true;

                case Keys.M:
                    _onMuteToggle();
                    return true;
            }

            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            _onVolumeStep(e.Delta > 0 ? 0.02f : -0.02f);
            base.OnMouseWheel(e);
        }
    }
}
