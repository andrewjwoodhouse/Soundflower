using System.Runtime.InteropServices;

namespace Soundflower.Audio
{
    /// <summary>
    /// Full Windows Core Audio engine handling:
    /// - Output & Input device enumeration and switching
    /// - Real-time bidirectional volume & mute synchronization (keyboard keys, Windows mixer, UI)
    /// - WASAPI loopback capture -> stereo Left/Right graphic equalizer FFT
    /// - WASAPI microphone capture -> stereo Left/Right classic mixing desk level meter
    /// </summary>
    public sealed class WindowsAudioEngine : IDisposable
    {
        private const float InputMinDb = -48f;
        private const float InputMaxDb = 0f;
        private const float InputPeakHoldSeconds = 0.65f;
        private const float InputDecayDbPerSecond = 34f;
        private const float InputPeakFallDbPerSecond = 18f;

        private readonly object _comLock = new();
        private readonly object _inputMeterLock = new();
        private readonly FftSpectrumAnalyzer _spectrum = new();

        private IMMDeviceEnumerator? _enumerator;
        private DeviceNotificationSink? _notificationSink;

        private IMMDevice? _outputDevice;
        private IAudioEndpointVolume? _outputEndpointVolume;
        private VolumeCallbackSink? _outputVolumeSink;
        private IAudioSessionManager2? _outputSessionManager;
        private SessionNotificationSink? _outputSessionSink;
        private volatile bool _useSessionBalance;

        private IMMDevice? _inputDevice;
        private IAudioEndpointVolume? _inputEndpointVolume;
        private VolumeCallbackSink? _inputVolumeSink;

        private readonly CancellationTokenSource _cts = new();
        private readonly ManualResetEventSlim _outputLoopbackReset = new(false);
        private readonly ManualResetEventSlim _inputCaptureReset = new(false);
        private Thread? _outputLoopbackThread;
        private Thread? _inputCaptureThread;

        private volatile bool _disposed;
        private volatile bool _outputCaptureEnabled = true;
        private volatile bool _inputCaptureEnabled = true;
        private int _rebindScheduled;

        // Cached state
        private float _outputVolume;
        private float _outputBalance;
        private bool _hasStereoOutput = true;
        private bool _outputMuted;
        private float _inputVolume;
        private bool _inputMuted;
        private string? _currentOutputId;
        private string _currentOutputName = "No Output Device";
        private string? _currentInputId;
        private string _currentInputName = "No Input Device";

        // Input mixing desk meter state (dB)
        private float _inputTargetLeftDb = InputMinDb;
        private float _inputTargetRightDb = InputMinDb;
        private float _inputDisplayLeftDb = InputMinDb;
        private float _inputDisplayRightDb = InputMinDb;
        private float _inputPeakLeftDb = InputMinDb;
        private float _inputPeakRightDb = InputMinDb;
        private float _inputPeakHoldLeft;
        private float _inputPeakHoldRight;
        private long _lastInputSampleTicks;

        public event Action? StateChanged;

        public float OutputVolume => Volatile.Read(ref _outputVolume);
        public float OutputBalance => Volatile.Read(ref _outputBalance);
        public bool HasStereoOutput => Volatile.Read(ref _hasStereoOutput);
        public bool OutputMuted => Volatile.Read(ref _outputMuted);
        public float InputVolume => Volatile.Read(ref _inputVolume);
        public bool InputMuted => Volatile.Read(ref _inputMuted);
        public string? CurrentOutputDeviceId => Volatile.Read(ref _currentOutputId);
        public string CurrentOutputDeviceName => Volatile.Read(ref _currentOutputName);
        public string? CurrentInputDeviceId => Volatile.Read(ref _currentInputId);
        public string CurrentInputDeviceName => Volatile.Read(ref _currentInputName);
        public bool HasOutputDevice => !string.IsNullOrEmpty(Volatile.Read(ref _currentOutputId));
        public bool HasInputDevice => !string.IsNullOrEmpty(Volatile.Read(ref _currentInputId));
        public bool HighFrameRateMode
        {
            get => _spectrum.HighFrameRateMode;
            set => _spectrum.HighFrameRateMode = value;
        }

        /// <summary>
        /// Dynamically enables/pauses WASAPI loopback & microphone capture streams so Soundflower
        /// consumes near-0% CPU (and releases the Windows mic-in-use indicator) while minimized to tray
        /// or when visualizers are turned off.
        /// </summary>
        public void SetCaptureActivity(bool outputCaptureActive, bool inputCaptureActive)
        {
            bool outChanged = _outputCaptureEnabled != outputCaptureActive;
            bool inChanged = _inputCaptureEnabled != inputCaptureActive;
            _outputCaptureEnabled = outputCaptureActive;
            _inputCaptureEnabled = inputCaptureActive;

            if (_disposed) return;
            try
            {
                if (outChanged) _outputLoopbackReset.Set();
                if (inChanged) _inputCaptureReset.Set();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public WindowsAudioEngine()
        {
            InitializeCoreAudio();
            StartAudioThreads();
        }

        private void InitializeCoreAudio()
        {
            lock (_comLock)
            {
                try
                {
                    _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                    _notificationSink = new DeviceNotificationSink(this);
                    _enumerator.RegisterEndpointNotificationCallback(_notificationSink);

                    BindOutputEndpointLocked();
                    BindInputEndpointLocked();
                }
                catch
                {
                    // Gracefully survive environments without an active audio service
                }
            }
        }

        private void StartAudioThreads()
        {
            _outputLoopbackThread = new Thread(OutputLoopbackWorker)
            {
                Name = "Soundflower.OutputLoopback",
                IsBackground = true
            };
            _outputLoopbackThread.SetApartmentState(ApartmentState.MTA);
            _outputLoopbackThread.Start();

            _inputCaptureThread = new Thread(InputCaptureWorker)
            {
                Name = "Soundflower.InputCapture",
                IsBackground = true
            };
            _inputCaptureThread.SetApartmentState(ApartmentState.MTA);
            _inputCaptureThread.Start();
        }

        public IReadOnlyList<AudioDeviceInfo> GetOutputDevices() => EnumerateDevices(EDataFlow.Render, Volatile.Read(ref _currentOutputId));

        public IReadOnlyList<AudioDeviceInfo> GetInputDevices() => EnumerateDevices(EDataFlow.Capture, Volatile.Read(ref _currentInputId));

        private IReadOnlyList<AudioDeviceInfo> EnumerateDevices(EDataFlow flow, string? defaultId)
        {
            var result = new List<AudioDeviceInfo>();
            lock (_comLock)
            {
                if (_disposed) return result;
                EnsureEnumeratorLocked();
                if (_enumerator == null) return result;

                try
                {
                    // Refresh authoritative default id directly from Windows
                    string? liveDefaultId = defaultId;
                    if (_enumerator.GetDefaultAudioEndpoint(flow, ERole.Console, out IMMDevice? defDev) == 0 && defDev != null)
                    {
                        if (defDev.GetId(out string? id) == 0 && !string.IsNullOrEmpty(id))
                        {
                            liveDefaultId = id;
                        }
                    }

                    if (_enumerator.EnumAudioEndpoints(flow, AudioConstants.DEVICE_STATE_ACTIVE, out IMMDeviceCollection? collection) != 0 || collection == null)
                    {
                        return result;
                    }

                    if (collection.GetCount(out uint count) != 0) return result;
                    for (uint i = 0; i < count; i++)
                    {
                        if (collection.Item(i, out IMMDevice? device) == 0 && device != null)
                        {
                            device.GetId(out string? id);
                            if (string.IsNullOrEmpty(id)) continue;
                            string name = GetDeviceFriendlyName(device, flow == EDataFlow.Render ? "Audio Output" : "Audio Input");
                            bool isDefault = string.Equals(id, liveDefaultId, StringComparison.OrdinalIgnoreCase);
                            result.Add(new AudioDeviceInfo(id, name, isDefault, flow));
                        }
                    }
                }
                catch
                {
                    // Recover cleanly if Windows Audio service restarted or device became stale
                    ScheduleRebind(rebindOutput: true, rebindInput: true);
                }
            }

            return result;
        }

        private void EnsureEnumeratorLocked()
        {
            if (_enumerator != null || _disposed) return;
            try
            {
                _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                _notificationSink = new DeviceNotificationSink(this);
                _enumerator.RegisterEndpointNotificationCallback(_notificationSink);
            }
            catch
            {
                _enumerator = null;
                _notificationSink = null;
            }
        }

        public bool SetDefaultOutputDevice(string deviceId)
        {
            bool ok = SetDefaultEndpointInternal(deviceId);
            if (ok)
            {
                ScheduleRebind(rebindOutput: true, rebindInput: false);
            }
            return ok;
        }

        public bool SetDefaultInputDevice(string deviceId)
        {
            bool ok = SetDefaultEndpointInternal(deviceId);
            if (ok)
            {
                ScheduleRebind(rebindOutput: false, rebindInput: true);
            }
            return ok;
        }

        private static bool SetDefaultEndpointInternal(string deviceId)
        {
            if (string.IsNullOrWhiteSpace(deviceId)) return false;

            object? policyObj = null;
            try
            {
                policyObj = new PolicyConfigClientComObject();
                if (policyObj is IPolicyConfig policyConfig)
                {
                    int hr0 = policyConfig.SetDefaultEndpoint(deviceId, ERole.Console);
                    int hr1 = policyConfig.SetDefaultEndpoint(deviceId, ERole.Multimedia);
                    int hr2 = policyConfig.SetDefaultEndpoint(deviceId, ERole.Communications);
                    return hr0 == 0 || hr1 == 0 || hr2 == 0;
                }

                if (policyObj is IPolicyConfigVista policyVista)
                {
                    int hr0 = policyVista.SetDefaultEndpoint(deviceId, ERole.Console);
                    int hr1 = policyVista.SetDefaultEndpoint(deviceId, ERole.Multimedia);
                    int hr2 = policyVista.SetDefaultEndpoint(deviceId, ERole.Communications);
                    return hr0 == 0 || hr1 == 0 || hr2 == 0;
                }
            }
            catch
            {
                return false;
            }

            return false;
        }

        public void SetOutputVolume(float scalar)
        {
            float clamped = Math.Clamp(scalar, 0f, 1f);
            bool failed = false;
            lock (_comLock)
            {
                if (_outputEndpointVolume == null || _disposed) return;
                try
                {
                    Guid ctx = Guid.Empty;
                    int hr = _outputEndpointVolume.SetMasterVolumeLevelScalar(clamped, ref ctx);
                    if (hr == 0)
                    {
                        Volatile.Write(ref _outputVolume, clamped);
                    }
                    else if (hr == AudioConstants.AUDCLNT_E_DEVICE_INVALIDATED)
                    {
                        failed = true;
                    }
                }
                catch
                {
                    failed = true;
                }
            }

            if (failed)
            {
                ScheduleRebind(rebindOutput: true, rebindInput: false);
            }
            RaiseStateChanged();
        }

        public void StepOutputVolume(float delta)
        {
            SetOutputVolume(OutputVolume + delta);
        }

        public void SetOutputBalance(float balance)
        {
            float clamped = Math.Clamp(balance, -1f, 1f);
            if (MathF.Abs(clamped) < 0.015f) clamped = 0f;

            bool failed = false;
            lock (_comLock)
            {
                if (_outputEndpointVolume == null || _disposed) return;
                try
                {
                    if (_useSessionBalance && _outputSessionManager != null)
                    {
                        ApplySessionBalanceLocked(_outputSessionManager, clamped);
                        Volatile.Write(ref _hasStereoOutput, true);
                        Volatile.Write(ref _outputBalance, clamped);
                    }
                    else
                    {
                        if (_outputEndpointVolume.GetChannelCount(out uint chCount) != 0 || chCount < 2)
                        {
                            // Hardware endpoint is 1-channel master-only; try activating WASAPI session stereo mixer fallback
                            if (_outputDevice != null && TryBindSessionBalanceLocked(_outputDevice, preserveBalance: false))
                            {
                                ApplySessionBalanceLocked(_outputSessionManager!, clamped);
                                Volatile.Write(ref _hasStereoOutput, true);
                                Volatile.Write(ref _outputBalance, clamped);
                            }
                            else
                            {
                                Volatile.Write(ref _hasStereoOutput, false);
                                Volatile.Write(ref _outputBalance, 0f);
                                return;
                            }
                        }
                        else
                        {
                            Volatile.Write(ref _hasStereoOutput, true);
                            float master = Volatile.Read(ref _outputVolume);
                            if (_outputEndpointVolume.GetMasterVolumeLevelScalar(out float liveMaster) == 0)
                            {
                                master = Math.Clamp(liveMaster, 0f, 1f);
                            }

                            float left = clamped > 0f ? master * (1f - clamped) : master;
                            float right = clamped < 0f ? master * (1f + clamped) : master;

                            Guid ctx = Guid.Empty;
                            int hr0 = _outputEndpointVolume.SetChannelVolumeLevelScalar(0, Math.Clamp(left, 0f, 1f), ref ctx);
                            int hr1 = _outputEndpointVolume.SetChannelVolumeLevelScalar(1, Math.Clamp(right, 0f, 1f), ref ctx);
                            if (hr0 == 0 && hr1 == 0)
                            {
                                Volatile.Write(ref _outputBalance, clamped);
                            }
                            else if (hr0 == AudioConstants.AUDCLNT_E_DEVICE_INVALIDATED || hr1 == AudioConstants.AUDCLNT_E_DEVICE_INVALIDATED)
                            {
                                failed = true;
                            }
                        }
                    }
                }
                catch
                {
                    failed = true;
                }
            }

            if (failed)
            {
                ScheduleRebind(rebindOutput: true, rebindInput: false);
            }
            RaiseStateChanged();
        }

        public void SetInputVolume(float scalar)
        {
            float clamped = Math.Clamp(scalar, 0f, 1f);
            bool failed = false;
            lock (_comLock)
            {
                if (_inputEndpointVolume == null || _disposed) return;
                try
                {
                    Guid ctx = Guid.Empty;
                    int hr = _inputEndpointVolume.SetMasterVolumeLevelScalar(clamped, ref ctx);
                    if (hr == 0)
                    {
                        Volatile.Write(ref _inputVolume, clamped);
                    }
                    else if (hr == AudioConstants.AUDCLNT_E_DEVICE_INVALIDATED)
                    {
                        failed = true;
                    }
                }
                catch
                {
                    failed = true;
                }
            }

            if (failed)
            {
                ScheduleRebind(rebindOutput: false, rebindInput: true);
            }
            RaiseStateChanged();
        }

        public void StepInputVolume(float delta)
        {
            SetInputVolume(InputVolume + delta);
        }

        public void SetOutputMuted(bool muted)
        {
            bool failed = false;
            lock (_comLock)
            {
                if (_outputEndpointVolume == null || _disposed) return;
                try
                {
                    Guid ctx = Guid.Empty;
                    int hr = _outputEndpointVolume.SetMute(muted, ref ctx);
                    if (hr == 0)
                    {
                        Volatile.Write(ref _outputMuted, muted);
                    }
                    else if (hr == AudioConstants.AUDCLNT_E_DEVICE_INVALIDATED)
                    {
                        failed = true;
                    }
                }
                catch
                {
                    failed = true;
                }
            }

            if (failed)
            {
                ScheduleRebind(rebindOutput: true, rebindInput: false);
            }
            RaiseStateChanged();
        }

        public void ToggleOutputMute() => SetOutputMuted(!OutputMuted);

        public void SetInputMuted(bool muted)
        {
            bool failed = false;
            lock (_comLock)
            {
                if (_inputEndpointVolume == null || _disposed) return;
                try
                {
                    Guid ctx = Guid.Empty;
                    int hr = _inputEndpointVolume.SetMute(muted, ref ctx);
                    if (hr == 0)
                    {
                        Volatile.Write(ref _inputMuted, muted);
                    }
                    else if (hr == AudioConstants.AUDCLNT_E_DEVICE_INVALIDATED)
                    {
                        failed = true;
                    }
                }
                catch
                {
                    failed = true;
                }
            }

            if (failed)
            {
                ScheduleRebind(rebindOutput: false, rebindInput: true);
            }
            RaiseStateChanged();
        }

        public void ToggleInputMute() => SetInputMuted(!InputMuted);

        public void CopyOutputSpectrum(
            float deltaSeconds,
            float[] leftBands,
            float[] leftPeaks,
            float[] rightBands,
            float[] rightPeaks)
        {
            _spectrum.CopyDisplayState(deltaSeconds, leftBands, leftPeaks, rightBands, rightPeaks);
        }

        public void CopyLargeVisualizerFrame(float deltaSeconds, VisualizerFrame frame)
        {
            _spectrum.CopyLargeVisualizerFrame(deltaSeconds, frame);
        }

        public void GetInputMeterState(
            float deltaSeconds,
            out float leftDb,
            out float rightDb,
            out float leftPeakDb,
            out float rightPeakDb)
        {
            float dt = Math.Clamp(deltaSeconds, 0.001f, 0.1f);

            lock (_inputMeterLock)
            {
                bool stale = (Environment.TickCount64 - _lastInputSampleTicks) > 120;
                if (stale || InputMuted)
                {
                    _inputTargetLeftDb = InputMinDb;
                    _inputTargetRightDb = InputMinDb;
                }

                UpdateDbChannel(_inputTargetLeftDb, ref _inputDisplayLeftDb, ref _inputPeakLeftDb, ref _inputPeakHoldLeft, dt);
                UpdateDbChannel(_inputTargetRightDb, ref _inputDisplayRightDb, ref _inputPeakRightDb, ref _inputPeakHoldRight, dt);

                leftDb = _inputDisplayLeftDb;
                rightDb = _inputDisplayRightDb;
                leftPeakDb = _inputPeakLeftDb;
                rightPeakDb = _inputPeakRightDb;
            }
        }

        private static void UpdateDbChannel(
            float targetDb,
            ref float displayDb,
            ref float peakDb,
            ref float peakHold,
            float dt)
        {
            if (targetDb >= displayDb)
            {
                displayDb = displayDb + (targetDb - displayDb) * MathF.Min(1f, dt * 36f);
            }
            else
            {
                displayDb = MathF.Max(targetDb, displayDb - (InputDecayDbPerSecond * dt));
            }

            if (displayDb >= peakDb)
            {
                peakDb = displayDb;
                peakHold = InputPeakHoldSeconds;
            }
            else if (peakHold > 0f)
            {
                peakHold -= dt;
            }
            else
            {
                peakDb = MathF.Max(displayDb, peakDb - (InputPeakFallDbPerSecond * dt));
            }
        }

        public void RequestRebind()
        {
            ScheduleRebind(rebindOutput: true, rebindInput: true);
        }

        private void ScheduleRebind(bool rebindOutput, bool rebindInput)
        {
            if (_disposed) return;

            try
            {
                if (rebindOutput) _outputLoopbackReset.Set();
                if (rebindInput) _inputCaptureReset.Set();
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            if (Interlocked.Exchange(ref _rebindScheduled, 1) == 1)
            {
                return;
            }

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    // Short coalesce delay so burst device-change events settle cleanly
                    Thread.Sleep(60);
                    if (_disposed) return;

                    lock (_comLock)
                    {
                        if (_disposed) return;
                        BindOutputEndpointLocked();
                        BindInputEndpointLocked();
                    }

                    try
                    {
                        _outputLoopbackReset.Set();
                        _inputCaptureReset.Set();
                    }
                    catch (ObjectDisposedException)
                    {
                        return;
                    }
                    RaiseStateChanged();
                }
                catch
                {
                    // Never crash background threadpool worker
                }
                finally
                {
                    Interlocked.Exchange(ref _rebindScheduled, 0);
                }
            });
        }

        private void BindOutputEndpointLocked()
        {
            UnbindOutputEndpointLocked();
            EnsureEnumeratorLocked();
            if (_enumerator == null) return;

            try
            {
                int hr = _enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Console, out IMMDevice? device);
                if (hr != 0 || device == null)
                {
                    hr = _enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Multimedia, out device);
                }

                if (hr != 0 || device == null)
                {
                    Volatile.Write(ref _currentOutputId, null);
                    Volatile.Write(ref _currentOutputName, "No Output Device");
                    Volatile.Write(ref _outputVolume, 0f);
                    Volatile.Write(ref _outputMuted, false);
                    return;
                }

                _outputDevice = device;
                device.GetId(out string? outId);
                Volatile.Write(ref _currentOutputId, outId);
                Volatile.Write(ref _currentOutputName, GetDeviceFriendlyName(device, "Audio Output"));

                Guid iid = AudioConstants.IID_IAudioEndpointVolume;
                if (device.Activate(ref iid, AudioConstants.CLSCTX_ALL, IntPtr.Zero, out object? volObj) == 0 && volObj is IAudioEndpointVolume endpointVolume)
                {
                    _outputEndpointVolume = endpointVolume;
                    if (endpointVolume.GetMasterVolumeLevelScalar(out float vol) == 0)
                    {
                        Volatile.Write(ref _outputVolume, Math.Clamp(vol, 0f, 1f));
                    }
                    if (endpointVolume.GetMute(out bool muted) == 0)
                    {
                        Volatile.Write(ref _outputMuted, muted);
                    }
                    if (endpointVolume.GetChannelCount(out uint chCount) == 0 && chCount >= 2 &&
                        endpointVolume.GetChannelVolumeLevelScalar(0, out float lVol) == 0 &&
                        endpointVolume.GetChannelVolumeLevelScalar(1, out float rVol) == 0)
                    {
                        _useSessionBalance = false;
                        Volatile.Write(ref _hasStereoOutput, true);
                        Volatile.Write(ref _outputBalance, ComputeBalanceFromChannels(lVol, rVol));
                    }
                    else if (TryBindSessionBalanceLocked(device, preserveBalance: true))
                    {
                        Volatile.Write(ref _hasStereoOutput, true);
                    }
                    else
                    {
                        _useSessionBalance = false;
                        Volatile.Write(ref _hasStereoOutput, false);
                        Volatile.Write(ref _outputBalance, 0f);
                    }

                    _outputVolumeSink = new VolumeCallbackSink(this, isOutput: true);
                    endpointVolume.RegisterControlChangeNotify(_outputVolumeSink);
                }
            }
            catch
            {
                UnbindOutputEndpointLocked();
            }
        }

        private bool TryBindSessionBalanceLocked(IMMDevice device, bool preserveBalance)
        {
            try
            {
                Guid smIid = AudioConstants.IID_IAudioSessionManager2;
                if (device.Activate(ref smIid, AudioConstants.CLSCTX_ALL, IntPtr.Zero, out object? smObj) != 0 ||
                    smObj is not IAudioSessionManager2 sessionMgr)
                {
                    return false;
                }

                _outputSessionManager = sessionMgr;
                _useSessionBalance = true;

                // Enumerate once before RegisterSessionNotification (required by WASAPI to activate notifications)
                float detectedBal = ReadSessionBalanceLocked(sessionMgr);
                if (preserveBalance)
                {
                    Volatile.Write(ref _outputBalance, detectedBal);
                }

                _outputSessionSink = new SessionNotificationSink(this);
                sessionMgr.RegisterSessionNotification(_outputSessionSink);
                return true;
            }
            catch
            {
                _outputSessionManager = null;
                _outputSessionSink = null;
                _useSessionBalance = false;
                return false;
            }
        }

        private static float ReadSessionBalanceLocked(IAudioSessionManager2 sessionMgr)
        {
            try
            {
                if (sessionMgr.GetSessionEnumerator(out IAudioSessionEnumerator? enumerator) != 0 || enumerator == null)
                {
                    return 0f;
                }
                if (enumerator.GetCount(out int count) != 0 || count <= 0)
                {
                    return 0f;
                }
                for (int i = 0; i < count; i++)
                {
                    if (enumerator.GetSession(i, out object? sessionObj) == 0 &&
                        sessionObj is IChannelAudioVolume chVol &&
                        chVol.GetChannelCount(out uint chCount) == 0 && chCount >= 2 &&
                        chVol.GetChannelVolume(0, out float l) == 0 &&
                        chVol.GetChannelVolume(1, out float r) == 0)
                    {
                        float bal = ComputeBalanceFromChannels(l, r);
                        if (MathF.Abs(bal) >= 0.015f)
                        {
                            return bal;
                        }
                    }
                }
            }
            catch
            {
            }
            return 0f;
        }

        private static void ApplySessionBalanceLocked(IAudioSessionManager2 sessionMgr, float balance)
        {
            if (sessionMgr.GetSessionEnumerator(out IAudioSessionEnumerator? enumerator) != 0 || enumerator == null)
            {
                return;
            }
            if (enumerator.GetCount(out int count) != 0 || count <= 0)
            {
                return;
            }

            for (int i = 0; i < count; i++)
            {
                if (enumerator.GetSession(i, out object? sessionObj) == 0 && sessionObj != null)
                {
                    ApplyBalanceToSessionObject(sessionObj, balance);
                }
            }
        }

        private static void ApplyBalanceToSessionObject(object sessionObj, float balance)
        {
            try
            {
                if (sessionObj is not IChannelAudioVolume chVol) return;
                if (chVol.GetChannelCount(out uint chCount) != 0 || chCount < 2) return;

                float leftGain = balance > 0f ? Math.Clamp(1f - balance, 0f, 1f) : 1f;
                float rightGain = balance < 0f ? Math.Clamp(1f + balance, 0f, 1f) : 1f;

                Guid ctx = Guid.Empty;
                chVol.SetChannelVolume(0, leftGain, ref ctx);
                chVol.SetChannelVolume(1, rightGain, ref ctx);

                // For 5.1 / 7.1 surround sessions, also pan surround left/right pairs
                if (chCount >= 6)
                {
                    chVol.SetChannelVolume(4, leftGain, ref ctx);
                    chVol.SetChannelVolume(5, rightGain, ref ctx);
                }
                if (chCount >= 8)
                {
                    chVol.SetChannelVolume(6, leftGain, ref ctx);
                    chVol.SetChannelVolume(7, rightGain, ref ctx);
                }
            }
            catch
            {
            }
        }

        private void OnAudioSessionCreated(object? newSession)
        {
            if (newSession == null || _disposed || !_useSessionBalance) return;
            float bal = Volatile.Read(ref _outputBalance);
            if (MathF.Abs(bal) >= 0.015f)
            {
                ApplyBalanceToSessionObject(newSession, bal);
            }
        }

        private void UnbindOutputEndpointLocked()
        {
            if (_outputSessionManager != null && _outputSessionSink != null)
            {
                try { _outputSessionManager.UnregisterSessionNotification(_outputSessionSink); } catch { }
            }
            _outputSessionSink = null;
            _outputSessionManager = null;
            _useSessionBalance = false;

            if (_outputEndpointVolume != null && _outputVolumeSink != null)
            {
                try { _outputEndpointVolume.UnregisterControlChangeNotify(_outputVolumeSink); } catch { }
            }
            // Never call FinalReleaseComObject on MMDevApi singletons/cached endpoints; let the CLR manage RCW lifetime safely
            _outputVolumeSink = null;
            _outputEndpointVolume = null;
            _outputDevice = null;
        }

        private void BindInputEndpointLocked()
        {
            UnbindInputEndpointLocked();
            EnsureEnumeratorLocked();
            if (_enumerator == null) return;

            try
            {
                int hr = _enumerator.GetDefaultAudioEndpoint(EDataFlow.Capture, ERole.Console, out IMMDevice? device);
                if (hr != 0 || device == null)
                {
                    hr = _enumerator.GetDefaultAudioEndpoint(EDataFlow.Capture, ERole.Communications, out device);
                }

                if (hr != 0 || device == null)
                {
                    Volatile.Write(ref _currentInputId, null);
                    Volatile.Write(ref _currentInputName, "No Input Device");
                    Volatile.Write(ref _inputVolume, 0f);
                    Volatile.Write(ref _inputMuted, false);
                    return;
                }

                _inputDevice = device;
                device.GetId(out string? inId);
                Volatile.Write(ref _currentInputId, inId);
                Volatile.Write(ref _currentInputName, GetDeviceFriendlyName(device, "Audio Input"));

                Guid iid = AudioConstants.IID_IAudioEndpointVolume;
                if (device.Activate(ref iid, AudioConstants.CLSCTX_ALL, IntPtr.Zero, out object? volObj) == 0 && volObj is IAudioEndpointVolume endpointVolume)
                {
                    _inputEndpointVolume = endpointVolume;
                    if (endpointVolume.GetMasterVolumeLevelScalar(out float vol) == 0)
                    {
                        Volatile.Write(ref _inputVolume, Math.Clamp(vol, 0f, 1f));
                    }
                    if (endpointVolume.GetMute(out bool muted) == 0)
                    {
                        Volatile.Write(ref _inputMuted, muted);
                    }

                    _inputVolumeSink = new VolumeCallbackSink(this, isOutput: false);
                    endpointVolume.RegisterControlChangeNotify(_inputVolumeSink);
                }
            }
            catch
            {
                UnbindInputEndpointLocked();
            }
        }

        private void UnbindInputEndpointLocked()
        {
            if (_inputEndpointVolume != null && _inputVolumeSink != null)
            {
                try { _inputEndpointVolume.UnregisterControlChangeNotify(_inputVolumeSink); } catch { }
            }
            _inputVolumeSink = null;
            _inputEndpointVolume = null;
            _inputDevice = null;
        }

        private static float ComputeBalanceFromChannels(float left, float right)
        {
            float maxCh = MathF.Max(left, right);
            if (maxCh <= 0.002f) return 0f;

            float bal = left >= right
                ? -(1f - (right / left))
                : (1f - (left / right));
            return MathF.Abs(bal) < 0.015f ? 0f : Math.Clamp(bal, -1f, 1f);
        }

        private void OnEndpointVolumeNotified(bool isOutput, float masterVolume, bool muted, uint channels, float ch0, float ch1)
        {
            if (_disposed) return;

            if (isOutput)
            {
                Volatile.Write(ref _outputVolume, Math.Clamp(masterVolume, 0f, 1f));
                Volatile.Write(ref _outputMuted, muted);
                if (channels >= 2)
                {
                    Volatile.Write(ref _hasStereoOutput, true);
                    if (MathF.Max(ch0, ch1) > 0.002f)
                    {
                        Volatile.Write(ref _outputBalance, ComputeBalanceFromChannels(ch0, ch1));
                    }
                }
            }
            else
            {
                Volatile.Write(ref _inputVolume, Math.Clamp(masterVolume, 0f, 1f));
                Volatile.Write(ref _inputMuted, muted);
            }

            RaiseStateChanged();
        }

        private void OutputLoopbackWorker()
        {
            var token = _cts.Token;
            float[] leftScratch = new float[4096];
            float[] rightScratch = new float[4096];

            while (!token.IsCancellationRequested)
            {
                _outputLoopbackReset.Reset();
                if (!_outputCaptureEnabled)
                {
                    // Idle completely until a visualizer or output meter becomes visible
                    WaitOrCancelled(_outputLoopbackReset, 1500, token);
                    continue;
                }

                IMMDeviceEnumerator? localEnum = null;
                IMMDevice? device = null;
                IAudioClient? audioClient = null;
                IAudioCaptureClient? captureClient = null;
                IntPtr mixFormatPtr = IntPtr.Zero;

                try
                {
                    localEnum = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                    if (localEnum.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Console, out device) != 0 || device == null)
                    {
                        WaitOrCancelled(_outputLoopbackReset, 500, token);
                        continue;
                    }

                    Guid iidAudioClient = AudioConstants.IID_IAudioClient;
                    if (device.Activate(ref iidAudioClient, AudioConstants.CLSCTX_ALL, IntPtr.Zero, out object? clientObj) != 0 || clientObj is not IAudioClient ac)
                    {
                        WaitOrCancelled(_outputLoopbackReset, 500, token);
                        continue;
                    }
                    audioClient = ac;

                    if (audioClient.GetMixFormat(out mixFormatPtr) != 0 || mixFormatPtr == IntPtr.Zero)
                    {
                        WaitOrCancelled(_outputLoopbackReset, 500, token);
                        continue;
                    }

                    AudioSampleFormat fmt = ParseMixFormat(mixFormatPtr);
                    _spectrum.ConfigureSampleRate(fmt.SampleRate);

                    const long bufferDuration100Ns = 500_000; // 50 ms low-latency loopback buffer
                    int initHr = audioClient.Initialize(
                        AudioClientShareMode.Shared,
                        AudioConstants.AUDCLNT_STREAMFLAGS_LOOPBACK,
                        bufferDuration100Ns,
                        0,
                        mixFormatPtr,
                        IntPtr.Zero);

                    if (initHr != 0)
                    {
                        WaitOrCancelled(_outputLoopbackReset, 500, token);
                        continue;
                    }

                    Guid iidCapture = AudioConstants.IID_IAudioCaptureClient;
                    if (audioClient.GetService(ref iidCapture, out object? capObj) != 0 || capObj is not IAudioCaptureClient cc)
                    {
                        WaitOrCancelled(_outputLoopbackReset, 500, token);
                        continue;
                    }
                    captureClient = cc;

                    if (audioClient.Start() != 0)
                    {
                        WaitOrCancelled(_outputLoopbackReset, 500, token);
                        continue;
                    }

                    long lastPacketTick = Environment.TickCount64;
                    while (!token.IsCancellationRequested && !_outputLoopbackReset.IsSet && _outputCaptureEnabled)
                    {
                        int pktHr = captureClient.GetNextPacketSize(out uint packetFrames);
                        if (pktHr == AudioConstants.AUDCLNT_E_DEVICE_INVALIDATED || pktHr < 0)
                        {
                            break;
                        }

                        if (packetFrames == 0)
                        {
                            // Responsive 4 ms polling in Smooth Visualizer (60+ FPS) mode; lower-power 12-14 ms otherwise
                            int activeSleep = HighFrameRateMode ? 4 : 12;
                            int sleepMs = (Environment.TickCount64 - lastPacketTick) < 300 ? activeSleep : 14;
                            Thread.Sleep(sleepMs);
                            continue;
                        }

                        lastPacketTick = Environment.TickCount64;

                        while (packetFrames > 0 && !token.IsCancellationRequested && !_outputLoopbackReset.IsSet)
                        {
                            int getHr = captureClient.GetBuffer(out IntPtr dataPtr, out uint numFrames, out uint flags, out _, out _);
                            if (getHr == AudioConstants.AUDCLNT_E_DEVICE_INVALIDATED || getHr < 0)
                            {
                                packetFrames = 0;
                                break;
                            }

                            try
                            {
                                if (numFrames > 0)
                                {
                                    int count = (int)numFrames;
                                    if (leftScratch.Length < count && count <= 65536)
                                    {
                                        leftScratch = new float[count];
                                        rightScratch = new float[count];
                                    }
                                    if (count > leftScratch.Length) count = leftScratch.Length;

                                    bool isSilent = (flags & AudioConstants.AUDCLNT_BUFFERFLAGS_SILENT) != 0 || dataPtr == IntPtr.Zero;
                                    if (isSilent)
                                    {
                                        _spectrum.AddSilentSamples(count);
                                    }
                                    else
                                    {
                                        DecodeStereoSamples(dataPtr, count, fmt, leftScratch, rightScratch);
                                        _spectrum.AddStereoSamples(leftScratch, rightScratch, count, fmt.SampleRate);
                                    }
                                }
                            }
                            finally
                            {
                                captureClient.ReleaseBuffer(numFrames);
                            }

                            if (captureClient.GetNextPacketSize(out packetFrames) != 0)
                            {
                                packetFrames = 0;
                            }
                        }
                    }

                    try { audioClient.Stop(); } catch { }
                }
                catch
                {
                    WaitOrCancelled(_outputLoopbackReset, 400, token);
                }
                finally
                {
                    if (mixFormatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mixFormatPtr);
                    // Only release unique WASAPI stream interfaces; never FinalRelease shared MMDeviceEnumerator/IMMDevice singletons
                    ReleaseUniqueStreamCom(captureClient);
                    ReleaseUniqueStreamCom(audioClient);
                    device = null;
                    localEnum = null;
                    _spectrum.Reset();
                }

                if (!token.IsCancellationRequested)
                {
                    WaitOrCancelled(_outputLoopbackReset, 150, token);
                }
            }
        }

        private void InputCaptureWorker()
        {
            var token = _cts.Token;
            float[] leftScratch = new float[4096];
            float[] rightScratch = new float[4096];

            while (!token.IsCancellationRequested)
            {
                _inputCaptureReset.Reset();
                if (!_inputCaptureEnabled)
                {
                    // Release mic stream cleanly while minimized to tray
                    WaitOrCancelled(_inputCaptureReset, 1500, token);
                    continue;
                }

                IMMDeviceEnumerator? localEnum = null;
                IMMDevice? device = null;
                IAudioClient? audioClient = null;
                IAudioCaptureClient? captureClient = null;
                IAudioMeterInformation? fallbackMeter = null;
                IntPtr mixFormatPtr = IntPtr.Zero;

                try
                {
                    localEnum = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
                    if (localEnum.GetDefaultAudioEndpoint(EDataFlow.Capture, ERole.Console, out device) != 0 || device == null)
                    {
                        WaitOrCancelled(_inputCaptureReset, 500, token);
                        continue;
                    }

                    bool startedWasapi = false;
                    Guid iidAudioClient = AudioConstants.IID_IAudioClient;
                    if (device.Activate(ref iidAudioClient, AudioConstants.CLSCTX_ALL, IntPtr.Zero, out object? clientObj) == 0 && clientObj is IAudioClient ac)
                    {
                        audioClient = ac;
                        if (audioClient.GetMixFormat(out mixFormatPtr) == 0 && mixFormatPtr != IntPtr.Zero)
                        {
                            AudioSampleFormat fmt = ParseMixFormat(mixFormatPtr);
                            const long bufferDuration100Ns = 500_000; // 50 ms low-latency capture buffer

                            if (audioClient.Initialize(AudioClientShareMode.Shared, 0, bufferDuration100Ns, 0, mixFormatPtr, IntPtr.Zero) == 0)
                            {
                                Guid iidCapture = AudioConstants.IID_IAudioCaptureClient;
                                if (audioClient.GetService(ref iidCapture, out object? capObj) == 0 && capObj is IAudioCaptureClient cc)
                                {
                                    captureClient = cc;
                                    if (audioClient.Start() == 0)
                                    {
                                        startedWasapi = true;
                                        RunInputWasapiLoop(captureClient, fmt, leftScratch, rightScratch, token);
                                        try { audioClient.Stop(); } catch { }
                                    }
                                }
                            }
                        }
                    }

                    // Fallback to IAudioMeterInformation if WASAPI capture cannot be opened
                    if (!startedWasapi && !token.IsCancellationRequested && !_inputCaptureReset.IsSet && _inputCaptureEnabled)
                    {
                        Guid iidMeter = AudioConstants.IID_IAudioMeterInformation;
                        if (device.Activate(ref iidMeter, AudioConstants.CLSCTX_ALL, IntPtr.Zero, out object? meterObj) == 0 && meterObj is IAudioMeterInformation meter)
                        {
                            fallbackMeter = meter;
                            RunInputFallbackMeterLoop(fallbackMeter, token);
                        }
                        else
                        {
                            WaitOrCancelled(_inputCaptureReset, 500, token);
                        }
                    }
                }
                catch
                {
                    WaitOrCancelled(_inputCaptureReset, 500, token);
                }
                finally
                {
                    if (mixFormatPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mixFormatPtr);
                    ReleaseUniqueStreamCom(fallbackMeter);
                    ReleaseUniqueStreamCom(captureClient);
                    ReleaseUniqueStreamCom(audioClient);
                    device = null;
                    localEnum = null;
                }

                if (!token.IsCancellationRequested)
                {
                    WaitOrCancelled(_inputCaptureReset, 150, token);
                }
            }
        }

        private void RunInputWasapiLoop(
            IAudioCaptureClient captureClient,
            AudioSampleFormat fmt,
            float[] leftScratch,
            float[] rightScratch,
            CancellationToken token)
        {
            while (!token.IsCancellationRequested && !_inputCaptureReset.IsSet && _inputCaptureEnabled)
            {
                int pktHr = captureClient.GetNextPacketSize(out uint packetFrames);
                if (pktHr == AudioConstants.AUDCLNT_E_DEVICE_INVALIDATED || pktHr < 0)
                {
                    break;
                }

                if (packetFrames == 0)
                {
                    Thread.Sleep(HighFrameRateMode ? 5 : 15);
                    continue;
                }

                float maxL = 0f;
                float maxR = 0f;

                while (packetFrames > 0 && !token.IsCancellationRequested && !_inputCaptureReset.IsSet)
                {
                    int getHr = captureClient.GetBuffer(out IntPtr dataPtr, out uint numFrames, out uint flags, out _, out _);
                    if (getHr == AudioConstants.AUDCLNT_E_DEVICE_INVALIDATED || getHr < 0)
                    {
                        packetFrames = 0;
                        break;
                    }

                    try
                    {
                        if (numFrames > 0)
                        {
                            bool isSilent = (flags & AudioConstants.AUDCLNT_BUFFERFLAGS_SILENT) != 0 || dataPtr == IntPtr.Zero;
                            if (!isSilent)
                            {
                                int count = (int)numFrames;
                                if (leftScratch.Length < count && count <= 65536)
                                {
                                    leftScratch = new float[count];
                                    rightScratch = new float[count];
                                }
                                if (count > leftScratch.Length) count = leftScratch.Length;

                                DecodeStereoSamples(dataPtr, count, fmt, leftScratch, rightScratch);

                                for (int i = 0; i < count; i++)
                                {
                                    float aL = MathF.Abs(leftScratch[i]);
                                    float aR = MathF.Abs(rightScratch[i]);
                                    if (aL > maxL) maxL = aL;
                                    if (aR > maxR) maxR = aR;
                                }
                            }
                        }
                    }
                    finally
                    {
                        captureClient.ReleaseBuffer(numFrames);
                    }

                    if (captureClient.GetNextPacketSize(out packetFrames) != 0)
                    {
                        packetFrames = 0;
                    }
                }

                PushInputPeakLevels(maxL, maxR);
            }
        }

        private void RunInputFallbackMeterLoop(IAudioMeterInformation meter, CancellationToken token)
        {
            float[] channelBuffer = new float[2];
            long startTick = Environment.TickCount64;

            while (!token.IsCancellationRequested && !_inputCaptureReset.IsSet && _inputCaptureEnabled)
            {
                if (meter.GetMeteringChannelCount(out uint chCount) != 0)
                {
                    break;
                }

                float l = 0f;
                float r = 0f;

                if (chCount >= 2)
                {
                    if (channelBuffer.Length < chCount) channelBuffer = new float[chCount];
                    if (meter.GetChannelsPeakValues(chCount, channelBuffer) == 0)
                    {
                        l = channelBuffer[0];
                        r = channelBuffer[1];
                    }
                }
                else if (meter.GetPeakValue(out float monoPeak) == 0)
                {
                    l = monoPeak;
                    r = monoPeak;
                }

                PushInputPeakLevels(l, r);
                Thread.Sleep(25);

                // Periodically retry full WASAPI capture in case exclusive app released the mic
                if (Environment.TickCount64 - startTick > 4000)
                {
                    break;
                }
            }
        }

        private void PushInputPeakLevels(float linearLeft, float linearRight)
        {
            float dbL = LinearToDb(linearLeft);
            float dbR = LinearToDb(linearRight);

            lock (_inputMeterLock)
            {
                _inputTargetLeftDb = dbL;
                _inputTargetRightDb = dbR;
                _lastInputSampleTicks = Environment.TickCount64;
            }
        }

        private static float LinearToDb(float linear)
        {
            if (linear <= 0.0001f) return InputMinDb;
            float db = 20f * MathF.Log10(linear);
            return Math.Clamp(db, InputMinDb, InputMaxDb);
        }

        private static void WaitOrCancelled(ManualResetEventSlim evt, int timeoutMs, CancellationToken token)
        {
            try
            {
                evt.Wait(timeoutMs, token);
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private readonly record struct AudioSampleFormat(int SampleRate, int Channels, int BitsPerSample, int BlockAlign, bool IsFloat);

        private static AudioSampleFormat ParseMixFormat(IntPtr formatPtr)
        {
            var wf = Marshal.PtrToStructure<WaveFormatEx>(formatPtr);
            bool isFloat = wf.wFormatTag == 3; // WAVE_FORMAT_IEEE_FLOAT

            if (wf.wFormatTag == 0xFFFE && wf.cbSize >= 22) // WAVE_FORMAT_EXTENSIBLE
            {
                var wfx = Marshal.PtrToStructure<WaveFormatExtensible>(formatPtr);
                isFloat = wfx.SubFormat == AudioConstants.KSDATAFORMAT_SUBTYPE_IEEE_FLOAT;
            }

            return new AudioSampleFormat(
                SampleRate: (int)Math.Max(8000, wf.nSamplesPerSec),
                Channels: Math.Max(1, (int)wf.nChannels),
                BitsPerSample: Math.Max(8, (int)wf.wBitsPerSample),
                BlockAlign: Math.Max(1, (int)wf.nBlockAlign),
                IsFloat: isFloat);
        }

        private static unsafe void DecodeStereoSamples(
            IntPtr dataPtr,
            int frameCount,
            AudioSampleFormat fmt,
            float[] leftOut,
            float[] rightOut)
        {
            byte* basePtr = (byte*)dataPtr.ToPointer();
            int channels = fmt.Channels;
            int blockAlign = fmt.BlockAlign;

            if (fmt.IsFloat && fmt.BitsPerSample == 32)
            {
                if (channels == 1)
                {
                    float* fPtr = (float*)basePtr;
                    for (int i = 0; i < frameCount; i++)
                    {
                        float s = fPtr[i];
                        if (!float.IsFinite(s)) s = 0f;
                        leftOut[i] = s;
                        rightOut[i] = s;
                    }
                }
                else
                {
                    for (int i = 0; i < frameCount; i++)
                    {
                        float* frame = (float*)(basePtr + (i * blockAlign));
                        float l = frame[0];
                        float r = frame[1];
                        leftOut[i] = float.IsFinite(l) ? l : 0f;
                        rightOut[i] = float.IsFinite(r) ? r : 0f;
                    }
                }
                return;
            }

            if (fmt.BitsPerSample == 16)
            {
                const float inv16 = 1f / 32768f;
                for (int i = 0; i < frameCount; i++)
                {
                    short* frame = (short*)(basePtr + (i * blockAlign));
                    float l = frame[0] * inv16;
                    float r = channels > 1 ? frame[1] * inv16 : l;
                    leftOut[i] = l;
                    rightOut[i] = r;
                }
                return;
            }

            if (fmt.BitsPerSample == 24)
            {
                const float inv24 = 1f / 8388608f;
                for (int i = 0; i < frameCount; i++)
                {
                    byte* frame = basePtr + (i * blockAlign);
                    int sL = (frame[0] | (frame[1] << 8) | (frame[2] << 16));
                    if ((sL & 0x800000) != 0) sL |= unchecked((int)0xFF000000);
                    float l = sL * inv24;

                    float r = l;
                    if (channels > 1)
                    {
                        int sR = (frame[3] | (frame[4] << 8) | (frame[5] << 16));
                        if ((sR & 0x800000) != 0) sR |= unchecked((int)0xFF000000);
                        r = sR * inv24;
                    }

                    leftOut[i] = l;
                    rightOut[i] = r;
                }
                return;
            }

            if (fmt.BitsPerSample == 32)
            {
                const float inv32 = 1f / 2147483648f;
                for (int i = 0; i < frameCount; i++)
                {
                    int* frame = (int*)(basePtr + (i * blockAlign));
                    float l = frame[0] * inv32;
                    float r = channels > 1 ? frame[1] * inv32 : l;
                    leftOut[i] = l;
                    rightOut[i] = r;
                }
            }
        }

        private static string GetDeviceFriendlyName(IMMDevice device, string fallback)
        {
            if (device.OpenPropertyStore(AudioConstants.STGM_READ, out IPropertyStore? store) != 0 || store == null)
            {
                return fallback;
            }

            try
            {
                PropertyKey keyFriendly = AudioConstants.PKEY_Device_FriendlyName;
                if (store.GetValue(ref keyFriendly, out PropVariant pv) == 0)
                {
                    try
                    {
                        string? name = pv.GetStringValue();
                        if (!string.IsNullOrWhiteSpace(name)) return name.Trim();
                    }
                    finally
                    {
                        Ole32Native.PropVariantClear(ref pv);
                    }
                }

                PropertyKey keyDesc = AudioConstants.PKEY_Device_DeviceDesc;
                if (store.GetValue(ref keyDesc, out PropVariant pv2) == 0)
                {
                    try
                    {
                        string? desc = pv2.GetStringValue();
                        if (!string.IsNullOrWhiteSpace(desc)) return desc.Trim();
                    }
                    finally
                    {
                        Ole32Native.PropVariantClear(ref pv2);
                    }
                }
            }
            catch
            {
            }

            return fallback;
        }

        private void RaiseStateChanged()
        {
            if (!_disposed)
            {
                StateChanged?.Invoke();
            }
        }

        private static void ReleaseUniqueStreamCom(object? comObj)
        {
            if (comObj != null && Marshal.IsComObject(comObj))
            {
                try { Marshal.ReleaseComObject(comObj); } catch { }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _cts.Cancel();
            _outputLoopbackReset.Set();
            _inputCaptureReset.Set();

            try { _outputLoopbackThread?.Join(500); } catch { }
            try { _inputCaptureThread?.Join(500); } catch { }

            lock (_comLock)
            {
                UnbindOutputEndpointLocked();
                UnbindInputEndpointLocked();

                if (_enumerator != null && _notificationSink != null)
                {
                    try { _enumerator.UnregisterEndpointNotificationCallback(_notificationSink); } catch { }
                }

                _notificationSink = null;
                _enumerator = null;
            }

            _outputLoopbackReset.Dispose();
            _inputCaptureReset.Dispose();
            _cts.Dispose();
        }

        private sealed class VolumeCallbackSink : IAudioEndpointVolumeCallback
        {
            private readonly WindowsAudioEngine _owner;
            private readonly bool _isOutput;

            public VolumeCallbackSink(WindowsAudioEngine owner, bool isOutput)
            {
                _owner = owner;
                _isOutput = isOutput;
            }

            public unsafe int OnNotify(IntPtr pNotifyData)
            {
                try
                {
                    if (pNotifyData != IntPtr.Zero)
                    {
                        var data = Marshal.PtrToStructure<AudioVolumeNotificationData>(pNotifyData);
                        float ch0 = data.ChannelVolume0;
                        float ch1 = ch0;
                        if (data.Channels >= 2)
                        {
                            int ch0Offset = (int)Marshal.OffsetOf<AudioVolumeNotificationData>(nameof(AudioVolumeNotificationData.ChannelVolume0));
                            ch1 = *(float*)IntPtr.Add(pNotifyData, ch0Offset + sizeof(float));
                        }
                        _owner.OnEndpointVolumeNotified(_isOutput, data.MasterVolume, data.Muted, data.Channels, ch0, ch1);
                    }
                }
                catch
                {
                }
                return 0;
            }
        }

        private sealed class SessionNotificationSink : IAudioSessionNotification
        {
            private readonly WindowsAudioEngine _owner;

            public SessionNotificationSink(WindowsAudioEngine owner)
            {
                _owner = owner;
            }

            public int OnSessionCreated(object? newSession)
            {
                try
                {
                    _owner.OnAudioSessionCreated(newSession);
                }
                catch
                {
                }
                return 0;
            }
        }

        private sealed class DeviceNotificationSink : IMMNotificationClient
        {
            private readonly WindowsAudioEngine _owner;

            public DeviceNotificationSink(WindowsAudioEngine owner)
            {
                _owner = owner;
            }

            public int OnDeviceStateChanged(string deviceId, uint newState)
            {
                _owner.ScheduleRebind(rebindOutput: true, rebindInput: true);
                return 0;
            }

            public int OnDeviceAdded(string pwstrDeviceId)
            {
                _owner.ScheduleRebind(rebindOutput: true, rebindInput: true);
                return 0;
            }

            public int OnDeviceRemoved(string deviceId)
            {
                _owner.ScheduleRebind(rebindOutput: true, rebindInput: true);
                return 0;
            }

            public int OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? defaultDeviceId)
            {
                if (role == ERole.Console || role == ERole.Multimedia)
                {
                    _owner.ScheduleRebind(
                        rebindOutput: flow == EDataFlow.Render || flow == EDataFlow.All,
                        rebindInput: flow == EDataFlow.Capture || flow == EDataFlow.All);
                }
                return 0;
            }

            public int OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
            {
                if (key.fmtid == AudioConstants.PKEY_Device_FriendlyName.fmtid && key.pid == AudioConstants.PKEY_Device_FriendlyName.pid)
                {
                    _owner.ScheduleRebind(rebindOutput: true, rebindInput: true);
                }
                return 0;
            }
        }
    }
}

