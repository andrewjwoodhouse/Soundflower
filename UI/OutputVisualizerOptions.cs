namespace Soundflower.UI
{
    public enum OutputVisualizerStyle
    {
        AnalogVu = 0,
        ModernVu = 1,
        GraphicEqualizer = 2,
        MirrorStereo = 3
    }

    public enum GraphicEqColorScheme
    {
        Studio = 0,
        Console = 1,
        SunsetEmber = 2,
        ArcticMinimal = 3
    }

    internal struct OutputVisualizerOptions : IEquatable<OutputVisualizerOptions>
    {
        public static readonly string[] EqColorSchemeNames =
        [
            "Studio",
            "Console",
            "Sunset Ember",
            "Arctic Minimal"
        ];

        public static readonly string[] BarStyleNames =
        [
            "Segmented LED",
            "Solid Bars"
        ];

        public GraphicEqColorScheme ColorScheme;
        public LargeVisualizerSensitivity Sensitivity;
        public VuMeterBallistics VuBallistics;
        public bool SolidBars;
        public bool PeakHoldEnabled;
        public bool PeakClipLedEnabled;
        public bool DialGlowEnabled;

        public float SensitivityGain => Sensitivity switch
        {
            LargeVisualizerSensitivity.Low => 0.70f,
            LargeVisualizerSensitivity.High => 1.45f,
            LargeVisualizerSensitivity.Ultra => 1.95f,
            _ => 1.0f
        };

        public static OutputVisualizerOptions DefaultFor(OutputVisualizerStyle style) => new()
        {
            ColorScheme = GraphicEqColorScheme.Studio,
            Sensitivity = LargeVisualizerSensitivity.Normal,
            VuBallistics = VuMeterBallistics.StudioStandard,
            SolidBars = false,
            PeakHoldEnabled = true,
            PeakClipLedEnabled = true,
            DialGlowEnabled = true
        };

        public bool Equals(OutputVisualizerOptions other) =>
            ColorScheme == other.ColorScheme &&
            Sensitivity == other.Sensitivity &&
            VuBallistics == other.VuBallistics &&
            SolidBars == other.SolidBars &&
            PeakHoldEnabled == other.PeakHoldEnabled &&
            PeakClipLedEnabled == other.PeakClipLedEnabled &&
            DialGlowEnabled == other.DialGlowEnabled;

        public override bool Equals(object? obj) => obj is OutputVisualizerOptions other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(
            ColorScheme, Sensitivity, VuBallistics, SolidBars, PeakHoldEnabled, PeakClipLedEnabled, DialGlowEnabled);

        public static bool operator ==(OutputVisualizerOptions left, OutputVisualizerOptions right) => left.Equals(right);
        public static bool operator !=(OutputVisualizerOptions left, OutputVisualizerOptions right) => !left.Equals(right);
    }

    internal sealed class OutputVisualizerStyleConfig
    {
        public int ColorScheme { get; set; } = (int)GraphicEqColorScheme.Studio;
        public int Sensitivity { get; set; } = (int)LargeVisualizerSensitivity.Normal;
        public int VuBallistics { get; set; } = (int)VuMeterBallistics.StudioStandard;
        public bool? SolidBars { get; set; }
        public bool PeakHoldEnabled { get; set; } = true;
        public bool PeakClipLedEnabled { get; set; } = true;
        public bool DialGlowEnabled { get; set; } = true;

        public OutputVisualizerOptions ToOptions(OutputVisualizerStyle style)
        {
            OutputVisualizerOptions def = OutputVisualizerOptions.DefaultFor(style);
            return new OutputVisualizerOptions
            {
                ColorScheme = (GraphicEqColorScheme)Math.Clamp(ColorScheme, 0, OutputVisualizerOptions.EqColorSchemeNames.Length - 1),
                Sensitivity = (LargeVisualizerSensitivity)Math.Clamp(Sensitivity, 0, LargeVisualizerOptions.SensitivityNames.Length - 1),
                VuBallistics = (VuMeterBallistics)Math.Clamp(VuBallistics, 0, LargeVisualizerOptions.VuBallisticsNames.Length - 1),
                SolidBars = SolidBars ?? def.SolidBars,
                PeakHoldEnabled = PeakHoldEnabled,
                PeakClipLedEnabled = PeakClipLedEnabled,
                DialGlowEnabled = DialGlowEnabled
            };
        }

        public static OutputVisualizerStyleConfig FromOptions(OutputVisualizerOptions options) => new()
        {
            ColorScheme = (int)options.ColorScheme,
            Sensitivity = (int)options.Sensitivity,
            VuBallistics = (int)options.VuBallistics,
            SolidBars = options.SolidBars,
            PeakHoldEnabled = options.PeakHoldEnabled,
            PeakClipLedEnabled = options.PeakClipLedEnabled,
            DialGlowEnabled = options.DialGlowEnabled
        };
    }
}
