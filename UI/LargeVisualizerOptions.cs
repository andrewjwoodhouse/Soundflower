using Soundflower.UI.Controls;

namespace Soundflower.UI
{
    [Flags]
    internal enum LargeVisualizerCapabilities
    {
        None = 0,
        ColorTheme = 1 << 0,
        Sensitivity = 1 << 1,
        Speed = 1 << 2,
        VuBallistics = 1 << 3,
        PeakHold = 1 << 4,
        BeatReactivity = 1 << 5,
        MirrorSymmetry = 1 << 6,
        HighGlow = 1 << 7,
        OscilloscopeCrt = 1 << 8
    }

    public enum LargeVisualizerColorTheme
    {
        StyleNative = 0,
        NeonCyber = 1,
        SunsetEmber = 2,
        ArcticIce = 3,
        EmeraldMatrix = 4,
        MonochromeStudio = 5
    }

    public enum LargeVisualizerSensitivity
    {
        Low = 0,
        Normal = 1,
        High = 2,
        Ultra = 3
    }

    public enum LargeVisualizerSpeed
    {
        Slow = 0,
        Normal = 1,
        Fast = 2
    }

    public enum VuMeterBallistics
    {
        VintageSmooth = 0,
        StudioStandard = 1,
        FastPeakPpm = 2
    }

    internal sealed class StyleSettingsMetadata
    {
        public LargeVisualizerCapabilities Capabilities { get; init; }
        public string? SpeedMenuLabel { get; init; }
        public string? CustomModeLabel { get; init; }
        public string[]? CustomModeOptions { get; init; }
        public int DefaultCustomMode { get; init; } = 1;
        public string? CustomMode2Label { get; init; }
        public string[]? CustomMode2Options { get; init; }
        public int DefaultCustomMode2 { get; init; } = 0;
        public string? CustomMode3Label { get; init; }
        public string[]? CustomMode3Options { get; init; }
        public int DefaultCustomMode3 { get; init; } = 1;
        public string? CustomToggleALabel { get; init; }
        public bool DefaultCustomToggleA { get; init; } = true;
        public string? CustomToggleBLabel { get; init; }
        public bool DefaultCustomToggleB { get; init; } = true;
    }

    internal struct LargeVisualizerOptions : IEquatable<LargeVisualizerOptions>
    {
        public static readonly string[] ColorThemeNames =
        [
            "Style Native (Default)",
            "Neon Cyber",
            "Sunset Ember",
            "Arctic Ice",
            "Emerald Matrix",
            "Monochrome Studio"
        ];

        public static readonly string[] SensitivityNames =
        [
            "Low (0.7\u00D7)",
            "Normal (1.0\u00D7)",
            "High (1.45\u00D7)",
            "Ultra (1.95\u00D7)"
        ];

        public static readonly string[] SpeedNames =
        [
            "Slow (0.6\u00D7)",
            "Normal (1.0\u00D7)",
            "Fast (1.5\u00D7)"
        ];

        public static readonly string[] VuBallisticsNames =
        [
            "Vintage (Smooth)",
            "Studio (Standard)",
            "Fast (Peak / PPM)"
        ];

        public LargeVisualizerColorTheme ColorTheme;
        public LargeVisualizerSensitivity Sensitivity;
        public LargeVisualizerSpeed Speed;
        public VuMeterBallistics VuBallistics;
        public bool PeakHoldEnabled;
        public bool BeatReactivityEnabled;
        public bool MirrorSymmetryEnabled;
        public bool HighGlowEnabled;
        public int CustomMode;
        public int CustomMode2;
        public int CustomMode3;
        public bool CustomToggleA;
        public bool CustomToggleB;

        public float SensitivityGain => Sensitivity switch
        {
            LargeVisualizerSensitivity.Low => 0.70f,
            LargeVisualizerSensitivity.High => 1.45f,
            LargeVisualizerSensitivity.Ultra => 1.95f,
            _ => 1.0f
        };

        public float SpeedMultiplier => Speed switch
        {
            LargeVisualizerSpeed.Slow => 0.60f,
            LargeVisualizerSpeed.Fast => 1.50f,
            _ => 1.0f
        };

        public static LargeVisualizerOptions Default => DefaultFor(LargeVisualizerStyle.MeshGrid);

        public static LargeVisualizerOptions DefaultFor(LargeVisualizerStyle style)
        {
            StyleSettingsMetadata meta = GetMetadata(style);
            return new LargeVisualizerOptions
            {
                ColorTheme = LargeVisualizerColorTheme.StyleNative,
                Sensitivity = LargeVisualizerSensitivity.Normal,
                Speed = LargeVisualizerSpeed.Normal,
                VuBallistics = VuMeterBallistics.StudioStandard,
                PeakHoldEnabled = true,
                BeatReactivityEnabled = true,
                MirrorSymmetryEnabled = false,
                HighGlowEnabled = false,
                CustomMode = meta.DefaultCustomMode,
                CustomMode2 = meta.DefaultCustomMode2,
                CustomMode3 = meta.DefaultCustomMode3,
                CustomToggleA = meta.DefaultCustomToggleA,
                CustomToggleB = meta.DefaultCustomToggleB
            };
        }

        public bool Equals(LargeVisualizerOptions other) =>
            ColorTheme == other.ColorTheme &&
            Sensitivity == other.Sensitivity &&
            Speed == other.Speed &&
            VuBallistics == other.VuBallistics &&
            PeakHoldEnabled == other.PeakHoldEnabled &&
            BeatReactivityEnabled == other.BeatReactivityEnabled &&
            MirrorSymmetryEnabled == other.MirrorSymmetryEnabled &&
            HighGlowEnabled == other.HighGlowEnabled &&
            CustomMode == other.CustomMode &&
            CustomMode2 == other.CustomMode2 &&
            CustomMode3 == other.CustomMode3 &&
            CustomToggleA == other.CustomToggleA &&
            CustomToggleB == other.CustomToggleB;

        public override bool Equals(object? obj) => obj is LargeVisualizerOptions other && Equals(other);

        public override int GetHashCode()
        {
            var hc = new HashCode();
            hc.Add(ColorTheme);
            hc.Add(Sensitivity);
            hc.Add(Speed);
            hc.Add(VuBallistics);
            hc.Add(PeakHoldEnabled);
            hc.Add(BeatReactivityEnabled);
            hc.Add(MirrorSymmetryEnabled);
            hc.Add(HighGlowEnabled);
            hc.Add(CustomMode);
            hc.Add(CustomMode2);
            hc.Add(CustomMode3);
            hc.Add(CustomToggleA);
            hc.Add(CustomToggleB);
            return hc.ToHashCode();
        }

        public static bool operator ==(LargeVisualizerOptions left, LargeVisualizerOptions right) => left.Equals(right);
        public static bool operator !=(LargeVisualizerOptions left, LargeVisualizerOptions right) => !left.Equals(right);

        public static LargeVisualizerCapabilities GetCapabilities(LargeVisualizerStyle style) => GetMetadata(style).Capabilities;

        private static readonly StyleSettingsMetadata[] MetadataTable = BuildMetadataTable();

        public static StyleSettingsMetadata GetMetadata(LargeVisualizerStyle style)
        {
            int idx = (int)style;
            if ((uint)idx < (uint)MetadataTable.Length)
            {
                return MetadataTable[idx];
            }
            return MetadataTable[0];
        }

        private static StyleSettingsMetadata[] BuildMetadataTable()
        {
            const LargeVisualizerCapabilities BaseAnim =
                LargeVisualizerCapabilities.ColorTheme |
                LargeVisualizerCapabilities.Sensitivity |
                LargeVisualizerCapabilities.Speed |
                LargeVisualizerCapabilities.HighGlow;

            return
            [
                // 0. MeshGrid
                new()
                {
                    Capabilities = BaseAnim | LargeVisualizerCapabilities.MirrorSymmetry,
                    SpeedMenuLabel = "Wave Speed",
                    CustomMode2Label = "Grid Shape",
                    CustomMode2Options = ["Plane", "Sphere"],
                    DefaultCustomMode2 = 0,
                    CustomModeLabel = "Mesh Style",
                    CustomModeOptions = ["Wireframe Grid", "Horizontal Lines", "Cross-Mesh Peaks"],
                    DefaultCustomMode = 0,
                    CustomMode3Label = "Wave Height",
                    CustomMode3Options = ["Low (0.55\u00D7)", "Normal (1.0\u00D7)", "High (1.6\u00D7)", "Extreme (2.2\u00D7)"],
                    DefaultCustomMode3 = 1,
                    CustomToggleALabel = "Center Bass Ripple",
                    DefaultCustomToggleA = true
                },
                // 1. EqualizerRings
                new()
                {
                    Capabilities = BaseAnim | LargeVisualizerCapabilities.BeatReactivity,
                    CustomModeLabel = "Ring Density",
                    CustomModeOptions = ["Sparse (10 Rings)", "Classic (16 Rings)", "Dense (24 Rings)"],
                    DefaultCustomMode = 1,
                    CustomToggleALabel = "Waveform Wobble",
                    DefaultCustomToggleA = true,
                    CustomToggleBLabel = "Rainbow Hue Cycle",
                    DefaultCustomToggleB = true
                },
                // 2. WavyForm
                new()
                {
                    Capabilities = BaseAnim | LargeVisualizerCapabilities.MirrorSymmetry,
                    CustomToggleALabel = "Perspective Light Rays",
                    DefaultCustomToggleA = true,
                    CustomToggleBLabel = "Horizon Bloom",
                    DefaultCustomToggleB = true
                },
                // 3. TexturedSphere
                new()
                {
                    Capabilities = BaseAnim | LargeVisualizerCapabilities.BeatReactivity,
                    CustomModeLabel = "Spike Length",
                    CustomModeOptions = ["Subtle", "Classic", "Dramatic"],
                    DefaultCustomMode = 1,
                    CustomToggleALabel = "Glowing Tip Nodes",
                    DefaultCustomToggleA = true
                },
                // 4. DotGrid
                new()
                {
                    Capabilities = LargeVisualizerCapabilities.ColorTheme | LargeVisualizerCapabilities.Sensitivity | LargeVisualizerCapabilities.MirrorSymmetry | LargeVisualizerCapabilities.HighGlow,
                    CustomModeLabel = "Dot Shape",
                    CustomModeOptions = ["Circles", "LED Squares", "Diamonds"],
                    DefaultCustomMode = 0,
                    CustomToggleALabel = "Wave Shimmer",
                    DefaultCustomToggleA = true
                },
                // 5. ParticleDance
                new()
                {
                    Capabilities = BaseAnim | LargeVisualizerCapabilities.BeatReactivity,
                    CustomModeLabel = "Particle Count",
                    CustomModeOptions = ["Minimal (60)", "Classic (130)", "Dense (200)"],
                    DefaultCustomMode = 1,
                    CustomToggleALabel = "Bokeh Halos",
                    DefaultCustomToggleA = true
                },
                // 6. AudioTunnel
                new()
                {
                    Capabilities = BaseAnim | LargeVisualizerCapabilities.BeatReactivity,
                    CustomModeLabel = "Spiral Arms",
                    CustomModeOptions = ["2 Arms", "3 Arms (Classic)", "5 Arms"],
                    DefaultCustomMode = 1,
                    CustomToggleALabel = "Center Vortex Rings",
                    DefaultCustomToggleA = true,
                    CustomToggleBLabel = "Reverse Direction",
                    DefaultCustomToggleB = false
                },
                // 7. FrequencyHallway
                new()
                {
                    Capabilities = BaseAnim | LargeVisualizerCapabilities.MirrorSymmetry,
                    CustomToggleALabel = "Floor Reflection",
                    DefaultCustomToggleA = true,
                    CustomToggleBLabel = "Horizon Glow",
                    DefaultCustomToggleB = true
                },
                // 8. PolarCurves
                new()
                {
                    Capabilities = BaseAnim | LargeVisualizerCapabilities.BeatReactivity,
                    CustomModeLabel = "Harmonic Complexity",
                    CustomModeOptions = ["Smooth", "Classic", "Intricate"],
                    DefaultCustomMode = 1,
                    CustomToggleALabel = "Background Starfield",
                    DefaultCustomToggleA = true,
                    CustomToggleBLabel = "Orbital Nodes",
                    DefaultCustomToggleB = true
                },
                // 9. LightFall
                new()
                {
                    Capabilities = BaseAnim | LargeVisualizerCapabilities.MirrorSymmetry,
                    CustomModeLabel = "Stream Density",
                    CustomModeOptions = ["Sparse (40)", "Classic (80)", "Dense (120)"],
                    DefaultCustomMode = 1,
                    CustomToggleALabel = "Falling Sparks",
                    DefaultCustomToggleA = true
                },
                // 10. ClassicSpectrum
                new()
                {
                    Capabilities = LargeVisualizerCapabilities.ColorTheme | LargeVisualizerCapabilities.Sensitivity | LargeVisualizerCapabilities.PeakHold | LargeVisualizerCapabilities.MirrorSymmetry | LargeVisualizerCapabilities.HighGlow,
                    CustomModeLabel = "Bar Style",
                    CustomModeOptions = ["Segmented LED", "Solid Bars", "Slim Bars"],
                    DefaultCustomMode = 0
                },
                // 11. Nostalgia
                new()
                {
                    Capabilities = BaseAnim | LargeVisualizerCapabilities.MirrorSymmetry,
                    CustomToggleALabel = "Waveform Ribbon",
                    DefaultCustomToggleA = true,
                    CustomToggleBLabel = "Center Core Glow",
                    DefaultCustomToggleB = true
                },
                // 12. Vectorscope
                new()
                {
                    Capabilities = LargeVisualizerCapabilities.ColorTheme | LargeVisualizerCapabilities.Sensitivity | LargeVisualizerCapabilities.HighGlow,
                    CustomModeLabel = "Phosphor Trails",
                    CustomModeOptions = ["Short (2)", "Medium (4)", "Long (7)"],
                    DefaultCustomMode = 1,
                    CustomToggleALabel = "Phase Graticule",
                    DefaultCustomToggleA = true,
                    CustomToggleBLabel = "Sample Nodes",
                    DefaultCustomToggleB = true
                },
                // 13. AnalogVuMeters
                new()
                {
                    Capabilities = LargeVisualizerCapabilities.Sensitivity | LargeVisualizerCapabilities.VuBallistics | LargeVisualizerCapabilities.PeakHold,
                    CustomToggleALabel = "Warm Backlight Glow",
                    DefaultCustomToggleA = true
                },
                // 14. ModernVuMeters
                new()
                {
                    Capabilities = LargeVisualizerCapabilities.Sensitivity | LargeVisualizerCapabilities.VuBallistics | LargeVisualizerCapabilities.PeakHold,
                    CustomToggleALabel = "Teal Dial Glow",
                    DefaultCustomToggleA = true
                },
                // 15. RadialSunburst
                new()
                {
                    Capabilities = BaseAnim | LargeVisualizerCapabilities.PeakHold | LargeVisualizerCapabilities.BeatReactivity,
                    CustomModeLabel = "Ray Count",
                    CustomModeOptions = ["32 Rays", "64 Rays (Classic)", "96 Rays"],
                    DefaultCustomMode = 1,
                    CustomToggleALabel = "Inner Reflection Rays",
                    DefaultCustomToggleA = true
                },
                // 16. AuroraBorealis
                new()
                {
                    Capabilities = BaseAnim | LargeVisualizerCapabilities.MirrorSymmetry,
                    CustomModeLabel = "Curtain Layers",
                    CustomModeOptions = ["Subtle (2)", "Classic (4)", "Lush (6)"],
                    DefaultCustomMode = 1,
                    CustomToggleALabel = "Starry Night Sky",
                    DefaultCustomToggleA = true
                },
                // 17. SilkWaves
                new()
                {
                    Capabilities = BaseAnim | LargeVisualizerCapabilities.MirrorSymmetry,
                    CustomModeLabel = "Ribbon Count",
                    CustomModeOptions = ["Minimal (4)", "Classic (7)", "Lush (10)"],
                    DefaultCustomMode = 1,
                    CustomToggleALabel = "Waveform Ripple",
                    DefaultCustomToggleA = true
                },
                // 18. StarfieldWarp
                new()
                {
                    Capabilities = BaseAnim | LargeVisualizerCapabilities.BeatReactivity,
                    CustomModeLabel = "Streak Length",
                    CustomModeOptions = ["Short Dots", "Classic Streaks", "Hyperdrive"],
                    DefaultCustomMode = 1,
                    CustomToggleALabel = "Center Warp Glow",
                    DefaultCustomToggleA = true
                },
                // 19. SynthwaveHorizon
                new()
                {
                    Capabilities = BaseAnim | LargeVisualizerCapabilities.BeatReactivity | LargeVisualizerCapabilities.MirrorSymmetry,
                    CustomToggleALabel = "Retro Striped Sun",
                    DefaultCustomToggleA = true,
                    CustomToggleBLabel = "Audio Mountains",
                    DefaultCustomToggleB = true
                },
                // 20. DnaHelix
                new()
                {
                    Capabilities = BaseAnim | LargeVisualizerCapabilities.BeatReactivity,
                    CustomModeLabel = "Helix Twist",
                    CustomModeOptions = ["Gentle", "Classic", "Tight"],
                    DefaultCustomMode = 1,
                    CustomToggleALabel = "Base-Pair Rungs",
                    DefaultCustomToggleA = true,
                    CustomToggleBLabel = "Nucleotide Orbs",
                    DefaultCustomToggleB = true
                },
                // 21. FireEmbers
                new()
                {
                    Capabilities = BaseAnim | LargeVisualizerCapabilities.BeatReactivity,
                    CustomModeLabel = "Flame Intensity",
                    CustomModeOptions = ["Calm", "Classic", "Inferno"],
                    DefaultCustomMode = 1,
                    CustomToggleALabel = "Rising Embers",
                    DefaultCustomToggleA = true,
                    CustomToggleBLabel = "Hearth Glow",
                    DefaultCustomToggleB = true
                },
                // 22. DigitalRain
                new()
                {
                    Capabilities = BaseAnim | LargeVisualizerCapabilities.MirrorSymmetry,
                    CustomModeLabel = "Trail Length",
                    CustomModeOptions = ["Short", "Classic", "Long"],
                    DefaultCustomMode = 1,
                    CustomToggleALabel = "Bright Leading Cell",
                    DefaultCustomToggleA = true,
                    CustomToggleBLabel = "Glyph Shimmer",
                    DefaultCustomToggleB = true
                },
                // 23. Oscilloscope
                new()
                {
                    Capabilities = LargeVisualizerCapabilities.OscilloscopeCrt
                },
                // 24. ThermalSpectrogram
                new()
                {
                    Capabilities = BaseAnim,
                    SpeedMenuLabel = "Scroll Speed",
                    CustomModeLabel = "Thermal Palette",
                    CustomModeOptions = ["Inferno", "Viridis", "Classic Thermal"],
                    DefaultCustomMode = 0,
                    CustomToggleALabel = "Frequency Grid",
                    DefaultCustomToggleA = true,
                    CustomToggleBLabel = "High Contrast Floor",
                    DefaultCustomToggleB = true
                },
                // 25. RtaMasteringAnalyzer
                new()
                {
                    Capabilities = BaseAnim | LargeVisualizerCapabilities.PeakHold,
                    CustomModeLabel = "Display Mode",
                    CustomModeOptions = ["Precision Bars", "Filled Curve", "Stereo L/R Overlay"],
                    DefaultCustomMode = 0,
                    CustomToggleALabel = "Calibration Grid",
                    DefaultCustomToggleA = true,
                    CustomToggleBLabel = "Pink Tilt (+3 dB/oct)",
                    DefaultCustomToggleB = true
                },
                // 26. AudioTerrain3D
                new()
                {
                    Capabilities = BaseAnim | LargeVisualizerCapabilities.BeatReactivity | LargeVisualizerCapabilities.MirrorSymmetry,
                    SpeedMenuLabel = "Fly Speed",
                    CustomModeLabel = "Terrain Biome",
                    CustomModeOptions = ["Alpine Synth", "Volcanic Magma", "Emerald Topo"],
                    DefaultCustomMode = 0,
                    CustomToggleALabel = "Contour Grid",
                    DefaultCustomToggleA = true,
                    CustomToggleBLabel = "Horizon Atmosphere",
                    DefaultCustomToggleB = true
                }
            ];
        }
    }

    /// <summary>
    /// JSON-serializable per-style configuration persisted inside AppSettings.
    /// </summary>
    internal sealed class LargeVisualizerStyleConfig
    {
        public int ColorTheme { get; set; } = (int)LargeVisualizerColorTheme.StyleNative;
        public int Sensitivity { get; set; } = (int)LargeVisualizerSensitivity.Normal;
        public int Speed { get; set; } = (int)LargeVisualizerSpeed.Normal;
        public int VuBallistics { get; set; } = (int)VuMeterBallistics.StudioStandard;
        public bool PeakHoldEnabled { get; set; } = true;
        public bool BeatReactivityEnabled { get; set; } = true;
        public bool MirrorSymmetryEnabled { get; set; } = false;
        public bool HighGlowEnabled { get; set; } = false;
        public int? CustomMode { get; set; }
        public int? CustomMode2 { get; set; }
        public int? CustomMode3 { get; set; }
        public bool? CustomToggleA { get; set; }
        public bool? CustomToggleB { get; set; }

        public LargeVisualizerOptions ToOptions(LargeVisualizerStyle style)
        {
            StyleSettingsMetadata meta = LargeVisualizerOptions.GetMetadata(style);
            int maxM1 = Math.Max(0, (meta.CustomModeOptions?.Length ?? 3) - 1);
            int maxM2 = Math.Max(0, (meta.CustomMode2Options?.Length ?? 2) - 1);
            int maxM3 = Math.Max(0, (meta.CustomMode3Options?.Length ?? 4) - 1);
            return new LargeVisualizerOptions
            {
                ColorTheme = (LargeVisualizerColorTheme)Math.Clamp(ColorTheme, 0, LargeVisualizerOptions.ColorThemeNames.Length - 1),
                Sensitivity = (LargeVisualizerSensitivity)Math.Clamp(Sensitivity, 0, LargeVisualizerOptions.SensitivityNames.Length - 1),
                Speed = (LargeVisualizerSpeed)Math.Clamp(Speed, 0, LargeVisualizerOptions.SpeedNames.Length - 1),
                VuBallistics = (VuMeterBallistics)Math.Clamp(VuBallistics, 0, LargeVisualizerOptions.VuBallisticsNames.Length - 1),
                PeakHoldEnabled = PeakHoldEnabled,
                BeatReactivityEnabled = BeatReactivityEnabled,
                MirrorSymmetryEnabled = MirrorSymmetryEnabled,
                HighGlowEnabled = HighGlowEnabled,
                CustomMode = Math.Clamp(CustomMode ?? meta.DefaultCustomMode, 0, maxM1),
                CustomMode2 = Math.Clamp(CustomMode2 ?? meta.DefaultCustomMode2, 0, maxM2),
                CustomMode3 = Math.Clamp(CustomMode3 ?? meta.DefaultCustomMode3, 0, maxM3),
                CustomToggleA = CustomToggleA ?? meta.DefaultCustomToggleA,
                CustomToggleB = CustomToggleB ?? meta.DefaultCustomToggleB
            };
        }

        public static LargeVisualizerStyleConfig FromOptions(LargeVisualizerOptions options) => new()
        {
            ColorTheme = (int)options.ColorTheme,
            Sensitivity = (int)options.Sensitivity,
            Speed = (int)options.Speed,
            VuBallistics = (int)options.VuBallistics,
            PeakHoldEnabled = options.PeakHoldEnabled,
            BeatReactivityEnabled = options.BeatReactivityEnabled,
            MirrorSymmetryEnabled = options.MirrorSymmetryEnabled,
            HighGlowEnabled = options.HighGlowEnabled,
            CustomMode = options.CustomMode,
            CustomMode2 = options.CustomMode2,
            CustomMode3 = options.CustomMode3,
            CustomToggleA = options.CustomToggleA,
            CustomToggleB = options.CustomToggleB
        };
    }
}
