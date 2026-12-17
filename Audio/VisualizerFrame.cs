namespace Soundflower.Audio
{
    /// <summary>
    /// Pre-allocated snapshot transferred from the audio engine to Large Visualizations each frame
    /// with zero per-frame heap allocations.
    /// </summary>
    public sealed class VisualizerFrame
    {
        public const int SpectrumBands = 32;
        public const int WaveformSamples = 128;
        public const int OscilloscopeSamples = 2048;

        public readonly float[] Spectrum = new float[SpectrumBands];
        public readonly float[] SpectrumPeaks = new float[SpectrumBands];
        public readonly float[] LeftSpectrum = new float[SpectrumBands];
        public readonly float[] RightSpectrum = new float[SpectrumBands];
        public readonly float[] LeftWave = new float[WaveformSamples];
        public readonly float[] RightWave = new float[WaveformSamples];
        public readonly float[] OscLeft = new float[OscilloscopeSamples];
        public readonly float[] OscRight = new float[OscilloscopeSamples];
        public int OscSampleCount;

        public float Bass;
        public float Mid;
        public float Treble;
        public float Energy;
        public float BeatImpulse;
    }
}

