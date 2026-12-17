namespace Soundflower.UI
{
    public enum OscilloscopePhosphorColor
    {
        P31Green = 0,
        P11Blue = 1,
        P3Amber = 2,
        P4White = 3,
        P28Cyan = 4
    }

    public enum OscilloscopePersistence
    {
        Short = 0,
        Medium = 1,
        Long = 2,
        ExtraLong = 3
    }

    internal struct OscilloscopeCrtOptions : IEquatable<OscilloscopeCrtOptions>
    {
        public static readonly string[] PhosphorDisplayNames =
        [
            "P31 Green (Classic)",
            "P11 Blue (Lab)",
            "P3 Amber (Vintage)",
            "P4 White (Monochrome)",
            "P28 Cyan (Radar)"
        ];

        public static readonly string[] PersistenceDisplayNames =
        [
            "Short (Fast)",
            "Medium (Classic)",
            "Long (Trailing)",
            "Extra Long (Radar)"
        ];

        public OscilloscopePhosphorColor PhosphorColor;
        public OscilloscopePersistence Persistence;
        public bool GlowEnabled;
        public bool BurnInEnabled;
        public bool ScanlinesEnabled;
        public bool PhosphorMaskEnabled;
        public bool GraticuleEnabled;

        public static OscilloscopeCrtOptions Default => new()
        {
            PhosphorColor = OscilloscopePhosphorColor.P31Green,
            Persistence = OscilloscopePersistence.Medium,
            GlowEnabled = true,
            BurnInEnabled = true,
            ScanlinesEnabled = true,
            PhosphorMaskEnabled = true,
            GraticuleEnabled = true
        };

        public bool Equals(OscilloscopeCrtOptions other) =>
            PhosphorColor == other.PhosphorColor &&
            Persistence == other.Persistence &&
            GlowEnabled == other.GlowEnabled &&
            BurnInEnabled == other.BurnInEnabled &&
            ScanlinesEnabled == other.ScanlinesEnabled &&
            PhosphorMaskEnabled == other.PhosphorMaskEnabled &&
            GraticuleEnabled == other.GraticuleEnabled;

        public override bool Equals(object? obj) => obj is OscilloscopeCrtOptions other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(
            PhosphorColor, Persistence, GlowEnabled, BurnInEnabled, ScanlinesEnabled,
            PhosphorMaskEnabled, GraticuleEnabled);

        public static bool operator ==(OscilloscopeCrtOptions left, OscilloscopeCrtOptions right) => left.Equals(right);
        public static bool operator !=(OscilloscopeCrtOptions left, OscilloscopeCrtOptions right) => !left.Equals(right);
    }
}
