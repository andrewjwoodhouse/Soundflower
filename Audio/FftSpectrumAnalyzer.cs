namespace Soundflower.Audio
{
    /// <summary>
    /// Fast, low-allocation stereo FFT analyzer that turns raw Left/Right audio samples into:
    /// - 16-band L/R graphic equalizer data with smooth ballistic decay and peak hold
    /// - 32-band stereo spectrum, waveform snapshot, and bass/mid/treble/beat energy for Large Visualizations
    /// </summary>
    public sealed class FftSpectrumAnalyzer
    {
        public const int FftSize = 1024;
        public const int BandCount = 16;
        public const int LargeBandCount = VisualizerFrame.SpectrumBands;
        public const int WaveSampleCount = VisualizerFrame.WaveformSamples;

        private const int SmoothHopSize = 256;
        private const int StandardHopSize = 512;
        private const float MinDb = -56f;
        private const float MaxDb = -4f;
        private const float PeakHoldSeconds = 0.42f;
        private const float BandReleasePerSecond = 2.6f;
        private const float PeakFallPerSecond = 0.85f;

        private readonly object _sync = new();

        // Precomputed radix-2 FFT bit-reversal & twiddle tables (computed once, zero trig calls in hot loop)
        private static readonly int[] BitRev = BuildBitReversalTable(FftSize);
        private static readonly float[] TwiddleRe = BuildTwiddleTable(FftSize, isSin: false);
        private static readonly float[] TwiddleIm = BuildTwiddleTable(FftSize, isSin: true);

        private readonly float[] _ringLeft = new float[FftSize];
        private readonly float[] _ringRight = new float[FftSize];
        private int _ringWritePos;
        private int _samplesSinceLastFft;

        // Dedicated continuous 4096-sample FIFO for lossless X-Y oscilloscope beam streaming
        private const int OscRingSize = 4096;
        private readonly float[] _oscRingLeft = new float[OscRingSize];
        private readonly float[] _oscRingRight = new float[OscRingSize];
        private long _oscWriteTotal;
        private long _oscReadTotal;

        private readonly float[] _window = new float[FftSize];
        private readonly float[] _fftReal = new float[FftSize];
        private readonly float[] _fftImag = new float[FftSize];
        private readonly float[] _fftMagSq = new float[FftSize / 2];

        // 16-band compact EQ mapping
        private readonly int[] _bandBinStart = new int[BandCount];
        private readonly int[] _bandBinEnd = new int[BandCount];
        private readonly float[] _bandTiltDb = new float[BandCount];

        // 32-band large visualizer mapping
        private readonly int[] _largeBinStart = new int[LargeBandCount];
        private readonly int[] _largeBinEnd = new int[LargeBandCount];
        private readonly float[] _largeTiltDb = new float[LargeBandCount];

        private int _configuredSampleRate;

        // 16-band state
        private readonly float[] _targetLeft = new float[BandCount];
        private readonly float[] _targetRight = new float[BandCount];
        private readonly float[] _displayLeft = new float[BandCount];
        private readonly float[] _displayRight = new float[BandCount];
        private readonly float[] _peakLeft = new float[BandCount];
        private readonly float[] _peakRight = new float[BandCount];
        private readonly float[] _peakHoldLeft = new float[BandCount];
        private readonly float[] _peakHoldRight = new float[BandCount];

        // 32-band large state
        private readonly float[] _largeTargetLeft = new float[LargeBandCount];
        private readonly float[] _largeTargetRight = new float[LargeBandCount];
        private readonly float[] _largeDisplayLeft = new float[LargeBandCount];
        private readonly float[] _largeDisplayRight = new float[LargeBandCount];
        private readonly float[] _largeDisplayMono = new float[LargeBandCount];
        private readonly float[] _largePeakMono = new float[LargeBandCount];
        private readonly float[] _largePeakHoldMono = new float[LargeBandCount];

        private float _bassSmooth;
        private float _midSmooth;
        private float _trebleSmooth;
        private float _bassAvg;
        private float _beatImpulse;

        private long _lastAudioTicks;
        private bool _highFrameRateMode;
        private bool _ringHasSignal;

        public bool HighFrameRateMode
        {
            get => Volatile.Read(ref _highFrameRateMode);
            set => Volatile.Write(ref _highFrameRateMode, value);
        }

        public FftSpectrumAnalyzer()
        {
            for (int i = 0; i < FftSize; i++)
            {
                _window[i] = 0.5f * (1f - MathF.Cos(2f * MathF.PI * i / (FftSize - 1)));
            }

            ConfigureSampleRate(48000);
        }

        public void ConfigureSampleRate(int sampleRate)
        {
            if (sampleRate <= 0) sampleRate = 48000;
            lock (_sync)
            {
                if (_configuredSampleRate == sampleRate) return;
                _configuredSampleRate = sampleRate;

                BuildBandTable(sampleRate, BandCount, _bandBinStart, _bandBinEnd, _bandTiltDb);
                BuildBandTable(sampleRate, LargeBandCount, _largeBinStart, _largeBinEnd, _largeTiltDb);
            }
        }

        private static void BuildBandTable(int sampleRate, int count, int[] starts, int[] ends, float[] tiltDb)
        {
            float minFreq = 45f;
            float maxFreq = MathF.Min(16000f, sampleRate * 0.46f);
            float ratio = maxFreq / minFreq;
            float binHz = (float)sampleRate / FftSize;
            int maxBin = (FftSize / 2) - 1;

            int prevEnd = 0;
            for (int b = 0; b < count; b++)
            {
                float f0 = minFreq * MathF.Pow(ratio, (float)b / count);
                float f1 = minFreq * MathF.Pow(ratio, (float)(b + 1) / count);

                int start = Math.Clamp((int)MathF.Floor(f0 / binHz), 1, maxBin);
                int end = Math.Clamp((int)MathF.Ceiling(f1 / binHz), start, maxBin);

                if (start <= prevEnd && prevEnd < maxBin)
                {
                    start = prevEnd + 1;
                    if (end < start) end = start;
                }

                starts[b] = start;
                ends[b] = end;
                prevEnd = end;
                tiltDb[b] = (b / (float)(count - 1)) * 9.0f;
            }
        }

        public void Reset()
        {
            lock (_sync)
            {
                Array.Clear(_ringLeft);
                Array.Clear(_ringRight);
                Array.Clear(_oscRingLeft);
                Array.Clear(_oscRingRight);
                Array.Clear(_targetLeft);
                Array.Clear(_targetRight);
                Array.Clear(_largeTargetLeft);
                Array.Clear(_largeTargetRight);
                _ringWritePos = 0;
                _oscWriteTotal = 0;
                _oscReadTotal = 0;
                _samplesSinceLastFft = 0;
            }
        }

        public void AddSilentSamples(int count)
        {
            if (count <= 0) return;

            lock (_sync)
            {
                // Avoid running 1024-pt FFTs on pure silence; clear ring once on transition so old samples don't bleed on resume
                if (_ringHasSignal)
                {
                    Array.Clear(_ringLeft);
                    Array.Clear(_ringRight);
                    _ringHasSignal = false;
                }
                Array.Clear(_targetLeft);
                Array.Clear(_targetRight);
                Array.Clear(_largeTargetLeft);
                Array.Clear(_largeTargetRight);
                _samplesSinceLastFft = 0;
            }
        }

        public void AddStereoSamples(ReadOnlySpan<float> left, ReadOnlySpan<float> right, int count, int sampleRate)
        {
            if (count <= 0) return;

            int hopSize = HighFrameRateMode ? SmoothHopSize : StandardHopSize;

            lock (_sync)
            {
                _ringHasSignal = true;
                if (_configuredSampleRate != sampleRate)
                {
                    ConfigureSampleRate(sampleRate);
                }

                for (int i = 0; i < count; i++)
                {
                    float l = left[i];
                    float r = right[i];

                    _ringLeft[_ringWritePos] = l;
                    _ringRight[_ringWritePos] = r;
                    _ringWritePos = (_ringWritePos + 1) & (FftSize - 1);

                    int oscIdx = (int)(_oscWriteTotal & (OscRingSize - 1));
                    _oscRingLeft[oscIdx] = l;
                    _oscRingRight[oscIdx] = r;
                    _oscWriteTotal++;

                    _samplesSinceLastFft++;

                    if (_samplesSinceLastFft >= hopSize)
                    {
                        _samplesSinceLastFft = 0;
                        ComputeChannelBands(_ringLeft, _targetLeft, _largeTargetLeft);
                        ComputeChannelBands(_ringRight, _targetRight, _largeTargetRight);
                    }
                }

                _lastAudioTicks = Environment.TickCount64;
            }
        }

        public void CopyDisplayState(
            float deltaSeconds,
            float[] leftBands,
            float[] leftPeaks,
            float[] rightBands,
            float[] rightPeaks)
        {
            float dt = Math.Clamp(deltaSeconds, 0.001f, 0.1f);

            lock (_sync)
            {
                bool isSilent = (Environment.TickCount64 - _lastAudioTicks) > 85;
                if (isSilent)
                {
                    Array.Clear(_targetLeft);
                    Array.Clear(_targetRight);
                    Array.Clear(_largeTargetLeft);
                    Array.Clear(_largeTargetRight);
                }

                UpdateBallistics(_targetLeft, _displayLeft, _peakLeft, _peakHoldLeft, dt);
                UpdateBallistics(_targetRight, _displayRight, _peakRight, _peakHoldRight, dt);

                Array.Copy(_displayLeft, leftBands, BandCount);
                Array.Copy(_peakLeft, leftPeaks, BandCount);
                Array.Copy(_displayRight, rightBands, BandCount);
                Array.Copy(_peakRight, rightPeaks, BandCount);
            }
        }

        public void CopyLargeVisualizerFrame(float deltaSeconds, VisualizerFrame frame)
        {
            float dt = Math.Clamp(deltaSeconds, 0.001f, 0.1f);

            lock (_sync)
            {
                bool isSilent = (Environment.TickCount64 - _lastAudioTicks) > 85;
                if (isSilent)
                {
                    Array.Clear(_largeTargetLeft);
                    Array.Clear(_largeTargetRight);
                }

                float release = BandReleasePerSecond * dt;
                float peakFall = PeakFallPerSecond * dt;
                float attack = MathF.Min(1f, dt * 28f);

                float bassSum = 0f;
                float midSum = 0f;
                float trebleSum = 0f;

                for (int b = 0; b < LargeBandCount; b++)
                {
                    float tl = _largeTargetLeft[b];
                    float tr = _largeTargetRight[b];

                    _largeDisplayLeft[b] = tl >= _largeDisplayLeft[b]
                        ? _largeDisplayLeft[b] + (tl - _largeDisplayLeft[b]) * attack
                        : MathF.Max(tl, _largeDisplayLeft[b] - release);

                    _largeDisplayRight[b] = tr >= _largeDisplayRight[b]
                        ? _largeDisplayRight[b] + (tr - _largeDisplayRight[b]) * attack
                        : MathF.Max(tr, _largeDisplayRight[b] - release);

                    float mono = (_largeDisplayLeft[b] + _largeDisplayRight[b]) * 0.5f;
                    _largeDisplayMono[b] = mono;

                    if (mono >= _largePeakMono[b])
                    {
                        _largePeakMono[b] = mono;
                        _largePeakHoldMono[b] = PeakHoldSeconds;
                    }
                    else if (_largePeakHoldMono[b] > 0f)
                    {
                        _largePeakHoldMono[b] -= dt;
                    }
                    else
                    {
                        _largePeakMono[b] = MathF.Max(mono, _largePeakMono[b] - peakFall);
                    }

                    if (b < 6) bassSum += mono;
                    else if (b < 18) midSum += mono;
                    else trebleSum += mono;
                }

                float bass = bassSum / 6f;
                float mid = midSum / 12f;
                float treble = trebleSum / 14f;

                float smoothAlpha = MathF.Min(1f, dt * 14f);
                _bassSmooth += (bass - _bassSmooth) * smoothAlpha;
                _midSmooth += (mid - _midSmooth) * smoothAlpha;
                _trebleSmooth += (treble - _trebleSmooth) * smoothAlpha;

                // Lightweight onset / beat pulse tracker
                _bassAvg += (bass - _bassAvg) * MathF.Min(1f, dt * 3.5f);
                float spike = bass - (_bassAvg + 0.08f);
                if (spike > 0f && bass > 0.18f)
                {
                    _beatImpulse = MathF.Min(1f, MathF.Max(_beatImpulse, spike * 3.2f));
                }
                else
                {
                    _beatImpulse = MathF.Max(0f, _beatImpulse - (dt * 3.4f));
                }

                Array.Copy(_largeDisplayMono, frame.Spectrum, LargeBandCount);
                Array.Copy(_largePeakMono, frame.SpectrumPeaks, LargeBandCount);
                Array.Copy(_largeDisplayLeft, frame.LeftSpectrum, LargeBandCount);
                Array.Copy(_largeDisplayRight, frame.RightSpectrum, LargeBandCount);

                // Copy decimated waveform snapshot + 100% lossless contiguous stereo stream for X-Y Oscilloscope
                if (isSilent)
                {
                    Array.Clear(frame.LeftWave);
                    Array.Clear(frame.RightWave);
                    frame.OscSampleCount = 0;
                    _oscReadTotal = _oscWriteTotal;
                }
                else
                {
                    int stride = FftSize / WaveSampleCount; // 8
                    int startPos = _ringWritePos;
                    for (int i = 0; i < WaveSampleCount; i++)
                    {
                        int idx = (startPos + (i * stride)) & (FftSize - 1);
                        frame.LeftWave[i] = _ringLeft[idx];
                        frame.RightWave[i] = _ringRight[idx];
                    }

                    long unread = _oscWriteTotal - _oscReadTotal;
                    if (unread > 0)
                    {
                        int oscCount = (int)Math.Min(unread, VisualizerFrame.OscilloscopeSamples);
                        long startSample = _oscWriteTotal - oscCount;
                        for (int i = 0; i < oscCount; i++)
                        {
                            int idx = (int)((startSample + i) & (OscRingSize - 1));
                            frame.OscLeft[i] = _oscRingLeft[idx];
                            frame.OscRight[i] = _oscRingRight[idx];
                        }
                        frame.OscSampleCount = oscCount;
                        _oscReadTotal = _oscWriteTotal;
                    }
                    else
                    {
                        frame.OscSampleCount = 0;
                    }
                }

                frame.Bass = _bassSmooth;
                frame.Mid = _midSmooth;
                frame.Treble = _trebleSmooth;
                frame.Energy = (_bassSmooth * 0.45f) + (_midSmooth * 0.35f) + (_trebleSmooth * 0.20f);
                frame.BeatImpulse = _beatImpulse;
            }
        }

        private static void UpdateBallistics(
            float[] target,
            float[] display,
            float[] peak,
            float[] peakHold,
            float dt)
        {
            float release = BandReleasePerSecond * dt;
            float peakFall = PeakFallPerSecond * dt;
            float attack = MathF.Min(1f, dt * 28f);

            for (int b = 0; b < target.Length; b++)
            {
                float t = target[b];
                display[b] = t >= display[b]
                    ? display[b] + (t - display[b]) * attack
                    : MathF.Max(t, display[b] - release);

                if (display[b] >= peak[b])
                {
                    peak[b] = display[b];
                    peakHold[b] = PeakHoldSeconds;
                }
                else if (peakHold[b] > 0f)
                {
                    peakHold[b] -= dt;
                }
                else
                {
                    peak[b] = MathF.Max(display[b], peak[b] - peakFall);
                }
            }
        }

        private void ComputeChannelBands(float[] ring, float[] out16, float[] out32)
        {
            int pos = _ringWritePos;
            const int mask = FftSize - 1;
            int[] bitRev = BitRev;
            float[] window = _window;
            float[] re = _fftReal;
            float[] im = _fftImag;

            // Combined windowing + bit-reversal scatter in a single pass
            for (int i = 0; i < FftSize; i++)
            {
                int dst = bitRev[i];
                re[dst] = ring[(pos + i) & mask] * window[i];
                im[dst] = 0f;
            }

            RunRadix2FftPrecomputed(re, im);

            // Compute squared normalized magnitude once for all positive-frequency bins
            const float normSq = (2f / FftSize) * (2f / FftSize);
            float[] magSq = _fftMagSq;
            int half = FftSize / 2;
            for (int bin = 0; bin < half; bin++)
            {
                float r = re[bin];
                float m = im[bin];
                magSq[bin] = ((r * r) + (m * m)) * normSq;
            }

            FillBandMagnitudes(_bandBinStart, _bandBinEnd, _bandTiltDb, out16);
            FillBandMagnitudes(_largeBinStart, _largeBinEnd, _largeTiltDb, out32);
        }

        private void FillBandMagnitudes(int[] starts, int[] ends, float[] tiltDb, float[] outputBands)
        {
            const float dbSpan = MaxDb - MinDb;
            float[] magSq = _fftMagSq;

            for (int b = 0; b < outputBands.Length; b++)
            {
                int start = starts[b];
                int end = ends[b];

                float sumSq = 0f;
                float maxSq = 0f;
                int count = (end - start) + 1;

                for (int bin = start; bin <= end; bin++)
                {
                    float mSq = magSq[bin];
                    sumSq += mSq;
                    if (mSq > maxSq) maxSq = mSq;
                }

                float rms = MathF.Sqrt(sumSq / Math.Max(1, count));
                float maxMag = MathF.Sqrt(maxSq);
                float combined = (rms * 0.65f) + (maxMag * 0.35f);

                float db = (20f * MathF.Log10(combined + 1e-6f)) + tiltDb[b];
                float normalized = Math.Clamp((db - MinDb) / dbSpan, 0f, 1f);

                outputBands[b] = normalized >= outputBands[b]
                    ? normalized
                    : (outputBands[b] * 0.55f) + (normalized * 0.45f);
            }
        }

        private static int[] BuildBitReversalTable(int n)
        {
            var table = new int[n];
            int bits = 0;
            for (int t = n; t > 1; t >>= 1) bits++;
            for (int i = 0; i < n; i++)
            {
                int x = i;
                int rev = 0;
                for (int b = 0; b < bits; b++)
                {
                    rev = (rev << 1) | (x & 1);
                    x >>= 1;
                }
                table[i] = rev;
            }
            return table;
        }

        private static float[] BuildTwiddleTable(int n, bool isSin)
        {
            // Flat table across all radix-2 stages (total length = n - 1)
            var table = new float[n];
            int offset = 0;
            for (int len = 2; len <= n; len <<= 1)
            {
                int half = len >> 1;
                float step = -2f * MathF.PI / len;
                for (int k = 0; k < half; k++)
                {
                    float angle = step * k;
                    table[offset + k] = isSin ? MathF.Sin(angle) : MathF.Cos(angle);
                }
                offset += half;
            }
            return table;
        }

        private static void RunRadix2FftPrecomputed(float[] real, float[] imag)
        {
            int n = real.Length;
            float[] twRe = TwiddleRe;
            float[] twIm = TwiddleIm;
            int twOffset = 0;

            for (int len = 2; len <= n; len <<= 1)
            {
                int halfLen = len >> 1;

                for (int i = 0; i < n; i += len)
                {
                    for (int k = 0; k < halfLen; k++)
                    {
                        int uIdx = i + k;
                        int vIdx = uIdx + halfLen;

                        float wRe = twRe[twOffset + k];
                        float wIm = twIm[twOffset + k];

                        float uRe = real[uIdx];
                        float uIm = imag[uIdx];
                        float vRawRe = real[vIdx];
                        float vRawIm = imag[vIdx];

                        float vRe = (vRawRe * wRe) - (vRawIm * wIm);
                        float vIm = (vRawRe * wIm) + (vRawIm * wRe);

                        real[uIdx] = uRe + vRe;
                        imag[uIdx] = uIm + vIm;
                        real[vIdx] = uRe - vRe;
                        imag[vIdx] = uIm - vIm;
                    }
                }

                twOffset += halfLen;
            }
        }
    }
}
