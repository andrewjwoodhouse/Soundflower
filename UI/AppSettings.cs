using System.Text.Json;
using Soundflower.UI.Controls;

namespace Soundflower.UI
{
    internal sealed class AppSettings
    {
        private static readonly object SaveLock = new();
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true
        };

        public int? WindowX { get; set; }
        public int? WindowY { get; set; }
        public bool AlwaysOnTop { get; set; } = true;
        public bool SmoothVisualizer { get; set; } = false;
        public bool OutputVisualizerEnabled { get; set; } = true;
        public bool LargeVisualization { get; set; } = false;
        public bool GpuAcceleration { get; set; } = true;
        public bool StartAutomatically { get; set; } = false;
        public int EqualizerModeIndex { get; set; } = 0;
        public string? EqualizerModeName { get; set; }
        public int LargeVisualizerStyleIndex { get; set; } = 0;
        public string? LargeVisualizerStyleName { get; set; }
        public string? FullScreenMonitorDeviceName { get; set; }
        public bool LargeVisualizerUndocked { get; set; } = false;
        public bool AmbientOverlayEnabled { get; set; } = false;
        public double AmbientOverlayOpacity { get; set; } = 0.80;
        public int? UndockedX { get; set; }
        public int? UndockedY { get; set; }
        public int? UndockedWidth { get; set; }
        public int? UndockedHeight { get; set; }

        // Oscilloscope (X-Y) CRT simulation settings
        public int OscPhosphorColor { get; set; } = (int)OscilloscopePhosphorColor.P31Green;
        public int OscPersistence { get; set; } = (int)OscilloscopePersistence.Medium;
        public bool OscGlowEnabled { get; set; } = true;
        public bool OscBurnInEnabled { get; set; } = true;
        public bool OscScanlinesEnabled { get; set; } = true;
        public bool OscPhosphorMaskEnabled { get; set; } = true;
        public bool OscGraticuleEnabled { get; set; } = true;

        public OscilloscopeCrtOptions ToOscilloscopeCrtOptions()
        {
            int colorIdx = Math.Clamp(OscPhosphorColor, 0, OscilloscopeCrtOptions.PhosphorDisplayNames.Length - 1);
            int persIdx = Math.Clamp(OscPersistence, 0, OscilloscopeCrtOptions.PersistenceDisplayNames.Length - 1);
            return new OscilloscopeCrtOptions
            {
                PhosphorColor = (OscilloscopePhosphorColor)colorIdx,
                Persistence = (OscilloscopePersistence)persIdx,
                GlowEnabled = OscGlowEnabled,
                BurnInEnabled = OscBurnInEnabled,
                ScanlinesEnabled = OscScanlinesEnabled,
                PhosphorMaskEnabled = OscPhosphorMaskEnabled,
                GraticuleEnabled = OscGraticuleEnabled
            };
        }

        public void ApplyOscilloscopeCrtOptions(OscilloscopeCrtOptions options)
        {
            OscPhosphorColor = (int)options.PhosphorColor;
            OscPersistence = (int)options.Persistence;
            OscGlowEnabled = options.GlowEnabled;
            OscBurnInEnabled = options.BurnInEnabled;
            OscScanlinesEnabled = options.ScanlinesEnabled;
            OscPhosphorMaskEnabled = options.PhosphorMaskEnabled;
            OscGraticuleEnabled = options.GraticuleEnabled;
        }

        // Per-style Output (compact) Visualizer settings
        public Dictionary<string, OutputVisualizerStyleConfig>? PerStyleOutputOptions { get; set; }

        public OutputVisualizerOptions GetOutputStyleOptions(OutputVisualizerStyle style)
        {
            if (PerStyleOutputOptions != null &&
                PerStyleOutputOptions.TryGetValue(style.ToString(), out OutputVisualizerStyleConfig? cfg) &&
                cfg != null)
            {
                return cfg.ToOptions(style);
            }

            return OutputVisualizerOptions.DefaultFor(style);
        }

        public void SetOutputStyleOptions(OutputVisualizerStyle style, OutputVisualizerOptions options)
        {
            string key = style.ToString();
            if (options == OutputVisualizerOptions.DefaultFor(style))
            {
                PerStyleOutputOptions?.Remove(key);
                return;
            }

            PerStyleOutputOptions ??= new Dictionary<string, OutputVisualizerStyleConfig>(StringComparer.OrdinalIgnoreCase);
            PerStyleOutputOptions[key] = OutputVisualizerStyleConfig.FromOptions(options);
        }

        public void ResetOutputStyleOptions(OutputVisualizerStyle style)
        {
            PerStyleOutputOptions?.Remove(style.ToString());
        }

        // Per-style Large Visualizer settings (each visualizer maintains its own independent settings)
        public Dictionary<string, LargeVisualizerStyleConfig>? PerStyleLargeOptions { get; set; }

        public LargeVisualizerOptions GetStyleOptions(LargeVisualizerStyle style)
        {
            if (PerStyleLargeOptions != null &&
                PerStyleLargeOptions.TryGetValue(style.ToString(), out LargeVisualizerStyleConfig? cfg) &&
                cfg != null)
            {
                return cfg.ToOptions(style);
            }

            return LargeVisualizerOptions.DefaultFor(style);
        }

        public void SetStyleOptions(LargeVisualizerStyle style, LargeVisualizerOptions options)
        {
            string key = style.ToString();
            if (options == LargeVisualizerOptions.DefaultFor(style))
            {
                PerStyleLargeOptions?.Remove(key);
                return;
            }

            PerStyleLargeOptions ??= new Dictionary<string, LargeVisualizerStyleConfig>(StringComparer.OrdinalIgnoreCase);
            PerStyleLargeOptions[key] = LargeVisualizerStyleConfig.FromOptions(options);
        }

        public void ResetStyleOptions(LargeVisualizerStyle style)
        {
            if (style == LargeVisualizerStyle.Oscilloscope)
            {
                ApplyOscilloscopeCrtOptions(OscilloscopeCrtOptions.Default);
            }
            else
            {
                PerStyleLargeOptions?.Remove(style.ToString());
            }
        }

        internal static string? OverrideSettingsPath { get; set; }

        public static string SettingsPath => OverrideSettingsPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Soundflower",
            "settings.json");

        private static string FallbackSettingsPath => Path.Combine(AppContext.BaseDirectory, "settings.json");

        public static AppSettings Load()
        {
            AppSettings? loaded = TryLoadFrom(SettingsPath);
            if (loaded != null) return loaded;

            if (OverrideSettingsPath == null)
            {
                loaded = TryLoadFrom(FallbackSettingsPath);
                if (loaded != null) return loaded;
            }

            return new AppSettings();
        }

        private static AppSettings? TryLoadFrom(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path);
                    return JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                }
            }
            catch
            {
                // Ignore corrupt or inaccessible settings file
            }

            return null;
        }

        public void Save()
        {
            if (!TrySaveTo(SettingsPath) && OverrideSettingsPath == null)
            {
                TrySaveTo(FallbackSettingsPath);
            }
        }

        private bool TrySaveTo(string path)
        {
            lock (SaveLock)
            {
                try
                {
                    string? dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    string json = JsonSerializer.Serialize(this, JsonOptions);
                    string tempPath = path + ".tmp";
                    File.WriteAllText(tempPath, json);
                    File.Move(tempPath, path, overwrite: true);
                    return true;
                }
                catch
                {
                    return false;
                }
            }
        }
    }
}
