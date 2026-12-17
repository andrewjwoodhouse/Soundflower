using System.ComponentModel;
using Soundflower.Audio;
using Soundflower.UI.Controls;

namespace Soundflower.UI
{
    internal sealed class FullScreenVisualizerForm : Form
    {
        private readonly LargeVisualizerControl _visualizer;
        private readonly Action<float> _onVolumeStep;
        private readonly Action _onMuteToggle;
        private string _currentScreenDeviceName;
        private bool _allowFinalClose;

        public event EventHandler<int>? StyleIndexChanged;
        public event EventHandler<string>? MonitorChanged;
        public event EventHandler? FullScreenHidden;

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

        public string ActiveBackendName => _visualizer.ActiveBackendName;

        public string CurrentScreenDeviceName => _currentScreenDeviceName;

        public FullScreenVisualizerForm(
            Screen targetScreen,
            int initialStyleIndex,
            bool isMuted,
            bool gpuAcceleration,
            Action<float> onVolumeStep,
            Action onMuteToggle)
        {
            _onVolumeStep = onVolumeStep;
            _onMuteToggle = onMuteToggle;
            _currentScreenDeviceName = targetScreen.DeviceName;

            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            Bounds = targetScreen.Bounds;
            BackColor = Color.FromArgb(6, 7, 10);
            TopMost = true;
            ShowInTaskbar = false;
            KeyPreview = true;
            DoubleBuffered = true;
            Text = "Soundflower Visualizer";

            _visualizer = new LargeVisualizerControl
            {
                Dock = DockStyle.Fill,
                IsFullScreen = true,
                StyleIndex = initialStyleIndex,
                IsMuted = isMuted,
                GpuAcceleration = gpuAcceleration
            };
            _visualizer.VisualizerStyleChanged += (_, _) => StyleIndexChanged?.Invoke(this, _visualizer.StyleIndex);
            _visualizer.FullScreenToggleRequested += (_, _) => HideFullScreen();
            _visualizer.SwitchMonitorRequested += (_, _) => CycleMonitor();

            Controls.Add(_visualizer);
        }

        public void PrepareAndShow(Screen targetScreen, int styleIndex, bool isMuted, bool gpuAcceleration)
        {
            if (IsDisposed) return;

            _currentScreenDeviceName = targetScreen.DeviceName;
            Bounds = targetScreen.Bounds;
            _visualizer.StyleIndex = styleIndex;
            _visualizer.IsMuted = isMuted;
            _visualizer.GpuAcceleration = gpuAcceleration;

            if (!Visible)
            {
                Show();
            }
            BringToFront();
            Activate();
            Focus();
        }

        public void HideFullScreen()
        {
            if (IsDisposed) return;

            _visualizer.ReleaseGpuResources();
            if (Visible)
            {
                Hide();
                FullScreenHidden?.Invoke(this, EventArgs.Empty);
            }
        }

        public void ReleaseGpuResources()
        {
            if (!IsDisposed)
            {
                _visualizer.ReleaseGpuResources();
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

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_allowFinalClose && e.CloseReason == CloseReason.UserClosing)
            {
                // Reuse the single full-screen HWND across toggles so DWM/WinForms OS handles never accumulate
                e.Cancel = true;
                HideFullScreen();
                return;
            }
            base.OnFormClosing(e);
        }

        public void CycleMonitor()
        {
            Screen[] screens = Screen.AllScreens
                .OrderBy(s => s.Bounds.X)
                .ThenBy(s => s.Bounds.Y)
                .ToArray();

            if (screens.Length <= 1)
            {
                _visualizer.ShowTransientNotice("Monitor 1 / 1");
                return;
            }

            int currentIndex = Array.FindIndex(
                screens,
                s => string.Equals(s.DeviceName, _currentScreenDeviceName, StringComparison.OrdinalIgnoreCase));

            int nextIndex = (currentIndex + 1) % screens.Length;
            Screen nextScreen = screens[nextIndex];
            _currentScreenDeviceName = nextScreen.DeviceName;

            Bounds = nextScreen.Bounds;
            Activate();
            Focus();
            MonitorChanged?.Invoke(this, _currentScreenDeviceName);
            _visualizer.ShowTransientNotice($"Monitor {nextIndex + 1} / {screens.Length}");
        }

        public void UpdateVisualizer(float deltaSeconds, VisualizerFrame frame, bool isMuted)
        {
            if (IsDisposed) return;
            _visualizer.IsMuted = isMuted;
            _visualizer.UpdateFrame(deltaSeconds, frame);
        }

        public void SelectStyle(int styleIndex)
        {
            if (!IsDisposed)
            {
                _visualizer.SelectStyle(styleIndex, showOverlay: true);
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            BringToFront();
            Activate();
            Focus();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys keyCode = keyData & Keys.KeyCode;
            switch (keyCode)
            {
                case Keys.Escape:
                case Keys.F11:
                    HideFullScreen();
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

                case Keys.Tab:
                    CycleMonitor();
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
