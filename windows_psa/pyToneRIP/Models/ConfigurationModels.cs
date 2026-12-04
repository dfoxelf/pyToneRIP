using System.Collections.Generic;
using System.Runtime.Serialization;

namespace pyToneRIP.Models
{
    [DataContract]
    public sealed class PyToneRipConfiguration
    {
        [DataMember(Name = "schema", Order = 1)] public string Schema { get; set; } = "pytone-rip.configuration";
        [DataMember(Name = "version", Order = 2)] public int Version { get; set; } = 1;
        [DataMember(Name = "printer", Order = 3)] public PrinterSelection Printer { get; set; }
        [DataMember(Name = "profiles", Order = 4)] public ProfileSelection Profiles { get; set; }
        [DataMember(Name = "adjustments", Order = 5)] public AdjustmentSelection Adjustments { get; set; }
        [DataMember(Name = "channels", Order = 6)] public ChannelSelection Channels { get; set; }
        [DataMember(Name = "layout", Order = 7)] public LayoutSelection Layout { get; set; }
        [DataMember(Name = "connection", Order = 8, EmitDefaultValue = false)] public ConnectionSelection Connection { get; set; }
        [DataMember(Name = "calibration", Order = 9, EmitDefaultValue = false)] public CalibrationSelection Calibration { get; set; }
        // Online emits validated passes as they are produced. Strict offline
        // retains the complete native validation gate before any TCP connect.
        [DataMember(Name = "delivery_mode", Order = 10, EmitDefaultValue = false)]
        public string DeliveryMode { get; set; } = "online";
        // UI preferences only; excluded from the RIP job configuration.
        [DataMember(Name = "preview", Order = 11, EmitDefaultValue = false)]
        public PreviewSelection Preview { get; set; }
    }

    [DataContract]
    public sealed class PreviewSelection
    {
        [DataMember(Name = "enabled", Order = 1)] public bool Enabled { get; set; }
        [DataMember(Name = "icc_path", Order = 2, EmitDefaultValue = false)] public string IccPath { get; set; }
        [DataMember(Name = "paper_with_oba", Order = 3)] public bool PaperWithOba { get; set; }
        [DataMember(Name = "illuminant_step", Order = 4)] public int IlluminantStep { get; set; }
        [DataMember(Name = "condition_fingerprint", Order = 5, EmitDefaultValue = false)] public string ConditionFingerprint { get; set; }
        [DataMember(Name = "icc_sha256", Order = 6, EmitDefaultValue = false)] public string IccSha256 { get; set; }
    }

    [DataContract]
    public sealed class PrinterSelection
    {
        [DataMember(Name = "model", Order = 1)] public string Model { get; set; }
        [DataMember(Name = "mode", Order = 2)] public string Mode { get; set; }
        [DataMember(Name = "media", Order = 3)] public string Media { get; set; }
        [DataMember(Name = "page", Order = 4)] public string Page { get; set; }
        [DataMember(Name = "input_source", Order = 5)] public string InputSource { get; set; }
        [DataMember(Name = "direction", Order = 6)] public string Direction { get; set; }
        [DataMember(Name = "allow_unsupported_ppd_combinations", Order = 7)]
        public bool AllowUnsupportedPpdCombinations { get; set; }
        [DataMember(Name = "device_settings", Order = 8, EmitDefaultValue = false)]
        public Dictionary<string, string> DeviceSettings { get; set; }
        [DataMember(Name = "ink_configuration", Order = 9, EmitDefaultValue = false)]
        public string InkConfiguration { get; set; }
        // Persist the Windows raster choice per queue. PrintSupport sessions
        // provide it directly, while Manager Preferences must restore it from
        // this queue-owned configuration.
        [DataMember(Name = "raster_resolution_x", Order = 10, EmitDefaultValue = false)]
        public int? RasterResolutionX { get; set; }
        [DataMember(Name = "raster_resolution_y", Order = 11, EmitDefaultValue = false)]
        public int? RasterResolutionY { get; set; }
    }

    [DataContract]
    public sealed class ProfileSelection
    {
        [DataMember(Name = "curves", Order = 1)] public List<string> Curves { get; set; }
        [DataMember(Name = "blend", Order = 2)] public List<int> Blend { get; set; }
        [DataMember(Name = "split_tone", Order = 3)] public bool SplitTone { get; set; }
        [DataMember(Name = "highlights", Order = 4)] public List<int> Highlights { get; set; }
        [DataMember(Name = "midtones", Order = 5)] public List<int> Midtones { get; set; }
        [DataMember(Name = "shadows", Order = 6)] public List<int> Shadows { get; set; }
    }

    [DataContract]
    public sealed class AdjustmentSelection
    {
        [DataMember(Name = "gamma", Order = 1)] public int Gamma { get; set; }
        [DataMember(Name = "ink_limit", Order = 2)] public int InkLimit { get; set; }
        private string dither;
        // Retired picker variants migrate to the restored classical screen.
        // They are not retained as executable algorithm IDs.
        [DataMember(Name = "dither", Order = 3)] public string Dither
        {
            get => dither;
            set => dither = value != null && value != "AM Rosette / CV&C (2020)" && value.StartsWith("AM Rosette / ", System.StringComparison.Ordinal) ? "AM Rosette" : value;
        }
        [DataMember(Name = "processing_bits", Order = 4)] public int ProcessingBits { get; set; } = 8;

        [DataMember(Name = "rosette_lpi", Order = 5)] public double RosetteLpi { get; set; } = 150;
        [DataMember(Name = "rosette_angle", Order = 6)] public double RosetteAngle { get; set; } = 45;
        [DataMember(Name = "rosette_design", Order = 7, EmitDefaultValue = false)] public ScreeningSelection RosetteDesign { get; set; }

        [DataMember(Name = "screen_preset_id", Order = 8, EmitDefaultValue = false)] public string ScreenPresetId { get; set; }

        [OnDeserializing]
        private void InitializePrecision(StreamingContext context)
        {
            // DataContract deserialization does not run field initializers.
            ProcessingBits = 8;
            RosetteLpi = 150;
            RosetteAngle = 45;
        }
    }

    [DataContract]
    public sealed class ScreeningChannelSelection
    {
        [DataMember(Name = "ink", Order = 1)] public string Ink { get; set; }
        [DataMember(Name = "lpi", Order = 2, EmitDefaultValue = false)] public double? Lpi { get; set; }
        [DataMember(Name = "angle", Order = 3, EmitDefaultValue = false)] public double? Angle { get; set; }
        [DataMember(Name = "phase_u", Order = 4)] public double PhaseU { get; set; }
        [DataMember(Name = "phase_v", Order = 5)] public double PhaseV { get; set; }
        [DataMember(Name = "primary", Order = 6)] public bool Primary { get; set; }
    }
    [DataContract]
    public sealed class ScreeningSelection
    {
        [DataMember(Name = "angle_set", Order = 1)] public string AngleSet { get; set; } = "legacy";
        [DataMember(Name = "center", Order = 2)] public string Center { get; set; } = "auto";
        [DataMember(Name = "dot_shape", Order = 3)] public string DotShape { get; set; } = "auto";
        [DataMember(Name = "drop_mode", Order = 4)] public string DropMode { get; set; } = "variable";
        [DataMember(Name = "tone_levels", Order = 5)] public int ToneLevels { get; set; } = 4096;
        [DataMember(Name = "angle_accuracy", Order = 6)] public double AngleAccuracy { get; set; } = .1;
        [DataMember(Name = "frequency_accuracy", Order = 7)] public double FrequencyAccuracy { get; set; } = .5;
        [DataMember(Name = "frequency_deviation", Order = 8)] public double FrequencyDeviation { get; set; } = 7;
        [DataMember(Name = "minimum_dot_pixels", Order = 9)] public double MinimumDotPixels { get; set; }
        [DataMember(Name = "phase_steps", Order = 11)] public int PhaseSteps { get; set; } = 4;
        [DataMember(Name = "lattice_set", Order = 12)] public string LatticeSet { get; set; } = "design";
        [DataMember(Name = "lattice_basis", Order = 13)] public string LatticeBasis { get; set; } = "square";
        [DataMember(Name = "lattice_cutoff", Order = 14)] public double LatticeCutoff { get; set; } = 50;
        [DataMember(Name = "lattice_minimum_lpi", Order = 15)] public double LatticeMinimumLpi { get; set; }
        [DataMember(Name = "lattice_interscreen", Order = 16)] public double LatticeInterscreen { get; set; } = 1.5;
        [DataMember(Name = "lattice_intrascreen", Order = 17)] public double LatticeIntrascreen { get; set; } = 1.2;
        [DataMember(Name = "lattice_angle_deviation", Order = 18)] public double LatticeAngleDeviation { get; set; } = 10;
        [DataMember(Name = "lattice_require_regular", Order = 19)] public bool LatticeRequireRegular { get; set; }
        [DataMember(Name = "lattice_basis_11", Order = 20)] public int LatticeBasis11 { get; set; } = 1;
        [DataMember(Name = "lattice_basis_12", Order = 21)] public int LatticeBasis12 { get; set; }
        [DataMember(Name = "lattice_basis_21", Order = 22)] public int LatticeBasis21 { get; set; }
        [DataMember(Name = "lattice_basis_22", Order = 23)] public int LatticeBasis22 { get; set; } = 1;
        [DataMember(Name = "channels", Order = 10)] public List<ScreeningChannelSelection> Channels { get; set; } = new List<ScreeningChannelSelection>();
        [OnDeserializing]
        private void Initialize(StreamingContext context)
        {
            AngleSet = "legacy"; Center = "auto"; DotShape = "auto"; DropMode = "variable";
            ToneLevels = 4096; AngleAccuracy = .1; FrequencyAccuracy = .5; FrequencyDeviation = 7; PhaseSteps = 4;
            LatticeSet = "design"; LatticeBasis = "square"; LatticeCutoff = 50;
            LatticeBasis11 = 1; LatticeBasis22 = 1;
            LatticeInterscreen = 1.5; LatticeIntrascreen = 1.2; LatticeAngleDeviation = 10;
            Channels = new List<ScreeningChannelSelection>();
        }
    }
    [DataContract]
    public sealed class ChannelSelection
    {
        [DataMember(Name = "logical_inks", Order = 1)] public List<string> LogicalInks { get; set; }
        [DataMember(Name = "routing", Order = 2)] public Dictionary<string, string> Routing { get; set; }
    }

    [DataContract]
    public sealed class LayoutSelection
    {
        [DataMember(Name = "sizing", Order = 1)] public string Sizing { get; set; }
        [DataMember(Name = "width_mm", Order = 2)] public double? WidthMm { get; set; }
        [DataMember(Name = "height_mm", Order = 3)] public double? HeightMm { get; set; }
        [DataMember(Name = "scale_percent", Order = 4)] public double? ScalePercent { get; set; }
        [DataMember(Name = "orientation", Order = 5)] public string Orientation { get; set; }
        [DataMember(Name = "placement", Order = 6)] public string Placement { get; set; }
        [DataMember(Name = "x_mm", Order = 7)] public double? XMm { get; set; }
        [DataMember(Name = "y_mm", Order = 8)] public double? YMm { get; set; }
        [DataMember(Name = "resampling", Order = 9)] public string Resampling { get; set; }
        [DataMember(Name = "apply_rip_layout", Order = 10)] public bool ApplyRipLayout { get; set; }
    }

    [DataContract]
    public sealed class ConnectionSelection
    {
        [DataMember(Name = "kind", Order = 1)] public string Kind { get; set; } = "network";
        [DataMember(Name = "host", Order = 2, EmitDefaultValue = false)] public string Host { get; set; }
        [DataMember(Name = "port", Order = 3)] public int Port { get; set; } = 9100;
        [DataMember(Name = "usb_port", Order = 4, EmitDefaultValue = false)] public string UsbPort { get; set; }
        [DataMember(Name = "usb_device_id", Order = 5, EmitDefaultValue = false)] public string UsbDeviceId { get; set; }
        [DataMember(Name = "printer_queue", Order = 6, EmitDefaultValue = false)] public string PhysicalQueueName { get; set; }
        [DataMember(Name = "usb_transport_mode", Order = 7, EmitDefaultValue = false)] public string UsbTransportMode { get; set; } = "usbprint";
        [DataMember(Name = "printer_queue_driver", Order = 8, EmitDefaultValue = false)] public string PhysicalQueueDriver { get; set; }
    }

    [DataContract]
    public sealed class CalibrationSelection
    {
        [DataMember(Name = "enabled", Order = 1)] public bool Enabled { get; set; }
        [DataMember(Name = "mode", Order = 2)] public string Mode { get; set; } = "rgb_selectors";
        [DataMember(Name = "ink_limit", Order = 3)] public int InkLimit { get; set; } = 100;
    }

    public sealed class RouteEditorRow
    {
        public string LogicalInk { get; set; }
        public string PhysicalPath { get; set; }
    }
}
