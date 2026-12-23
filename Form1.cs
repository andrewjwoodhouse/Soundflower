using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Soundflower.Audio;
using Soundflower.UI;
using Soundflower.UI.Controls;

namespace Soundflower
{
    public partial class Form1 : Form
    {
        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int WM_EXITSIZEMOVE = 0x0232;
        private const int HTCAPTION = 0x2;
        private const int StandardFrameIntervalMs = 26; // Lands cleanly on 2x 15.625ms ticks (~32 FPS) even without high-res timer
        private const int SmoothFrameIntervalMs = 14;   // >= 60 FPS with 1 ms Windows timer resolution

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("winmm.dll")]
        private static extern uint timeBeginPeriod(uint uPeriod);

        [DllImport("winmm.dll")]
        private static extern uint timeEndPeriod(uint uPeriod);

        private readonly WindowsAudioEngine _audioEngine;
        private readonly AppSettings _settings;
        private readonly System.Windows.Forms.Timer _meterTimer;
        private readonly Stopwatch _frameClock = Stopwatch.StartNew();

        private readonly float[] _eqLeft = new float[FftSpectrumAnalyzer.BandCount];
        private readonly float[] _eqLeftPeak = new float[FftSpectrumAnalyzer.BandCount];
        private readonly float[] _eqRight = new float[FftSpectrumAnalyzer.BandCount];
        private readonly float[] _eqRightPeak = new float[FftSpectrumAnalyzer.BandCount];
        private readonly VisualizerFrame _largeFrame = new();

        // Cached paint & UI fonts/brushes (all explicitly disposed)
        private readonly Font _titleFont = new("Segoe UI", 9.0f, FontStyle.Bold);
        private readonly Font _menuHeaderFont = new("Segoe UI", 8.2f, FontStyle.Bold);
        private readonly Font _deviceLabelFont = new("Segoe UI", 7.6f, FontStyle.Regular);
        private readonly Font _menuFont = new("Segoe UI", 8.8f, FontStyle.Regular);
        private readonly SolidBrush _headerBrush = new(Theme.HeaderBg);
        private readonly SolidBrush _dotActiveBrush = new(Theme.AccentTeal);
        private readonly SolidBrush _dotMutedBrush = new(Theme.MuteAccent);
        private readonly Pen _dividerPen = new(Theme.Divider, 1f);
        private readonly Pen _borderPen = new(Theme.BorderSubtle, 1f);

        // Custom controls
        private readonly HeaderIconButton _btnSettings;
        private readonly HeaderIconButton _btnPin;
        private readonly HeaderIconButton _btnMinimize;
        private readonly HeaderIconButton _btnClose;

        private readonly Label _lblOutputDevice;
        private readonly DeviceActionButton _btnSpeaker;
        private readonly MuteToggleButton _btnSpeakerMute;
        private readonly VolumeBarControl _volumeBar;
        private readonly StereoBalanceControl _balanceBar;
        private readonly GraphicEqualizerControl _equalizer;

        private readonly Label _lblInputDevice;
        private readonly DeviceActionButton _btnMic;
        private readonly MuteToggleButton _btnMicMute;
        private readonly VolumeBarControl _micGainBar;
        private readonly MixingDeskMeterControl _inputMeter;
        private readonly LargeVisualizerControl _largeVisualizer;

        // Tray & Menus
        private readonly NotifyIcon _trayIcon;
        private readonly ContextMenuStrip _trayMenu;
        private readonly ToolStripMenuItem _trayShowHideItem;
        private readonly ToolStripMenuItem _trayPinItem;
        private readonly ToolStripMenuItem _trayAmbientOverlayItem;
        private readonly ToolStripMenuItem _trayMuteOutputItem;
        private readonly ToolStripMenuItem _trayMuteInputItem;
        private readonly ContextMenuStrip _devicePickerMenu;
        private readonly ContextMenuStrip _settingsMenu;
        private readonly ToolStripMenuItem _settingsSmoothVisualizerItem;
        private readonly ToolStripMenuItem _settingsUndockVisualizerItem;
        private readonly ToolStripMenuItem _settingsAmbientOverlayItem;
        private readonly ToolStripMenuItem _settingsAmbientOpacityMenu;
        private readonly ToolStripMenuItem[] _ambientOpacityItems;
        private readonly ToolStripMenuItem _settingsFullScreenItem;
        private readonly ToolStripMenuItem _settingsGpuAccelerationItem;
        private readonly ToolStripMenuItem _settingsStartAutoItem;
        private readonly ToolStripMenuItem _settingsPinItem;
        private readonly ToolStripMenuItem _settingsVisualizerSubmenu;
        private readonly ToolStripMenuItem _settingsOutputVisualizerOffItem;
        private readonly ToolStripMenuItem[] _outputVisualizerPresetItems;
        private readonly ToolStripSeparator _outSettingsSep1;
        private readonly ToolStripSeparator _outSettingsSep2;
        private readonly ToolStripSeparator _outSettingsSep3;
        private readonly ToolStripMenuItem _outColorSchemeMenu;
        private readonly ToolStripMenuItem[] _outColorSchemeItems;
        private readonly ToolStripMenuItem _outSensitivityMenu;
        private readonly ToolStripMenuItem[] _outSensitivityItems;
        private readonly ToolStripMenuItem _outVuBallisticsMenu;
        private readonly ToolStripMenuItem[] _outVuBallisticsItems;
        private readonly ToolStripMenuItem _outBarStyleMenu;
        private readonly ToolStripMenuItem[] _outBarStyleItems;
        private readonly ToolStripMenuItem _outPeakHoldItem;
        private readonly ToolStripMenuItem _outPeakClipLedItem;
        private readonly ToolStripMenuItem _outDialGlowItem;
        private readonly ToolStripMenuItem _outResetDefaultsItem;
        private readonly ToolStripMenuItem _settingsLargeVisualizerSubmenu;
        private readonly ToolStripMenuItem _settingsLargeVisualizerOffItem;
        private readonly ToolStripMenuItem _settingsProAudioSubmenu;
        private readonly ToolStripMenuItem[] _largeVisualizerStyleItems;

        private FullScreenVisualizerForm? _fullScreenForm;
        private UndockedVisualizerForm? _undockedForm;
        private bool _initialUndockApplied;

        private Icon? _appIcon;
        private Icon? _currentTrayIcon;
        private bool _lastTrayMutedState;
        private int _uiSyncPending;
        private bool _isIdleRender;
        private bool _highResTimerActive;
        private double _lastFrameSeconds;

        public Form1()
        {
            InitializeComponent();

            SetStyle(
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);

            BackColor = Theme.WindowBg;
            ForeColor = Theme.TextPrimary;
            DoubleBuffered = true;

            _settings = AppSettings.Load();
            if (StartupManager.IsAutoStartEnabled())
            {
                _settings.StartAutomatically = true;
            }
            else if (_settings.StartAutomatically)
            {
                // Keep registry synchronized if user enabled Start Automatically
                StartupManager.SetAutoStart(true);
            }
            TopMost = _settings.AlwaysOnTop;

            // Initialize Core Audio engine before wiring UI event handlers
            _audioEngine = new WindowsAudioEngine();
            _audioEngine.StateChanged += OnAudioEngineStateChanged;

            // Header buttons (unobtrusive top-right)
            _btnSettings = new HeaderIconButton { Glyph = HeaderGlyphKind.Settings };
            _btnPin = new HeaderIconButton { Glyph = HeaderGlyphKind.Pin, IsActive = _settings.AlwaysOnTop };
            _btnMinimize = new HeaderIconButton { Glyph = HeaderGlyphKind.Minimize };
            _btnClose = new HeaderIconButton { Glyph = HeaderGlyphKind.Close };

            _btnSettings.Click += (_, _) => ShowSettingsMenu();
            _btnPin.Click += (_, _) => ToggleAlwaysOnTop();
            _btnMinimize.Click += (_, _) => HideToTray();
            _btnClose.Click += (_, _) => Close();

            // Output device section (left)
            _lblOutputDevice = new Label
            {
                Font = _deviceLabelFont,
                ForeColor = Theme.TextSecondary,
                BackColor = Theme.WindowBg,
                AutoEllipsis = true,
                Text = "Output Device"
            };

            _btnSpeaker = new DeviceActionButton { IconKind = AudioDeviceIconKind.Speaker };
            _btnSpeaker.Click += (_, _) => ShowOutputDevicePicker();

            _btnSpeakerMute = new MuteToggleButton();
            _btnSpeakerMute.Click += (_, _) => _audioEngine.ToggleOutputMute();

            _volumeBar = new VolumeBarControl();
            _volumeBar.VolumeChangedByUser += (_, vol) => _audioEngine.SetOutputVolume(vol);

            _balanceBar = new StereoBalanceControl();
            _balanceBar.BalanceChangedByUser += (_, bal) => _audioEngine.SetOutputBalance(bal);

            int initialEqIdx = ResolveSavedEqualizerIndex(_settings);
            OutputVisualizerStyle initialEqStyle = GraphicEqualizerControl.AllPresets[((initialEqIdx % GraphicEqualizerControl.PresetCount) + GraphicEqualizerControl.PresetCount) % GraphicEqualizerControl.PresetCount].Id;
            _equalizer = new GraphicEqualizerControl
            {
                ModeIndex = initialEqIdx,
                Options = _settings.GetOutputStyleOptions(initialEqStyle),
                IsVisualizerOff = !_settings.OutputVisualizerEnabled
            };
            _equalizer.VisualizationChanged += OnEqualizerVisualizationChanged;

            // Input device section (right)
            _lblInputDevice = new Label
            {
                Font = _deviceLabelFont,
                ForeColor = Theme.TextSecondary,
                BackColor = Theme.WindowBg,
                AutoEllipsis = true,
                Text = "Input Device"
            };

            _btnMic = new DeviceActionButton { IconKind = AudioDeviceIconKind.Microphone };
            _btnMic.Click += (_, _) => ShowInputDevicePicker();

            _btnMicMute = new MuteToggleButton();
            _btnMicMute.Click += (_, _) => _audioEngine.ToggleInputMute();

            _micGainBar = new VolumeBarControl
            {
                ShowPercentageLabel = false,
                UseInputAccent = true
            };
            _micGainBar.VolumeChangedByUser += (_, vol) => _audioEngine.SetInputVolume(vol);

            _inputMeter = new MixingDeskMeterControl();

            int initialLargeStyleIdx = ResolveSavedLargeStyleIndex(_settings);
            LargeVisualizerStyle initialLargeStyle = (LargeVisualizerStyle)(((initialLargeStyleIdx % LargeVisualizerControl.StyleCount) + LargeVisualizerControl.StyleCount) % LargeVisualizerControl.StyleCount);
            _largeVisualizer = new LargeVisualizerControl
            {
                StyleIndex = initialLargeStyleIdx,
                GpuAcceleration = _settings.GpuAcceleration,
                CrtOptions = _settings.ToOscilloscopeCrtOptions(),
                LargeOptions = _settings.GetStyleOptions(initialLargeStyle),
                Visible = IsDockedLargeVisible
            };
            _largeVisualizer.VisualizerStyleChanged += OnLargeVisualizerStyleChanged;
            _largeVisualizer.FullScreenToggleRequested += (_, _) => ToggleFullScreenVisualizer();
            _largeVisualizer.UndockToggleRequested += (_, _) => ToggleUndockLargeVisualizer();

            Controls.AddRange(
            [
                _btnSettings, _btnPin, _btnMinimize, _btnClose,
                _lblOutputDevice, _btnSpeaker, _btnSpeakerMute, _volumeBar, _balanceBar, _equalizer,
                _lblInputDevice, _btnMic, _btnMicMute, _micGainBar, _inputMeter,
                _largeVisualizer
            ]);

            ApplyDpiLayout();

            // Allow dragging the window by background labels or meter panels too
            _lblOutputDevice.MouseDown += OnDragSurfaceMouseDown;
            _lblInputDevice.MouseDown += OnDragSurfaceMouseDown;
            _equalizer.MouseDown += OnDragSurfaceMouseDown;
            _inputMeter.MouseDown += OnDragSurfaceMouseDown;
            _largeVisualizer.MouseDown += OnDragSurfaceMouseDown;

            // Sleek dark popup menu for output/input device switching
            _devicePickerMenu = new ContextMenuStrip
            {
                Renderer = new DeviceMenuRenderer(),
                Font = _menuFont,
                ShowImageMargin = true,
                ShowCheckMargin = true,
                DropShadowEnabled = true,
                Padding = new Padding(2, 4, 2, 4)
            };

            // Extensible dark Settings popup menu
            _settingsMenu = new ContextMenuStrip
            {
                Renderer = new DeviceMenuRenderer(),
                Font = _menuFont,
                ShowImageMargin = true,
                ShowCheckMargin = true,
                DropShadowEnabled = true,
                Padding = new Padding(2, 4, 2, 4)
            };
            _settingsMenu.Opened += (_, _) =>
            {
                _btnSettings.IsActive = true;
                SyncSettingsMenuChecks();
            };
            _settingsMenu.Closed += (_, _) =>
            {
                _btnSettings.IsActive = false;
            };

            var settingsHeader = new ToolStripMenuItem("Settings")
            {
                Enabled = false,
                Font = _menuHeaderFont,
                Tag = DeviceMenuRenderer.HeaderTag
            };
            _settingsSmoothVisualizerItem = new ToolStripMenuItem("Smooth Visualizer", null, (_, _) => ToggleSmoothVisualizer())
            {
                Checked = _settings.SmoothVisualizer
            };
            _settingsUndockVisualizerItem = new ToolStripMenuItem("Undock Visualizer", null, (_, _) => ToggleUndockLargeVisualizer())
            {
                Checked = _settings.LargeVisualization && _settings.LargeVisualizerUndocked,
                Enabled = _settings.LargeVisualization
            };
            _settingsAmbientOverlayItem = new ToolStripMenuItem("Ambient Overlay (Click-Through)", null, (_, _) => ToggleAmbientOverlay())
            {
                Checked = _settings.LargeVisualization && _settings.LargeVisualizerUndocked && _settings.AmbientOverlayEnabled
            };
            _settingsAmbientOpacityMenu = CreateDarkSubmenu("Ambient Overlay Opacity");
            double[] ambientOpacityValues = [0.50, 0.70, 0.85, 1.00];
            _ambientOpacityItems = new ToolStripMenuItem[ambientOpacityValues.Length];
            for (int i = 0; i < ambientOpacityValues.Length; i++)
            {
                double opChoice = ambientOpacityValues[i];
                var opItem = new ToolStripMenuItem($"{(int)Math.Round(opChoice * 100)}%", null, (_, _) => SetAmbientOverlayOpacity(opChoice));
                _ambientOpacityItems[i] = opItem;
                _settingsAmbientOpacityMenu.DropDownItems.Add(opItem);
            }
            _settingsFullScreenItem = new ToolStripMenuItem("Full Screen Visualizer", null, (_, _) => ToggleFullScreenVisualizer())
            {
                Checked = false
            };
            _settingsGpuAccelerationItem = new ToolStripMenuItem("GPU Acceleration", null, (_, _) => ToggleGpuAcceleration())
            {
                Checked = _settings.GpuAcceleration
            };
            _settingsStartAutoItem = new ToolStripMenuItem("Start Automatically", null, (_, _) => ToggleStartAutomatically())
            {
                Checked = _settings.StartAutomatically
            };
            _settingsPinItem = new ToolStripMenuItem("Always on Top", null, (_, _) => ToggleAlwaysOnTop())
            {
                Checked = TopMost
            };
            _settingsVisualizerSubmenu = CreateDarkSubmenu("Output Meter");
            _settingsOutputVisualizerOffItem = new ToolStripMenuItem("Off", null, (_, _) => SetOutputVisualizerEnabled(false))
            {
                Checked = !_settings.OutputVisualizerEnabled
            };
            _settingsVisualizerSubmenu.DropDownItems.Add(_settingsOutputVisualizerOffItem);
            _settingsVisualizerSubmenu.DropDownItems.Add(new ToolStripSeparator());

            _outputVisualizerPresetItems = new ToolStripMenuItem[GraphicEqualizerControl.AllPresets.Count];
            for (int i = 0; i < GraphicEqualizerControl.AllPresets.Count; i++)
            {
                int presetIndex = i;
                var preset = GraphicEqualizerControl.AllPresets[i];
                var presetItem = new ToolStripMenuItem(preset.DisplayName, null, (_, _) =>
                {
                    if (!_settings.OutputVisualizerEnabled)
                    {
                        SetOutputVisualizerEnabled(true);
                    }
                    _equalizer.SelectVisualization(presetIndex);
                })
                {
                    Checked = _settings.OutputVisualizerEnabled && _equalizer.ModeIndex == presetIndex
                };
                _outputVisualizerPresetItems[i] = presetItem;
                _settingsVisualizerSubmenu.DropDownItems.Add(presetItem);
            }

            _outColorSchemeMenu = CreateDarkSubmenu("Color Scheme");
            _outColorSchemeItems = new ToolStripMenuItem[OutputVisualizerOptions.EqColorSchemeNames.Length];
            for (int i = 0; i < OutputVisualizerOptions.EqColorSchemeNames.Length; i++)
            {
                GraphicEqColorScheme schemeChoice = (GraphicEqColorScheme)i;
                var item = new ToolStripMenuItem(
                    OutputVisualizerOptions.EqColorSchemeNames[i],
                    null,
                    (_, _) => UpdateActiveOutputStyleOptions(o => { o.ColorScheme = schemeChoice; return o; }));
                _outColorSchemeItems[i] = item;
                _outColorSchemeMenu.DropDownItems.Add(item);
            }

            _outSensitivityMenu = CreateDarkSubmenu("Sensitivity");
            _outSensitivityItems = new ToolStripMenuItem[LargeVisualizerOptions.SensitivityNames.Length];
            for (int i = 0; i < LargeVisualizerOptions.SensitivityNames.Length; i++)
            {
                LargeVisualizerSensitivity sensChoice = (LargeVisualizerSensitivity)i;
                var item = new ToolStripMenuItem(
                    LargeVisualizerOptions.SensitivityNames[i],
                    null,
                    (_, _) => UpdateActiveOutputStyleOptions(o => { o.Sensitivity = sensChoice; return o; }));
                _outSensitivityItems[i] = item;
                _outSensitivityMenu.DropDownItems.Add(item);
            }

            _outVuBallisticsMenu = CreateDarkSubmenu("VU Meter Ballistics");
            _outVuBallisticsItems = new ToolStripMenuItem[LargeVisualizerOptions.VuBallisticsNames.Length];
            for (int i = 0; i < LargeVisualizerOptions.VuBallisticsNames.Length; i++)
            {
                VuMeterBallistics vuChoice = (VuMeterBallistics)i;
                var item = new ToolStripMenuItem(
                    LargeVisualizerOptions.VuBallisticsNames[i],
                    null,
                    (_, _) => UpdateActiveOutputStyleOptions(o => { o.VuBallistics = vuChoice; return o; }));
                _outVuBallisticsItems[i] = item;
                _outVuBallisticsMenu.DropDownItems.Add(item);
            }

            _outBarStyleMenu = CreateDarkSubmenu("Bar Style");
            _outBarStyleItems = new ToolStripMenuItem[OutputVisualizerOptions.BarStyleNames.Length];
            for (int i = 0; i < OutputVisualizerOptions.BarStyleNames.Length; i++)
            {
                bool solid = (i == 1);
                var item = new ToolStripMenuItem(
                    OutputVisualizerOptions.BarStyleNames[i],
                    null,
                    (_, _) => UpdateActiveOutputStyleOptions(o => { o.SolidBars = solid; return o; }));
                _outBarStyleItems[i] = item;
                _outBarStyleMenu.DropDownItems.Add(item);
            }

            _outPeakHoldItem = new ToolStripMenuItem("Peak Hold", null, (_, _) => UpdateActiveOutputStyleOptions(o => { o.PeakHoldEnabled = !o.PeakHoldEnabled; return o; }));
            _outPeakClipLedItem = new ToolStripMenuItem("Peak Clip LED", null, (_, _) => UpdateActiveOutputStyleOptions(o => { o.PeakClipLedEnabled = !o.PeakClipLedEnabled; return o; }));
            _outDialGlowItem = new ToolStripMenuItem("Backlight Glow", null, (_, _) => UpdateActiveOutputStyleOptions(o => { o.DialGlowEnabled = !o.DialGlowEnabled; return o; }));
            _outResetDefaultsItem = new ToolStripMenuItem("Reset to Defaults", null, (_, _) => ResetActiveOutputStyleOptions());

            _outSettingsSep1 = new ToolStripSeparator();
            _outSettingsSep2 = new ToolStripSeparator();
            _outSettingsSep3 = new ToolStripSeparator();
            _settingsVisualizerSubmenu.DropDownItems.AddRange(
            [
                _outSettingsSep1,
                _outColorSchemeMenu,
                _outSensitivityMenu,
                _outVuBallisticsMenu,
                _outBarStyleMenu,
                _outSettingsSep2,
                _outPeakHoldItem,
                _outPeakClipLedItem,
                _outDialGlowItem,
                _outSettingsSep3,
                _outResetDefaultsItem
            ]);

            _settingsLargeVisualizerSubmenu = CreateDarkSubmenu("Audio Visualizer");
            _settingsLargeVisualizerOffItem = new ToolStripMenuItem("Off", null, (_, _) => SetLargeVisualization(false))
            {
                Checked = !_settings.LargeVisualization
            };
            _settingsLargeVisualizerSubmenu.DropDownItems.Add(_settingsLargeVisualizerOffItem);
            _settingsLargeVisualizerSubmenu.DropDownItems.Add(new ToolStripSeparator());

            _settingsProAudioSubmenu = CreateDarkSubmenu("Pro Audio");
            _largeVisualizerStyleItems = new ToolStripMenuItem[LargeVisualizerControl.StyleNames.Length];

            for (int i = 0; i < LargeVisualizerControl.StyleNames.Length; i++)
            {
                int styleIdx = i;
                LargeVisualizerStyle styleEnum = (LargeVisualizerStyle)styleIdx;
                var styleItem = CreateDarkSubmenu(LargeVisualizerControl.StyleNames[i]);
                styleItem.Checked = _settings.LargeVisualization && _largeVisualizer.StyleIndex == styleIdx;
                styleItem.Click += (_, _) =>
                {
                    if (!_settings.LargeVisualization)
                    {
                        SetLargeVisualization(true);
                    }
                    _largeVisualizer.SelectStyle(styleIdx);
                    _settingsMenu.Close(ToolStripDropDownCloseReason.ItemClicked);
                };
                // Placeholder so WinForms renders the submenu arrow; replaced lazily on first hover/open
                styleItem.DropDownItems.Add(new ToolStripMenuItem("Loading...") { Enabled = false });
                styleItem.DropDownOpening += (_, _) => PopulateOrSyncLargeStyleSubmenu(styleItem, styleEnum);
                _largeVisualizerStyleItems[i] = styleItem;

                if (IsProAudioLargeStyle(styleEnum))
                {
                    _settingsProAudioSubmenu.DropDownItems.Add(styleItem);
                }
                else
                {
                    _settingsLargeVisualizerSubmenu.DropDownItems.Add(styleItem);
                }
            }

            _settingsLargeVisualizerSubmenu.DropDownItems.Add(new ToolStripSeparator());
            _settingsLargeVisualizerSubmenu.DropDownItems.Add(_settingsProAudioSubmenu);

            _settingsMenu.Items.AddRange(
            [
                settingsHeader,
                new ToolStripSeparator(),
                _settingsSmoothVisualizerItem,
                _settingsUndockVisualizerItem,
                _settingsAmbientOverlayItem,
                _settingsAmbientOpacityMenu,
                _settingsFullScreenItem,
                _settingsGpuAccelerationItem,
                _settingsStartAutoItem,
                _settingsPinItem,
                new ToolStripSeparator(),
                _settingsVisualizerSubmenu,
                _settingsLargeVisualizerSubmenu
            ]);

            // System tray context menu & icon
            _trayMenu = new ContextMenuStrip
            {
                Renderer = new DeviceMenuRenderer(),
                Font = _menuFont,
                ShowImageMargin = false,
                ShowCheckMargin = true,
                Padding = new Padding(2, 4, 2, 4)
            };

            _trayShowHideItem = new ToolStripMenuItem("Hide Soundflower", null, (_, _) => ToggleWindowVisibility());
            _trayPinItem = new ToolStripMenuItem("Always on Top", null, (_, _) => ToggleAlwaysOnTop()) { Checked = TopMost };
            _trayAmbientOverlayItem = new ToolStripMenuItem("Ambient Overlay (Click-Through)", null, (_, _) => ToggleAmbientOverlay()) { Checked = _settings.AmbientOverlayEnabled };
            _trayMuteOutputItem = new ToolStripMenuItem("Mute Output", null, (_, _) => _audioEngine.ToggleOutputMute());
            _trayMuteInputItem = new ToolStripMenuItem("Mute Microphone", null, (_, _) => _audioEngine.ToggleInputMute());
            var trayExitItem = new ToolStripMenuItem("Exit", null, (_, _) => Close());

            _trayMenu.Items.AddRange(
            [
                _trayShowHideItem,
                new ToolStripSeparator(),
                _trayPinItem,
                _trayAmbientOverlayItem,
                new ToolStripSeparator(),
                _trayMuteOutputItem,
                _trayMuteInputItem,
                new ToolStripSeparator(),
                trayExitItem
            ]);

            _currentTrayIcon = Theme.CreateTrayIcon(outputMuted: false);
            _appIcon = Theme.CreateAppIcon();
            Icon = _appIcon;

            _trayIcon = new NotifyIcon(components!)
            {
                Icon = _currentTrayIcon,
                Text = "Soundflower Audio Control",
                ContextMenuStrip = _trayMenu,
                Visible = true
            };
            _trayIcon.MouseClick += (_, e) =>
            {
                if (e.Button == MouseButtons.Left)
                {
                    ToggleWindowVisibility();
                }
            };

            SyncAudioStateToUi();
            SyncSettingsMenuChecks();
            PositionWindowSafely();

            _lastFrameSeconds = _frameClock.Elapsed.TotalSeconds;
            _meterTimer = new System.Windows.Forms.Timer(components!)
            {
                Interval = _settings.SmoothVisualizer ? SmoothFrameIntervalMs : StandardFrameIntervalMs
            };
            _meterTimer.Tick += OnMeterTimerTick;
            _audioEngine.HighFrameRateMode = _settings.SmoothVisualizer;
            _meterTimer.Start();

            // Subscribe to OS power/display events so sleep/wake and monitor unplug recover seamlessly
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        }

        private bool IsFullScreenActive => _fullScreenForm != null && !_fullScreenForm.IsDisposed && _fullScreenForm.Visible;
        private bool IsUndockedActive => _undockedForm != null && !_undockedForm.IsDisposed && _undockedForm.Visible;
        private bool IsDockedLargeVisible => _settings.LargeVisualization && !_settings.LargeVisualizerUndocked;

        private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
        {
            if (IsDisposed) return;

            if (e.Mode == PowerModes.Suspend)
            {
                if (IsHandleCreated)
                {
                    try
                    {
                        BeginInvoke(() =>
                        {
                            if (IsDisposed) return;
                            _meterTimer.Stop();
                            EnableHighResTimer(false);
                            _audioEngine.SetCaptureActivity(outputCaptureActive: false, inputCaptureActive: false);
                            _largeVisualizer.ReleaseGpuResources();
                            _undockedForm?.ReleaseGpuResources();
                            _fullScreenForm?.ReleaseGpuResources();
                        });
                    }
                    catch
                    {
                    }
                }
            }
            else if (e.Mode == PowerModes.Resume)
            {
                _audioEngine.RequestRebind();
                if (IsHandleCreated)
                {
                    try
                    {
                        BeginInvoke(() =>
                        {
                            if (IsDisposed) return;
                            _lastFrameSeconds = _frameClock.Elapsed.TotalSeconds;
                            _isIdleRender = false;
                            PositionWindowSafely();
                            if ((Visible || IsFullScreenActive || IsUndockedActive) && !_meterTimer.Enabled)
                            {
                                _meterTimer.Start();
                            }
                            ApplyVisualizerFrameRateMode();
                        });
                    }
                    catch
                    {
                    }
                }
            }
        }

        private void OnDisplaySettingsChanged(object? sender, EventArgs e)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(() =>
                {
                    if (IsDisposed) return;
                    // Ensure main and undocked windows are never stranded off-screen after monitor sleep/disconnect
                    var rect = new Rectangle(Location, Size);
                    if (!Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(rect)))
                    {
                        PositionWindowSafely();
                    }

                    if (IsUndockedActive && _undockedForm != null)
                    {
                        var uRect = _undockedForm.Bounds;
                        if (!Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(uRect)))
                        {
                            _undockedForm.Bounds = ResolveUndockedBounds();
                        }
                    }
                });
            }
            catch
            {
            }
        }

        private void ApplyVisualizerFrameRateMode()
        {
            if (IsDisposed || _audioEngine == null || _meterTimer == null || !IsHandleCreated) return;

            bool fullScreenActive = IsFullScreenActive;
            bool undockedActive = IsUndockedActive && _undockedForm!.WindowState != FormWindowState.Minimized;
            bool mainVisible = Visible && WindowState != FormWindowState.Minimized;
            bool anyVisible = mainVisible || fullScreenActive || undockedActive;
            bool smooth = _settings.SmoothVisualizer || fullScreenActive;

            _audioEngine.HighFrameRateMode = smooth;
            _meterTimer.Interval = smooth ? SmoothFrameIntervalMs : StandardFrameIntervalMs;

            if (anyVisible)
            {
                if (!_meterTimer.Enabled)
                {
                    _lastFrameSeconds = _frameClock.Elapsed.TotalSeconds;
                    _isIdleRender = false;
                    _meterTimer.Start();
                }
            }
            else if (_meterTimer.Enabled)
            {
                _meterTimer.Stop();
            }

            EnableHighResTimer(smooth && anyVisible);

            bool needOutputCapture = (mainVisible && _settings.OutputVisualizerEnabled)
                || fullScreenActive
                || undockedActive
                || (mainVisible && IsDockedLargeVisible);
            bool needInputCapture = mainVisible;
            _audioEngine.SetCaptureActivity(needOutputCapture, needInputCapture);
        }

        private void EnableHighResTimer(bool enable)
        {
            if (enable && !_highResTimerActive)
            {
                timeBeginPeriod(1);
                _highResTimerActive = true;
            }
            else if (!enable && _highResTimerActive)
            {
                timeEndPeriod(1);
                _highResTimerActive = false;
            }
        }

        private int S(float logicalPx) => (int)MathF.Round(logicalPx * (DeviceDpi / 96f));

        private void ApplyDpiLayout()
        {
            SuspendLayout();

            int targetHeight = IsDockedLargeVisible ? S(388) : S(152);
            ClientSize = new Size(S(486), targetHeight);

            _btnSettings.SetBounds(S(370), S(4), S(26), S(22));
            _btnPin.SetBounds(S(398), S(4), S(26), S(22));
            _btnMinimize.SetBounds(S(426), S(4), S(26), S(22));
            _btnClose.SetBounds(S(454), S(4), S(26), S(22));

            _lblOutputDevice.SetBounds(S(12), S(33), S(316), S(15));
            _btnSpeaker.SetBounds(S(12), S(50), S(48), S(56));
            _btnSpeakerMute.SetBounds(S(12), S(112), S(48), S(28));
            _volumeBar.SetBounds(S(70), S(49), S(160), S(24));
            _balanceBar.SetBounds(S(234), S(49), S(94), S(24));
            _equalizer.SetBounds(S(70), S(76), S(258), S(64));

            _lblInputDevice.SetBounds(S(348), S(33), S(126), S(15));
            _btnMic.SetBounds(S(348), S(50), S(48), S(56));
            _btnMicMute.SetBounds(S(348), S(112), S(48), S(28));
            _micGainBar.SetBounds(S(406), S(49), S(68), S(24));
            _inputMeter.SetBounds(S(406), S(76), S(68), S(64));

            _equalizer.Enabled = true;
            _largeVisualizer.Visible = IsDockedLargeVisible;
            _largeVisualizer.SetBounds(S(12), S(156), S(462), S(220));

            ResumeLayout(true);
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (!IsDisposed && IsHandleCreated && _audioEngine != null && _meterTimer != null && _largeVisualizer != null)
            {
                if (WindowState == FormWindowState.Minimized)
                {
                    _largeVisualizer.ReleaseGpuResources();
                }
                ApplyVisualizerFrameRateMode();
            }
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            ApplyDpiLayout();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                const int CS_DROPSHADOW = 0x00020000;
                cp.ClassStyle |= CS_DROPSHADOW;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyModernWindowChrome(Handle);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (!_initialUndockApplied)
            {
                _initialUndockApplied = true;
                if (_settings.LargeVisualization && _settings.LargeVisualizerUndocked)
                {
                    SetLargeVisualizerUndocked(true, persist: false);
                }
            }
            ApplyVisualizerFrameRateMode();
        }

        private static int ResolveSavedEqualizerIndex(AppSettings settings)
        {
            if (!string.IsNullOrWhiteSpace(settings.EqualizerModeName))
            {
                string savedName = settings.EqualizerModeName.Trim();
                // Exact match against current 7 simplified names
                for (int i = 0; i < GraphicEqualizerControl.AllPresets.Count; i++)
                {
                    if (string.Equals(GraphicEqualizerControl.AllPresets[i].DisplayName, savedName, StringComparison.OrdinalIgnoreCase))
                    {
                        return i;
                    }
                }

                // Graceful migration from legacy preset names (e.g., "Studio Teal • Peak Hold", "Classic Console • No Peak", "Arctic Minimal")
                int sep = savedName.IndexOf('\u2022');
                string baseName = (sep >= 0 ? savedName[..sep] : savedName).Trim();
                (OutputVisualizerStyle Style, GraphicEqColorScheme? Scheme, bool SolidDefault)? migratedMap = baseName.ToLowerInvariant() switch
                {
                    "analog vu" => (OutputVisualizerStyle.AnalogVu, null, false),
                    "modern vu" => (OutputVisualizerStyle.ModernVu, null, false),
                    "graphic equalizer" => (OutputVisualizerStyle.GraphicEqualizer, null, false),
                    "studio" or "studio teal" => (OutputVisualizerStyle.GraphicEqualizer, GraphicEqColorScheme.Studio, false),
                    "console" or "classic console" => (OutputVisualizerStyle.GraphicEqualizer, GraphicEqColorScheme.Console, false),
                    "sunset ember" => (OutputVisualizerStyle.GraphicEqualizer, GraphicEqColorScheme.SunsetEmber, false),
                    "arctic minimal" => (OutputVisualizerStyle.GraphicEqualizer, GraphicEqColorScheme.ArcticMinimal, true),
                    "mirror stereo" => (OutputVisualizerStyle.MirrorStereo, null, false),
                    _ => null
                };

                if (migratedMap.HasValue)
                {
                    var (style, scheme, solidDefault) = migratedMap.Value;
                    bool hasExisting = settings.PerStyleOutputOptions != null && settings.PerStyleOutputOptions.ContainsKey(style.ToString());
                    if (!hasExisting)
                    {
                        var opts = OutputVisualizerOptions.DefaultFor(style);
                        if (scheme.HasValue) opts.ColorScheme = scheme.Value;
                        if (solidDefault) opts.SolidBars = true;
                        if (savedName.Contains("No Peak", StringComparison.OrdinalIgnoreCase)) opts.PeakHoldEnabled = false;
                        settings.SetOutputStyleOptions(style, opts);
                    }
                    return (int)style;
                }
            }

            return Math.Clamp(settings.EqualizerModeIndex, 0, GraphicEqualizerControl.PresetCount - 1);
        }

        private static int ResolveSavedLargeStyleIndex(AppSettings settings)
        {
            if (!string.IsNullOrWhiteSpace(settings.LargeVisualizerStyleName))
            {
                for (int i = 0; i < LargeVisualizerControl.StyleNames.Length; i++)
                {
                    if (string.Equals(LargeVisualizerControl.StyleNames[i], settings.LargeVisualizerStyleName, StringComparison.OrdinalIgnoreCase))
                    {
                        return i;
                    }
                }
            }
            return settings.LargeVisualizerStyleIndex;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Program.WM_SHOWME)
            {
                ShowAndActivate();
                return;
            }

            if (m.Msg == WM_EXITSIZEMOVE && Visible && WindowState == FormWindowState.Normal)
            {
                _settings.WindowX = Location.X;
                _settings.WindowY = Location.Y;
                _settings.Save();
            }

            base.WndProc(ref m);
        }

        private void PositionWindowSafely()
        {
            if (_settings.WindowX.HasValue && _settings.WindowY.HasValue)
            {
                var saved = new Point(_settings.WindowX.Value, _settings.WindowY.Value);
                var rect = new Rectangle(saved, Size);
                bool onAnyScreen = Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(rect));
                if (onAnyScreen)
                {
                    Location = saved;
                    return;
                }
            }

            // Default: unobtrusive bottom-right corner above the Windows taskbar
            Rectangle workArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1280, 720);
            Location = new Point(workArea.Right - Width - S(16), workArea.Bottom - Height - S(16));
        }

        private void OnAudioEngineStateChanged()
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (Interlocked.Exchange(ref _uiSyncPending, 1) == 1) return;

            try
            {
                BeginInvoke(() =>
                {
                    Interlocked.Exchange(ref _uiSyncPending, 0);
                    SyncAudioStateToUi();
                });
            }
            catch
            {
                Interlocked.Exchange(ref _uiSyncPending, 0);
            }
        }

        private void SyncAudioStateToUi()
        {
            if (IsDisposed) return;

            float vol = _audioEngine.OutputVolume;
            float balance = _audioEngine.OutputBalance;
            bool hasStereo = _audioEngine.HasStereoOutput;
            bool outMuted = _audioEngine.OutputMuted;
            float inVol = _audioEngine.InputVolume;
            bool inMuted = _audioEngine.InputMuted;

            if (!_volumeBar.IsDragging)
            {
                _volumeBar.Volume = vol;
            }
            _volumeBar.IsMuted = outMuted;
            if (!_balanceBar.IsDragging)
            {
                _balanceBar.Balance = balance;
            }
            _balanceBar.Enabled = hasStereo;
            _balanceBar.IsMuted = outMuted;

            _btnSpeaker.Volume = vol;
            _btnSpeaker.IsMuted = outMuted;
            _btnSpeakerMute.IsMuted = outMuted;
            _equalizer.IsMuted = outMuted;
            _largeVisualizer.IsMuted = outMuted;

            _btnMic.IsMuted = inMuted;
            _btnMicMute.IsMuted = inMuted;
            if (!_micGainBar.IsDragging)
            {
                _micGainBar.Volume = inVol;
            }
            _micGainBar.IsMuted = inMuted;
            _micGainBar.Enabled = _audioEngine.HasInputDevice;
            _inputMeter.IsMuted = inMuted;

            string outName = _audioEngine.CurrentOutputDeviceName;
            string inName = _audioEngine.CurrentInputDeviceName;

            if (!string.Equals(_lblOutputDevice.Text, outName, StringComparison.Ordinal))
            {
                _lblOutputDevice.Text = outName;
            }

            if (!string.Equals(_lblInputDevice.Text, inName, StringComparison.Ordinal))
            {
                _lblInputDevice.Text = inName;
            }

            _trayMuteOutputItem.Checked = outMuted;
            _trayMuteInputItem.Checked = inMuted;

            int pct = (int)MathF.Round(vol * 100f);
            string trayTip = $"Soundflower \u2022 {(outMuted ? "Muted" : $"{pct}%")}";
            string clampedTrayTip = trayTip.Length <= 63 ? trayTip : trayTip[..63];
            if (!string.Equals(_trayIcon.Text, clampedTrayTip, StringComparison.Ordinal))
            {
                _trayIcon.Text = clampedTrayTip;
            }

            if (_lastTrayMutedState != outMuted)
            {
                _lastTrayMutedState = outMuted;
                UpdateTrayIcon(outMuted);
            }

            Invalidate(new Rectangle(0, 0, S(160), S(30)));
        }

        private void UpdateTrayIcon(bool outputMuted)
        {
            var nextIcon = Theme.CreateTrayIcon(outputMuted);
            var oldIcon = _currentTrayIcon;
            _currentTrayIcon = nextIcon;
            _trayIcon.Icon = nextIcon;
            oldIcon?.Dispose();
        }

        private void OnMeterTimerTick(object? sender, EventArgs e)
        {
            bool fullScreenOpen = IsFullScreenActive;
            bool undockedOpen = IsUndockedActive && _undockedForm!.WindowState != FormWindowState.Minimized;
            bool mainVisible = Visible && WindowState != FormWindowState.Minimized;
            if (IsDisposed || (!mainVisible && !fullScreenOpen && !undockedOpen)) return;

            double nowSec = _frameClock.Elapsed.TotalSeconds;
            float dt = (float)Math.Clamp(nowSec - _lastFrameSeconds, 0.002, 0.1);
            _lastFrameSeconds = nowSec;

            // Update input mixing desk meter and compact output visualizer whenever main window is visible
            if (mainVisible)
            {
                _audioEngine.GetInputMeterState(dt, out float inL, out float inR, out float inPeakL, out float inPeakR);
                bool outVizEnabled = _settings.OutputVisualizerEnabled;
                if (outVizEnabled)
                {
                    _audioEngine.CopyOutputSpectrum(dt, _eqLeft, _eqLeftPeak, _eqRight, _eqRightPeak);
                }

                bool hasActiveSignal = inL > -47.9f || inR > -47.9f || inPeakL > -47.9f || inPeakR > -47.9f;
                if (!hasActiveSignal && outVizEnabled)
                {
                    for (int i = 0; i < _eqLeft.Length; i++)
                    {
                        if (_eqLeft[i] > 0.005f || _eqRight[i] > 0.005f || _eqLeftPeak[i] > 0.005f || _eqRightPeak[i] > 0.005f)
                        {
                            hasActiveSignal = true;
                            break;
                        }
                    }
                }

                bool eqAnimating = outVizEnabled && _equalizer.IsAnimating;
                if (hasActiveSignal || eqAnimating || !_isIdleRender)
                {
                    if (outVizEnabled)
                    {
                        _equalizer.UpdateSpectrum(_eqLeft, _eqLeftPeak, _eqRight, _eqRightPeak);
                    }
                    _inputMeter.UpdateLevels(inL, inR, inPeakL, inPeakR);
                    _isIdleRender = !hasActiveSignal && !eqAnimating;
                }
            }

            // Update Large Visualization (Full Screen, Undocked, or Docked — never double-rendered)
            if (fullScreenOpen)
            {
                _audioEngine.CopyLargeVisualizerFrame(dt, _largeFrame);
                _fullScreenForm!.UpdateVisualizer(dt, _largeFrame, _audioEngine.OutputMuted);
            }
            else if (undockedOpen)
            {
                _audioEngine.CopyLargeVisualizerFrame(dt, _largeFrame);
                _undockedForm!.UpdateVisualizer(dt, _largeFrame, _audioEngine.OutputMuted);
            }
            else if (IsDockedLargeVisible && _largeVisualizer.Visible && mainVisible)
            {
                _audioEngine.CopyLargeVisualizerFrame(dt, _largeFrame);
                _largeVisualizer.UpdateFrame(dt, _largeFrame);
            }
        }

        private void OnEqualizerVisualizationChanged(object? sender, EventArgs e)
        {
            _settings.OutputVisualizerEnabled = true;
            _equalizer.IsVisualizerOff = false;
            _settings.EqualizerModeIndex = _equalizer.ModeIndex;
            _settings.EqualizerModeName = _equalizer.CurrentPreset.DisplayName;
            _equalizer.Options = _settings.GetOutputStyleOptions(_equalizer.CurrentStyleId);
            _settings.Save();
            ApplyVisualizerFrameRateMode();
            SyncSettingsMenuChecks();
            _isIdleRender = false;
        }

        private void SetOutputVisualizerEnabled(bool enabled)
        {
            if (_settings.OutputVisualizerEnabled == enabled) return;

            _settings.OutputVisualizerEnabled = enabled;
            _equalizer.IsVisualizerOff = !enabled;
            _settings.Save();
            ApplyVisualizerFrameRateMode();
            SyncSettingsMenuChecks();
            _isIdleRender = false;
        }

        private void UpdateActiveOutputStyleOptions(Func<OutputVisualizerOptions, OutputVisualizerOptions> transform)
        {
            OutputVisualizerStyle activeOut = _equalizer.CurrentStyleId;
            OutputVisualizerOptions next = transform(_settings.GetOutputStyleOptions(activeOut));
            _settings.SetOutputStyleOptions(activeOut, next);
            _settings.Save();

            _equalizer.Options = next;
            SyncSettingsMenuChecks();
            _isIdleRender = false;
        }

        private void ResetActiveOutputStyleOptions()
        {
            OutputVisualizerStyle activeOut = _equalizer.CurrentStyleId;
            _settings.ResetOutputStyleOptions(activeOut);
            _settings.Save();

            _equalizer.Options = _settings.GetOutputStyleOptions(activeOut);
            SyncSettingsMenuChecks();
            _isIdleRender = false;
        }

        private void ShowSettingsMenu()
        {
            SyncSettingsMenuChecks();
            Point screenPos = _btnSettings.PointToScreen(new Point(_btnSettings.Width, _btnSettings.Height + S(4)));
            _settingsMenu.Show(screenPos, ToolStripDropDownDirection.BelowLeft);
        }

        private void SyncSettingsMenuChecks()
        {
            bool fullScreenOpen = IsFullScreenActive;

            _settingsSmoothVisualizerItem.Checked = _settings.SmoothVisualizer;
            _settingsUndockVisualizerItem.Enabled = _settings.LargeVisualization && !fullScreenOpen;
            _settingsUndockVisualizerItem.Checked = _settings.LargeVisualization && _settings.LargeVisualizerUndocked && !fullScreenOpen;
            bool ambientActive = _settings.LargeVisualization && _settings.LargeVisualizerUndocked && _settings.AmbientOverlayEnabled && !fullScreenOpen;
            _settingsAmbientOverlayItem.Enabled = !fullScreenOpen;
            _settingsAmbientOverlayItem.Checked = ambientActive;
            _trayAmbientOverlayItem.Enabled = !fullScreenOpen;
            _trayAmbientOverlayItem.Checked = ambientActive;
            _settingsAmbientOpacityMenu.Enabled = ambientActive;
            double[] ambientOpacityValues = [0.50, 0.70, 0.85, 1.00];
            for (int i = 0; i < _ambientOpacityItems.Length; i++)
            {
                _ambientOpacityItems[i].Checked = Math.Abs(_settings.AmbientOverlayOpacity - ambientOpacityValues[i]) < 0.06;
            }
            _settingsFullScreenItem.Checked = fullScreenOpen;
            _settingsGpuAccelerationItem.Checked = _settings.GpuAcceleration;
            _settingsStartAutoItem.Checked = _settings.StartAutomatically;
            _settingsPinItem.Checked = TopMost;
            _trayPinItem.Checked = TopMost;

            _settingsVisualizerSubmenu.Enabled = true;
            bool outEnabled = _settings.OutputVisualizerEnabled;
            _settingsOutputVisualizerOffItem.Checked = !outEnabled;

            for (int i = 0; i < _outputVisualizerPresetItems.Length; i++)
            {
                _outputVisualizerPresetItems[i].Checked = outEnabled && (i == _equalizer.ModeIndex);
            }

            // Dynamic per-style Output Visualizer settings directly inside the Output Visualizer menu
            OutputVisualizerStyle activeOutStyle = _equalizer.CurrentStyleId;
            OutputVisualizerOptions outOpts = _settings.GetOutputStyleOptions(activeOutStyle);
            bool outIsVu = outEnabled && activeOutStyle is OutputVisualizerStyle.AnalogVu or OutputVisualizerStyle.ModernVu;
            bool outIsEq = outEnabled && activeOutStyle == OutputVisualizerStyle.GraphicEqualizer;
            bool outHasBarStyle = outEnabled && activeOutStyle is OutputVisualizerStyle.GraphicEqualizer or OutputVisualizerStyle.MirrorStereo;

            _outSettingsSep1.Available = outEnabled;
            _outColorSchemeMenu.Available = outIsEq;
            _outSensitivityMenu.Available = outEnabled;
            _outVuBallisticsMenu.Available = outIsVu;
            _outBarStyleMenu.Available = outHasBarStyle;
            _outSettingsSep2.Available = outEnabled;
            _outPeakHoldItem.Available = outEnabled;
            _outPeakHoldItem.Text = outIsVu ? "Peak Hold Needle" : "Peak Hold";
            _outPeakClipLedItem.Available = outIsVu;
            _outDialGlowItem.Available = outIsVu;
            if (outIsVu)
            {
                _outDialGlowItem.Text = activeOutStyle == OutputVisualizerStyle.ModernVu ? "Teal Dial Glow" : "Warm Backlight Glow";
            }
            _outSettingsSep3.Available = outEnabled;
            _outResetDefaultsItem.Available = outEnabled;

            for (int i = 0; i < _outColorSchemeItems.Length; i++)
            {
                _outColorSchemeItems[i].Checked = ((int)outOpts.ColorScheme == i);
            }
            for (int i = 0; i < _outSensitivityItems.Length; i++)
            {
                _outSensitivityItems[i].Checked = ((int)outOpts.Sensitivity == i);
            }
            for (int i = 0; i < _outVuBallisticsItems.Length; i++)
            {
                _outVuBallisticsItems[i].Checked = ((int)outOpts.VuBallistics == i);
            }
            _outBarStyleItems[0].Checked = !outOpts.SolidBars;
            _outBarStyleItems[1].Checked = outOpts.SolidBars;
            _outPeakHoldItem.Checked = outOpts.PeakHoldEnabled;
            _outPeakClipLedItem.Checked = outOpts.PeakClipLedEnabled;
            _outDialGlowItem.Checked = outOpts.DialGlowEnabled;

            _settingsLargeVisualizerOffItem.Checked = !_settings.LargeVisualization;
            for (int i = 0; i < _largeVisualizerStyleItems.Length; i++)
            {
                _largeVisualizerStyleItems[i].Checked = _settings.LargeVisualization && (i == _largeVisualizer.StyleIndex);
            }
            _settingsProAudioSubmenu.Checked = _settings.LargeVisualization && IsProAudioLargeStyle(_largeVisualizer.CurrentStyle);
        }

        private void PopulateOrSyncLargeStyleSubmenu(ToolStripMenuItem styleItem, LargeVisualizerStyle style)
        {
            if (styleItem.Tag is not Action syncChecks)
            {
                // Dispose the lightweight placeholder item on first open
                while (styleItem.DropDownItems.Count > 0)
                {
                    ToolStripItem placeholder = styleItem.DropDownItems[0];
                    styleItem.DropDownItems.RemoveAt(0);
                    placeholder.Dispose();
                }

                StyleSettingsMetadata meta = LargeVisualizerOptions.GetMetadata(style);
                LargeVisualizerCapabilities caps = meta.Capabilities;
                bool isOsc = caps.HasFlag(LargeVisualizerCapabilities.OscilloscopeCrt);
                bool isVu = style is LargeVisualizerStyle.AnalogVuMeters or LargeVisualizerStyle.ModernVuMeters;
                var syncActions = new List<Action>();

                if (isOsc)
                {
                    var phosphorMenu = CreateDarkSubmenu("Phosphor Color");
                    var phosphorItems = new ToolStripMenuItem[OscilloscopeCrtOptions.PhosphorDisplayNames.Length];
                    for (int i = 0; i < OscilloscopeCrtOptions.PhosphorDisplayNames.Length; i++)
                    {
                        OscilloscopePhosphorColor colorChoice = (OscilloscopePhosphorColor)i;
                        var item = new ToolStripMenuItem(
                            OscilloscopeCrtOptions.PhosphorDisplayNames[i],
                            null,
                            (_, _) => UpdateOscilloscopeCrtOptions(o => { o.PhosphorColor = colorChoice; return o; }));
                        phosphorItems[i] = item;
                        phosphorMenu.DropDownItems.Add(item);
                    }

                    var persistenceMenu = CreateDarkSubmenu("Persistence");
                    var persistenceItems = new ToolStripMenuItem[OscilloscopeCrtOptions.PersistenceDisplayNames.Length];
                    for (int i = 0; i < OscilloscopeCrtOptions.PersistenceDisplayNames.Length; i++)
                    {
                        OscilloscopePersistence persChoice = (OscilloscopePersistence)i;
                        var item = new ToolStripMenuItem(
                            OscilloscopeCrtOptions.PersistenceDisplayNames[i],
                            null,
                            (_, _) => UpdateOscilloscopeCrtOptions(o => { o.Persistence = persChoice; return o; }));
                        persistenceItems[i] = item;
                        persistenceMenu.DropDownItems.Add(item);
                    }

                    var glowItem = new ToolStripMenuItem("Phosphor Glow", null, (_, _) => UpdateOscilloscopeCrtOptions(o => { o.GlowEnabled = !o.GlowEnabled; return o; }));
                    var burnInItem = new ToolStripMenuItem("Phosphor Burn-In", null, (_, _) => UpdateOscilloscopeCrtOptions(o => { o.BurnInEnabled = !o.BurnInEnabled; return o; }));
                    var scanlinesItem = new ToolStripMenuItem("CRT Scanlines", null, (_, _) => UpdateOscilloscopeCrtOptions(o => { o.ScanlinesEnabled = !o.ScanlinesEnabled; return o; }));
                    var phosphorMaskItem = new ToolStripMenuItem("Phosphor Mask", null, (_, _) => UpdateOscilloscopeCrtOptions(o => { o.PhosphorMaskEnabled = !o.PhosphorMaskEnabled; return o; }));
                    var graticuleItem = new ToolStripMenuItem("Graticule Grid", null, (_, _) => UpdateOscilloscopeCrtOptions(o => { o.GraticuleEnabled = !o.GraticuleEnabled; return o; }));

                    styleItem.DropDownItems.AddRange(
                    [
                        phosphorMenu,
                        persistenceMenu,
                        new ToolStripSeparator(),
                        glowItem,
                        burnInItem,
                        scanlinesItem,
                        phosphorMaskItem,
                        graticuleItem
                    ]);

                    syncActions.Add(() =>
                    {
                        OscilloscopeCrtOptions crt = _settings.ToOscilloscopeCrtOptions();
                        for (int i = 0; i < phosphorItems.Length; i++) phosphorItems[i].Checked = ((int)crt.PhosphorColor == i);
                        for (int i = 0; i < persistenceItems.Length; i++) persistenceItems[i].Checked = ((int)crt.Persistence == i);
                        glowItem.Checked = crt.GlowEnabled;
                        burnInItem.Checked = crt.BurnInEnabled;
                        scanlinesItem.Checked = crt.ScanlinesEnabled;
                        phosphorMaskItem.Checked = crt.PhosphorMaskEnabled;
                        graticuleItem.Checked = crt.GraticuleEnabled;
                    });
                }
                else
                {
                    bool hasSubmenus = false;

                    if (meta.CustomMode2Label != null && meta.CustomMode2Options != null)
                    {
                        var mode2Menu = CreateDarkSubmenu(meta.CustomMode2Label);
                        var mode2Items = new ToolStripMenuItem[meta.CustomMode2Options.Length];
                        for (int i = 0; i < meta.CustomMode2Options.Length; i++)
                        {
                            int choice = i;
                            var item = new ToolStripMenuItem(
                                meta.CustomMode2Options[i],
                                null,
                                (_, _) => UpdateStyleOptions(style, o => { o.CustomMode2 = choice; return o; }));
                            mode2Items[i] = item;
                            mode2Menu.DropDownItems.Add(item);
                        }
                        styleItem.DropDownItems.Add(mode2Menu);
                        hasSubmenus = true;
                        syncActions.Add(() =>
                        {
                            int cur = _settings.GetStyleOptions(style).CustomMode2;
                            for (int i = 0; i < mode2Items.Length; i++) mode2Items[i].Checked = (cur == i);
                        });
                    }

                    if (meta.CustomModeLabel != null && meta.CustomModeOptions != null)
                    {
                        var modeMenu = CreateDarkSubmenu(meta.CustomModeLabel);
                        var modeItems = new ToolStripMenuItem[meta.CustomModeOptions.Length];
                        for (int i = 0; i < meta.CustomModeOptions.Length; i++)
                        {
                            int choice = i;
                            var item = new ToolStripMenuItem(
                                meta.CustomModeOptions[i],
                                null,
                                (_, _) => UpdateStyleOptions(style, o => { o.CustomMode = choice; return o; }));
                            modeItems[i] = item;
                            modeMenu.DropDownItems.Add(item);
                        }
                        styleItem.DropDownItems.Add(modeMenu);
                        hasSubmenus = true;
                        syncActions.Add(() =>
                        {
                            int cur = _settings.GetStyleOptions(style).CustomMode;
                            for (int i = 0; i < modeItems.Length; i++) modeItems[i].Checked = (cur == i);
                        });
                    }

                    if (meta.CustomMode3Label != null && meta.CustomMode3Options != null)
                    {
                        var mode3Menu = CreateDarkSubmenu(meta.CustomMode3Label);
                        var mode3Items = new ToolStripMenuItem[meta.CustomMode3Options.Length];
                        for (int i = 0; i < meta.CustomMode3Options.Length; i++)
                        {
                            int choice = i;
                            var item = new ToolStripMenuItem(
                                meta.CustomMode3Options[i],
                                null,
                                (_, _) => UpdateStyleOptions(style, o => { o.CustomMode3 = choice; return o; }));
                            mode3Items[i] = item;
                            mode3Menu.DropDownItems.Add(item);
                        }
                        styleItem.DropDownItems.Add(mode3Menu);
                        hasSubmenus = true;
                        syncActions.Add(() =>
                        {
                            int cur = _settings.GetStyleOptions(style).CustomMode3;
                            for (int i = 0; i < mode3Items.Length; i++) mode3Items[i].Checked = (cur == i);
                        });
                    }

                    if (caps.HasFlag(LargeVisualizerCapabilities.ColorTheme))
                    {
                        var colorMenu = CreateDarkSubmenu("Color Theme");
                        var colorItems = new ToolStripMenuItem[LargeVisualizerOptions.ColorThemeNames.Length];
                        for (int i = 0; i < LargeVisualizerOptions.ColorThemeNames.Length; i++)
                        {
                            LargeVisualizerColorTheme choice = (LargeVisualizerColorTheme)i;
                            var item = new ToolStripMenuItem(
                                LargeVisualizerOptions.ColorThemeNames[i],
                                null,
                                (_, _) => UpdateStyleOptions(style, o => { o.ColorTheme = choice; return o; }));
                            colorItems[i] = item;
                            colorMenu.DropDownItems.Add(item);
                        }
                        styleItem.DropDownItems.Add(colorMenu);
                        hasSubmenus = true;
                        syncActions.Add(() =>
                        {
                            int cur = (int)_settings.GetStyleOptions(style).ColorTheme;
                            for (int i = 0; i < colorItems.Length; i++) colorItems[i].Checked = (cur == i);
                        });
                    }

                    if (caps.HasFlag(LargeVisualizerCapabilities.Sensitivity))
                    {
                        var sensMenu = CreateDarkSubmenu("Sensitivity");
                        var sensItems = new ToolStripMenuItem[LargeVisualizerOptions.SensitivityNames.Length];
                        for (int i = 0; i < LargeVisualizerOptions.SensitivityNames.Length; i++)
                        {
                            LargeVisualizerSensitivity choice = (LargeVisualizerSensitivity)i;
                            var item = new ToolStripMenuItem(
                                LargeVisualizerOptions.SensitivityNames[i],
                                null,
                                (_, _) => UpdateStyleOptions(style, o => { o.Sensitivity = choice; return o; }));
                            sensItems[i] = item;
                            sensMenu.DropDownItems.Add(item);
                        }
                        styleItem.DropDownItems.Add(sensMenu);
                        hasSubmenus = true;
                        syncActions.Add(() =>
                        {
                            int cur = (int)_settings.GetStyleOptions(style).Sensitivity;
                            for (int i = 0; i < sensItems.Length; i++) sensItems[i].Checked = (cur == i);
                        });
                    }

                    if (caps.HasFlag(LargeVisualizerCapabilities.Speed))
                    {
                        var speedMenu = CreateDarkSubmenu(meta.SpeedMenuLabel ?? "Animation Speed");
                        var speedItems = new ToolStripMenuItem[LargeVisualizerOptions.SpeedNames.Length];
                        for (int i = 0; i < LargeVisualizerOptions.SpeedNames.Length; i++)
                        {
                            LargeVisualizerSpeed choice = (LargeVisualizerSpeed)i;
                            var item = new ToolStripMenuItem(
                                LargeVisualizerOptions.SpeedNames[i],
                                null,
                                (_, _) => UpdateStyleOptions(style, o => { o.Speed = choice; return o; }));
                            speedItems[i] = item;
                            speedMenu.DropDownItems.Add(item);
                        }
                        styleItem.DropDownItems.Add(speedMenu);
                        hasSubmenus = true;
                        syncActions.Add(() =>
                        {
                            int cur = (int)_settings.GetStyleOptions(style).Speed;
                            for (int i = 0; i < speedItems.Length; i++) speedItems[i].Checked = (cur == i);
                        });
                    }

                    if (caps.HasFlag(LargeVisualizerCapabilities.VuBallistics))
                    {
                        var vuMenu = CreateDarkSubmenu("VU Meter Ballistics");
                        var vuItems = new ToolStripMenuItem[LargeVisualizerOptions.VuBallisticsNames.Length];
                        for (int i = 0; i < LargeVisualizerOptions.VuBallisticsNames.Length; i++)
                        {
                            VuMeterBallistics choice = (VuMeterBallistics)i;
                            var item = new ToolStripMenuItem(
                                LargeVisualizerOptions.VuBallisticsNames[i],
                                null,
                                (_, _) => UpdateStyleOptions(style, o => { o.VuBallistics = choice; return o; }));
                            vuItems[i] = item;
                            vuMenu.DropDownItems.Add(item);
                        }
                        styleItem.DropDownItems.Add(vuMenu);
                        hasSubmenus = true;
                        syncActions.Add(() =>
                        {
                            int cur = (int)_settings.GetStyleOptions(style).VuBallistics;
                            for (int i = 0; i < vuItems.Length; i++) vuItems[i].Checked = (cur == i);
                        });
                    }

                    var toggleItems = new List<ToolStripMenuItem>();

                    if (meta.CustomToggleALabel != null)
                    {
                        var item = new ToolStripMenuItem(meta.CustomToggleALabel, null, (_, _) => UpdateStyleOptions(style, o => { o.CustomToggleA = !o.CustomToggleA; return o; }));
                        toggleItems.Add(item);
                        syncActions.Add(() => item.Checked = _settings.GetStyleOptions(style).CustomToggleA);
                    }
                    if (meta.CustomToggleBLabel != null)
                    {
                        var item = new ToolStripMenuItem(meta.CustomToggleBLabel, null, (_, _) => UpdateStyleOptions(style, o => { o.CustomToggleB = !o.CustomToggleB; return o; }));
                        toggleItems.Add(item);
                        syncActions.Add(() => item.Checked = _settings.GetStyleOptions(style).CustomToggleB);
                    }
                    if (caps.HasFlag(LargeVisualizerCapabilities.PeakHold))
                    {
                        var item = new ToolStripMenuItem(isVu ? "Peak Clip LED" : "Peak Hold", null, (_, _) => UpdateStyleOptions(style, o => { o.PeakHoldEnabled = !o.PeakHoldEnabled; return o; }));
                        toggleItems.Add(item);
                        syncActions.Add(() => item.Checked = _settings.GetStyleOptions(style).PeakHoldEnabled);
                    }
                    if (caps.HasFlag(LargeVisualizerCapabilities.BeatReactivity))
                    {
                        var item = new ToolStripMenuItem("Beat Pulse Reactivity", null, (_, _) => UpdateStyleOptions(style, o => { o.BeatReactivityEnabled = !o.BeatReactivityEnabled; return o; }));
                        toggleItems.Add(item);
                        syncActions.Add(() => item.Checked = _settings.GetStyleOptions(style).BeatReactivityEnabled);
                    }
                    if (caps.HasFlag(LargeVisualizerCapabilities.MirrorSymmetry))
                    {
                        var item = new ToolStripMenuItem("Symmetric Mirror", null, (_, _) => UpdateStyleOptions(style, o => { o.MirrorSymmetryEnabled = !o.MirrorSymmetryEnabled; return o; }));
                        toggleItems.Add(item);
                        syncActions.Add(() => item.Checked = _settings.GetStyleOptions(style).MirrorSymmetryEnabled);
                    }
                    if (caps.HasFlag(LargeVisualizerCapabilities.HighGlow))
                    {
                        var item = new ToolStripMenuItem("High Glow Intensity", null, (_, _) => UpdateStyleOptions(style, o => { o.HighGlowEnabled = !o.HighGlowEnabled; return o; }));
                        toggleItems.Add(item);
                        syncActions.Add(() => item.Checked = _settings.GetStyleOptions(style).HighGlowEnabled);
                    }

                    if (toggleItems.Count > 0)
                    {
                        if (hasSubmenus)
                        {
                            styleItem.DropDownItems.Add(new ToolStripSeparator());
                        }
                        foreach (var tItem in toggleItems)
                        {
                            styleItem.DropDownItems.Add(tItem);
                        }
                    }
                }

                styleItem.DropDownItems.Add(new ToolStripSeparator());
                styleItem.DropDownItems.Add(new ToolStripMenuItem("Reset to Defaults", null, (_, _) => ResetStyleOptions(style)));

                syncChecks = () =>
                {
                    foreach (Action a in syncActions)
                    {
                        a();
                    }
                };
                styleItem.Tag = syncChecks;
            }

            syncChecks();
        }

        private static bool IsProAudioLargeStyle(LargeVisualizerStyle style) =>
            style is LargeVisualizerStyle.ThermalSpectrogram
                or LargeVisualizerStyle.RtaMasteringAnalyzer
                or LargeVisualizerStyle.AudioTerrain3D;

        private static ToolStripMenuItem CreateDarkSubmenu(string text)
        {
            var menu = new ToolStripMenuItem(text);
            if (menu.DropDown is ToolStripDropDownMenu dropDown)
            {
                dropDown.Renderer = new DeviceMenuRenderer();
                dropDown.ShowImageMargin = true;
                dropDown.ShowCheckMargin = true;
            }
            return menu;
        }

        private void ApplyActiveStyleOptionsToVisualizers()
        {
            LargeVisualizerStyle activeStyle = _largeVisualizer.CurrentStyle;
            LargeVisualizerOptions styleOpts = _settings.GetStyleOptions(activeStyle);
            OscilloscopeCrtOptions crtOpts = _settings.ToOscilloscopeCrtOptions();

            _largeVisualizer.LargeOptions = styleOpts;
            _largeVisualizer.CrtOptions = crtOpts;
            if (_undockedForm != null && !_undockedForm.IsDisposed)
            {
                _undockedForm.LargeOptions = styleOpts;
                _undockedForm.CrtOptions = crtOpts;
            }
            if (_fullScreenForm != null && !_fullScreenForm.IsDisposed)
            {
                _fullScreenForm.LargeOptions = styleOpts;
                _fullScreenForm.CrtOptions = crtOpts;
            }
        }

        private void EnsureLargeStyleActive(LargeVisualizerStyle style)
        {
            if (!_settings.LargeVisualization)
            {
                SetLargeVisualization(true);
            }
            if (_largeVisualizer.CurrentStyle != style)
            {
                _largeVisualizer.SelectStyle((int)style);
            }
        }

        private void UpdateStyleOptions(LargeVisualizerStyle style, Func<LargeVisualizerOptions, LargeVisualizerOptions> transform)
        {
            LargeVisualizerOptions next = transform(_settings.GetStyleOptions(style));
            _settings.SetStyleOptions(style, next);
            _settings.Save();

            EnsureLargeStyleActive(style);
            ApplyActiveStyleOptionsToVisualizers();
            SyncSettingsMenuChecks();
        }

        private void UpdateOscilloscopeCrtOptions(Func<OscilloscopeCrtOptions, OscilloscopeCrtOptions> transform)
        {
            OscilloscopeCrtOptions next = transform(_settings.ToOscilloscopeCrtOptions());
            _settings.ApplyOscilloscopeCrtOptions(next);
            _settings.Save();

            EnsureLargeStyleActive(LargeVisualizerStyle.Oscilloscope);
            ApplyActiveStyleOptionsToVisualizers();
            SyncSettingsMenuChecks();
        }

        private void ResetStyleOptions(LargeVisualizerStyle style)
        {
            _settings.ResetStyleOptions(style);
            _settings.Save();

            EnsureLargeStyleActive(style);
            ApplyActiveStyleOptionsToVisualizers();
            SyncSettingsMenuChecks();
        }

        private void OnLargeVisualizerStyleChanged(object? sender, EventArgs e)
        {
            _settings.LargeVisualizerStyleIndex = _largeVisualizer.StyleIndex;
            _settings.LargeVisualizerStyleName = _largeVisualizer.CurrentStyleName;
            _settings.Save();
            ApplyActiveStyleOptionsToVisualizers();
            SyncSettingsMenuChecks();
            if (_undockedForm != null && !_undockedForm.IsDisposed && _undockedForm.StyleIndex != _largeVisualizer.StyleIndex)
            {
                _undockedForm.SelectStyle(_largeVisualizer.StyleIndex);
            }
            if (_fullScreenForm != null && !_fullScreenForm.IsDisposed && _fullScreenForm.StyleIndex != _largeVisualizer.StyleIndex)
            {
                _fullScreenForm.SelectStyle(_largeVisualizer.StyleIndex);
            }
        }

        private void ToggleGpuAcceleration()
        {
            _settings.GpuAcceleration = !_settings.GpuAcceleration;
            _settings.Save();
            _largeVisualizer.GpuAcceleration = _settings.GpuAcceleration;
            if (_undockedForm != null && !_undockedForm.IsDisposed)
            {
                _undockedForm.GpuAcceleration = _settings.GpuAcceleration;
            }
            if (_fullScreenForm != null && !_fullScreenForm.IsDisposed)
            {
                _fullScreenForm.GpuAcceleration = _settings.GpuAcceleration;
            }
            SyncSettingsMenuChecks();
        }

        private void ToggleStartAutomatically()
        {
            bool desired = !_settings.StartAutomatically;
            if (StartupManager.SetAutoStart(desired))
            {
                _settings.StartAutomatically = desired;
                _settings.Save();
            }
            else
            {
                _settings.StartAutomatically = StartupManager.IsAutoStartEnabled();
            }
            SyncSettingsMenuChecks();
        }

        private void ToggleUndockLargeVisualizer()
        {
            if (!_settings.LargeVisualization || IsFullScreenActive) return;
            SetLargeVisualizerUndocked(!_settings.LargeVisualizerUndocked);
        }

        private void ToggleAmbientOverlay()
        {
            if (IsFullScreenActive) return;
            bool next = !(_settings.LargeVisualization && _settings.LargeVisualizerUndocked && _settings.AmbientOverlayEnabled);
            SetAmbientOverlay(next);
        }

        private void SetAmbientOverlay(bool enabled)
        {
            if (IsFullScreenActive) return;

            _settings.AmbientOverlayEnabled = enabled;
            if (enabled)
            {
                if (!_settings.LargeVisualization)
                {
                    SetLargeVisualization(true);
                }
                if (!_settings.LargeVisualizerUndocked)
                {
                    SetLargeVisualizerUndocked(true, persist: true);
                    return;
                }
                if (_undockedForm != null && !_undockedForm.IsDisposed)
                {
                    _undockedForm.SetAmbientOverlay(true, _settings.AmbientOverlayOpacity);
                }
            }
            else if (_undockedForm != null && !_undockedForm.IsDisposed)
            {
                _undockedForm.SetAmbientOverlay(false, _settings.AmbientOverlayOpacity);
            }

            _settings.Save();
            SyncSettingsMenuChecks();
        }

        private void SetAmbientOverlayOpacity(double opacity)
        {
            _settings.AmbientOverlayOpacity = Math.Clamp(opacity, 0.35, 1.0);
            if (_undockedForm != null && !_undockedForm.IsDisposed && _undockedForm.IsAmbientOverlay)
            {
                _undockedForm.SetAmbientOverlay(true, _settings.AmbientOverlayOpacity);
            }
            _settings.Save();
            SyncSettingsMenuChecks();
        }

        private void SetLargeVisualizerUndocked(bool undocked, bool persist = true)
        {
            if (undocked && (!_settings.LargeVisualization || IsFullScreenActive))
            {
                return;
            }

            if (undocked)
            {
                int oldBottom = Bottom;
                bool wasDockedExpanded = IsDockedLargeVisible;
                _settings.LargeVisualizerUndocked = true;

                if (_undockedForm == null || _undockedForm.IsDisposed)
                {
                    _undockedForm = new UndockedVisualizerForm(
                        ResolveUndockedBounds(),
                        _largeVisualizer.StyleIndex,
                        _audioEngine.OutputMuted,
                        _settings.GpuAcceleration,
                        TopMost,
                        Icon,
                        delta => _audioEngine.StepOutputVolume(delta),
                        () => _audioEngine.ToggleOutputMute());

                    _undockedForm.StyleIndexChanged += (_, idx) =>
                    {
                        if (!IsDisposed)
                        {
                            _largeVisualizer.StyleIndex = idx;
                            _settings.LargeVisualizerStyleIndex = idx;
                            _settings.LargeVisualizerStyleName = _largeVisualizer.CurrentStyleName;
                            _settings.Save();
                            ApplyActiveStyleOptionsToVisualizers();
                            SyncSettingsMenuChecks();
                        }
                    };

                    _undockedForm.DockRequested += (_, _) =>
                    {
                        if (!IsDisposed)
                        {
                            SetLargeVisualizerUndocked(false);
                        }
                    };

                    _undockedForm.FullScreenToggleRequested += (_, _) =>
                    {
                        if (!IsDisposed)
                        {
                            ToggleFullScreenVisualizer();
                        }
                    };

                    _undockedForm.BoundsChangedByUser += (_, _) =>
                    {
                        if (!IsDisposed && _undockedForm != null && !_undockedForm.IsDisposed)
                        {
                            SaveUndockedBounds(_undockedForm.SaveableBounds);
                            _settings.Save();
                        }
                    };

                    _undockedForm.VisibilityStateChanged += (_, _) =>
                    {
                        if (!IsDisposed)
                        {
                            ApplyVisualizerFrameRateMode();
                        }
                    };
                }

                ApplyDpiLayout();

                // Restore tidy bottom anchor when collapsing docked height near bottom edge
                Rectangle workArea = Screen.FromControl(this).WorkingArea;
                if (wasDockedExpanded && Top + S(388) >= workArea.Bottom - S(24))
                {
                    Top = Math.Min(workArea.Bottom - Height - S(16), oldBottom - Height);
                    _settings.WindowX = Location.X;
                    _settings.WindowY = Location.Y;
                }

                ApplyActiveStyleOptionsToVisualizers();
                _undockedForm.PrepareAndShow(
                    ResolveUndockedBounds(),
                    _largeVisualizer.StyleIndex,
                    _audioEngine.OutputMuted,
                    _settings.GpuAcceleration,
                    TopMost,
                    _settings.AmbientOverlayEnabled,
                    _settings.AmbientOverlayOpacity);

                if (!_meterTimer.Enabled)
                {
                    _lastFrameSeconds = _frameClock.Elapsed.TotalSeconds;
                    _meterTimer.Start();
                }

                if (persist)
                {
                    _settings.Save();
                }
                ApplyVisualizerFrameRateMode();
                SyncSettingsMenuChecks();
                _isIdleRender = false;
            }
            else
            {
                if (_undockedForm != null && !_undockedForm.IsDisposed)
                {
                    if (_undockedForm.Visible)
                    {
                        SaveUndockedBounds(_undockedForm.SaveableBounds);
                    }
                    _undockedForm.SetAmbientOverlay(false, _settings.AmbientOverlayOpacity);
                    _undockedForm.HideUndocked();
                }

                _settings.LargeVisualizerUndocked = false;
                _settings.AmbientOverlayEnabled = false;
                ApplyDpiLayout();

                // Keep re-docked expanded window fully visible above the taskbar
                if (IsDockedLargeVisible)
                {
                    Rectangle workArea = Screen.FromControl(this).WorkingArea;
                    if (Bottom > workArea.Bottom - S(8))
                    {
                        Top = Math.Max(workArea.Top + S(8), workArea.Bottom - Height - S(16));
                        _settings.WindowX = Location.X;
                        _settings.WindowY = Location.Y;
                    }
                }

                if (persist)
                {
                    _settings.Save();
                }
                ApplyVisualizerFrameRateMode();
                SyncSettingsMenuChecks();
                _isIdleRender = false;

                if (!Visible && !IsFullScreenActive)
                {
                    _meterTimer.Stop();
                }
            }
        }

        private void SaveUndockedBounds(Rectangle bounds)
        {
            if (bounds.Width >= 240 && bounds.Height >= 140)
            {
                _settings.UndockedX = bounds.X;
                _settings.UndockedY = bounds.Y;
                _settings.UndockedWidth = bounds.Width;
                _settings.UndockedHeight = bounds.Height;
            }
        }

        private Rectangle ResolveUndockedBounds()
        {
            if (_settings.UndockedX.HasValue && _settings.UndockedY.HasValue &&
                _settings.UndockedWidth.HasValue && _settings.UndockedHeight.HasValue)
            {
                var saved = new Rectangle(
                    _settings.UndockedX.Value,
                    _settings.UndockedY.Value,
                    Math.Max(320, _settings.UndockedWidth.Value),
                    Math.Max(180, _settings.UndockedHeight.Value));

                if (Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(saved)))
                {
                    return saved;
                }
            }

            Rectangle workArea = Screen.FromControl(this).WorkingArea;
            int w = Math.Min(S(760), workArea.Width - S(40));
            int h = Math.Min(S(440), workArea.Height - S(40));
            int x = workArea.Left + (workArea.Width - w) / 2;
            int y = workArea.Top + (workArea.Height - h) / 2;
            return new Rectangle(x, y, Math.Max(320, w), Math.Max(180, h));
        }

        private void ToggleFullScreenVisualizer()
        {
            if (IsFullScreenActive)
            {
                _fullScreenForm!.HideFullScreen();
                return;
            }

            if (!_settings.LargeVisualization)
            {
                SetLargeVisualization(true);
            }

            Screen targetScreen = ResolveFullScreenMonitor();

            // Temporarily hide undocked window while Full Screen is active so GPU resources are not doubled
            if (IsUndockedActive && _undockedForm != null)
            {
                SaveUndockedBounds(_undockedForm.SaveableBounds);
                _undockedForm.HideUndocked();
            }

            if (_fullScreenForm == null || _fullScreenForm.IsDisposed)
            {
                _fullScreenForm = new FullScreenVisualizerForm(
                    targetScreen,
                    _largeVisualizer.StyleIndex,
                    _audioEngine.OutputMuted,
                    _settings.GpuAcceleration,
                    delta => _audioEngine.StepOutputVolume(delta),
                    () => _audioEngine.ToggleOutputMute());

                _fullScreenForm.StyleIndexChanged += (_, idx) =>
                {
                    if (!IsDisposed)
                    {
                        _largeVisualizer.StyleIndex = idx;
                        _settings.LargeVisualizerStyleIndex = idx;
                        _settings.LargeVisualizerStyleName = _largeVisualizer.CurrentStyleName;
                        _settings.Save();
                        ApplyActiveStyleOptionsToVisualizers();
                        SyncSettingsMenuChecks();
                    }
                };

                _fullScreenForm.MonitorChanged += (_, deviceName) =>
                {
                    if (!IsDisposed)
                    {
                        _settings.FullScreenMonitorDeviceName = deviceName;
                        _settings.Save();
                    }
                };

                _fullScreenForm.FullScreenHidden += (_, _) =>
                {
                    if (!IsDisposed)
                    {
                        // Restore undocked window if the visualizer was undocked before entering Full Screen
                        if (_settings.LargeVisualization && _settings.LargeVisualizerUndocked)
                        {
                            SetLargeVisualizerUndocked(true, persist: false);
                        }

                        ApplyVisualizerFrameRateMode();
                        SyncSettingsMenuChecks();
                        if (!Visible && !IsUndockedActive)
                        {
                            _meterTimer.Stop();
                        }
                    }
                };
            }

            ApplyActiveStyleOptionsToVisualizers();
            _fullScreenForm.PrepareAndShow(
                targetScreen,
                _largeVisualizer.StyleIndex,
                _audioEngine.OutputMuted,
                _settings.GpuAcceleration);

            if (!_meterTimer.Enabled)
            {
                _lastFrameSeconds = _frameClock.Elapsed.TotalSeconds;
                _meterTimer.Start();
            }
            ApplyVisualizerFrameRateMode();
            SyncSettingsMenuChecks();
        }

        private void SetLargeVisualization(bool enabled)
        {
            if (_settings.LargeVisualization == enabled) return;

            int oldBottom = Bottom;
            bool wasDockedExpanded = IsDockedLargeVisible;

            if (!enabled)
            {
                if (IsFullScreenActive)
                {
                    _fullScreenForm!.HideFullScreen();
                }
                if (_undockedForm != null && !_undockedForm.IsDisposed)
                {
                    if (_undockedForm.Visible)
                    {
                        SaveUndockedBounds(_undockedForm.SaveableBounds);
                    }
                    _undockedForm.SetAmbientOverlay(false, _settings.AmbientOverlayOpacity);
                    _undockedForm.HideUndocked();
                }
                _settings.LargeVisualizerUndocked = false;
                _settings.AmbientOverlayEnabled = false;
            }

            _settings.LargeVisualization = enabled;
            if (!enabled)
            {
                _largeVisualizer.ReleaseGpuResources();
            }
            _settings.Save();
            ApplyDpiLayout();
            ApplyVisualizerFrameRateMode();
            SyncSettingsMenuChecks();
            _isIdleRender = false;

            // Keep expanded window fully visible above the taskbar
            Rectangle workArea = Screen.FromControl(this).WorkingArea;
            if (IsDockedLargeVisible && Bottom > workArea.Bottom - S(8))
            {
                Top = Math.Max(workArea.Top + S(8), workArea.Bottom - Height - S(16));
            }
            else if (!IsDockedLargeVisible && wasDockedExpanded && Top + S(388) >= workArea.Bottom - S(24))
            {
                // Restore tidy bottom anchor when collapsing near bottom edge
                Top = Math.Min(workArea.Bottom - Height - S(16), oldBottom - Height);
            }

            _settings.WindowX = Location.X;
            _settings.WindowY = Location.Y;
            _settings.Save();
        }

        private Screen ResolveFullScreenMonitor()
        {
            if (!string.IsNullOrWhiteSpace(_settings.FullScreenMonitorDeviceName))
            {
                Screen? saved = Screen.AllScreens.FirstOrDefault(
                    s => string.Equals(s.DeviceName, _settings.FullScreenMonitorDeviceName, StringComparison.OrdinalIgnoreCase));
                if (saved != null)
                {
                    return saved;
                }
            }
            if (IsUndockedActive && _undockedForm != null)
            {
                return Screen.FromControl(_undockedForm);
            }
            return Screen.FromControl(this);
        }

        private void ToggleSmoothVisualizer()
        {
            _settings.SmoothVisualizer = !_settings.SmoothVisualizer;
            _settings.Save();
            ApplyVisualizerFrameRateMode();
            SyncSettingsMenuChecks();
        }

        private void ShowOutputDevicePicker()
        {
            var devices = _audioEngine.GetOutputDevices();
            PopulateAndShowDeviceMenu(_btnSpeaker, "Output Devices", devices, id => _audioEngine.SetDefaultOutputDevice(id));
        }

        private void ShowInputDevicePicker()
        {
            var devices = _audioEngine.GetInputDevices();
            PopulateAndShowDeviceMenu(_btnMic, "Input Devices", devices, id => _audioEngine.SetDefaultInputDevice(id));
        }

        private void PopulateAndShowDeviceMenu(
            Control anchor,
            string headerText,
            IReadOnlyList<AudioDeviceInfo> devices,
            Action<string> onSelect)
        {
            // Explicitly dispose previous ToolStripItems so GDI/component handles never leak over repeated clicks
            while (_devicePickerMenu.Items.Count > 0)
            {
                ToolStripItem oldItem = _devicePickerMenu.Items[0];
                _devicePickerMenu.Items.RemoveAt(0);
                oldItem.Dispose();
            }

            var header = new ToolStripMenuItem(headerText)
            {
                Enabled = false,
                Font = _menuHeaderFont,
                Tag = DeviceMenuRenderer.HeaderTag
            };
            _devicePickerMenu.Items.Add(header);
            _devicePickerMenu.Items.Add(new ToolStripSeparator());

            if (devices.Count == 0)
            {
                _devicePickerMenu.Items.Add(new ToolStripMenuItem("No active devices found") { Enabled = false });
            }
            else
            {
                foreach (var dev in devices)
                {
                    var item = new ToolStripMenuItem(dev.Name)
                    {
                        Checked = dev.IsDefault,
                        Tag = dev.Id
                    };
                    item.Click += (_, _) => onSelect(dev.Id);
                    _devicePickerMenu.Items.Add(item);
                }
            }

            Point screenPos = anchor.PointToScreen(new Point(0, anchor.Height + S(4)));
            _devicePickerMenu.Show(screenPos);
        }

        private void ToggleAlwaysOnTop()
        {
            TopMost = !TopMost;
            _btnPin.IsActive = TopMost;
            if (_undockedForm != null && !_undockedForm.IsDisposed)
            {
                _undockedForm.SetNormalAlwaysOnTop(TopMost);
            }
            _settings.AlwaysOnTop = TopMost;
            _settings.Save();
            SyncSettingsMenuChecks();
        }

        private void HideToTray()
        {
            Hide();
            _largeVisualizer.ReleaseGpuResources();
            bool externalVisualizerOpen = IsFullScreenActive || IsUndockedActive;
            if (!externalVisualizerOpen)
            {
                _meterTimer.Stop();
            }
            ApplyVisualizerFrameRateMode();
            _trayShowHideItem.Text = "Show Soundflower";
        }

        private void ShowAndActivate()
        {
            _lastFrameSeconds = _frameClock.Elapsed.TotalSeconds;
            Show();
            WindowState = FormWindowState.Normal;
            ApplyVisualizerFrameRateMode();
            Activate();
            _trayShowHideItem.Text = "Hide Soundflower";
            _isIdleRender = false;
        }

        private void ToggleWindowVisibility()
        {
            if (Visible)
            {
                HideToTray();
            }
            else
            {
                ShowAndActivate();
            }
        }

        private void OnDragSurfaceMouseDown(object? sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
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

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            _audioEngine.StepOutputVolume(e.Delta > 0 ? 0.02f : -0.02f);
            base.OnMouseWheel(e);
        }

        protected override void OnMove(EventArgs e)
        {
            base.OnMove(e);
            if (Visible && WindowState == FormWindowState.Normal)
            {
                _settings.WindowX = Location.X;
                _settings.WindowY = Location.Y;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (WindowState == FormWindowState.Normal)
            {
                _settings.WindowX = Location.X;
                _settings.WindowY = Location.Y;
            }
            if (_undockedForm != null && !_undockedForm.IsDisposed && _undockedForm.Visible)
            {
                SaveUndockedBounds(_undockedForm.SaveableBounds);
            }
            _settings.AlwaysOnTop = TopMost;
            _settings.EqualizerModeIndex = _equalizer.ModeIndex;
            _settings.EqualizerModeName = _equalizer.CurrentPreset.DisplayName;
            _settings.LargeVisualizerStyleIndex = _largeVisualizer.StyleIndex;
            _settings.LargeVisualizerStyleName = _largeVisualizer.CurrentStyleName;
            _settings.Save();
            base.OnFormClosing(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            int headerH = S(30);
            int divX = S(338);
            int topSectionBottom = S(140);

            // Top drag strip
            g.FillRectangle(_headerBrush, 0, 0, Width, headerH);

            // Header bottom hairline & vertical Output/Input divider
            g.DrawLine(_dividerPen, 0, headerH - 1, Width, headerH - 1);
            g.DrawLine(_dividerPen, divX, S(36), divX, topSectionBottom);

            if (IsDockedLargeVisible)
            {
                // Horizontal hairline separating compact controls from Audio Visualizer stage
                g.DrawLine(_dividerPen, S(12), S(148), Width - S(12), S(148));
            }

            // Subtle status dot + bold uppercase accent title in top-left (matches menu headers)
            float dotSize = S(7);
            float dotY = (headerH - dotSize) * 0.5f;
            g.FillEllipse(_audioEngine.OutputMuted ? _dotMutedBrush : _dotActiveBrush, S(12), dotY, dotSize, dotSize);
            var titleRect = new Rectangle(S(24), 0, S(160), headerH);
            TextRenderer.DrawText(
                g,
                "SOUNDFLOWER",
                _titleFont,
                titleRect,
                Theme.AccentTeal,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            // Subtle outer 1px border
            g.DrawRectangle(_borderPen, 0, 0, Width - 1, Height - 1);
        }

        private void DisposeManagedResources()
        {
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;

            _meterTimer?.Stop();
            var fs = _fullScreenForm;
            _fullScreenForm = null;
            fs?.ClosePermanently();
            var undocked = _undockedForm;
            _undockedForm = null;
            undocked?.ClosePermanently();
            EnableHighResTimer(false);

            if (_audioEngine != null)
            {
                _audioEngine.StateChanged -= OnAudioEngineStateChanged;
                _audioEngine.Dispose();
            }

            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
            }

            _currentTrayIcon?.Dispose();
            _appIcon?.Dispose();
            _devicePickerMenu?.Dispose();
            _settingsMenu?.Dispose();
            _trayMenu?.Dispose();

            _titleFont.Dispose();
            _menuHeaderFont.Dispose();
            _deviceLabelFont.Dispose();
            _menuFont.Dispose();
            _headerBrush.Dispose();
            _dotActiveBrush.Dispose();
            _dotMutedBrush.Dispose();
            _dividerPen.Dispose();
            _borderPen.Dispose();
        }
    }
}
