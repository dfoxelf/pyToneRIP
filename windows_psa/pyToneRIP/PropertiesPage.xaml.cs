using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using pyToneRIP.Models;
using pyToneRIP.Services;
using pyToneRIP.Shared;
using Windows.Foundation;
using Windows.Graphics.Printing.PrintSupport;
using Windows.Graphics.Printing.PrintTicket;
using Windows.Storage.Pickers;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;
using Windows.UI.Xaml.Shapes;

namespace pyToneRIP
{
    internal sealed class PreviewJobSettings
    {
        public PrinterInstanceRecord Printer { get; set; }
        public string Configuration { get; set; }
        public Action<string> Applied { get; set; }
        public Action Canceled { get; set; }
        public Action<string, FrameworkElement, Control> ShowCurvePreview { get; set; }
    }

    public sealed partial class PropertiesPage : Page
    {
        private readonly PreviewJobSettings jobSettings;
        private readonly PrintSupportSettingsUISession session;
        private readonly Deferral activationDeferral;
        private CapabilityExport capabilities;
        private PyToneRipConfiguration originalConfiguration;
        private PrinterInstanceRecord instance;
        private string printerUri;
        private string printerName;
        private readonly Dictionary<string, string> routes = new Dictionary<string, string>();
        private readonly Dictionary<string, ComboBox> deviceSettingBoxes =
            new Dictionary<string, ComboBox>();
        private Slider[][] blendSliders;
        private TextBlock[][] blendValues;
        private bool updatingBlend;
        private bool updatingCurves;
        private bool curvePreviewOpen;
        private bool updatingLogicalInks;
        private bool updatingPrinterOptions;
        private bool restoringInputSource;
        private bool loaded;
        private bool connectionReady;
        private bool connectionRefreshRunning;
        private bool printerInformationRunning;
        private bool usbRefreshRunning;
        private bool windowsQueueRefreshRunning;
        private CancellationTokenSource networkSearch;
        private PrinterInstanceRegistry networkSearchRegistry;
        private bool networkPortTestRunning;
        private bool localizationStarted;
        private bool applyRunning;
        private bool previewProfilePicked, previewProfileRemoved;
        private IReadOnlyList<DeferredLocalization.Entry> deferredStrings;

        private sealed class LocalizedValue
        {
            internal LocalizedValue(string value) { Value = value; }
            internal string Value { get; }
            public override string ToString() => LocalizationService.Get("Choice." + Value);
        }

        public PropertiesPage() : this(null, null) { }

        internal PropertiesPage(PreviewJobSettings settings) : this(null, null)
        {
            jobSettings = settings ?? throw new ArgumentNullException(nameof(settings));
            instance = settings.Printer;
            printerUri = instance.PrinterUri; printerName = instance.QueueName;
            // A captured job cannot change its assigned physical device or
            // switch to RAW calibration after Windows composed the source.
            SettingsActions.Visibility = Visibility.Collapsed;
            ConnectionPivot.IsEnabled = false;
            CalibrationEnabledBox.IsEnabled = false;
            PreviewEnabledBox.IsEnabled = false;
        }

        public PropertiesPage(PrintSupportSettingsUISession session, Deferral deferral = null)
        {
            App.WriteStartupStage("PropertiesPage constructor entered");
            this.session = session;
            activationDeferral = deferral;
            try
            {
                App.WriteStartupStage("PropertiesPage.InitializeComponent begin");
                var capturedStrings = DeferredLocalization.BeginCapture();
                try
                {
                    InitializeComponent();
                }
                finally
                {
                    DeferredLocalization.EndCapture(capturedStrings);
                }
                deferredStrings = capturedStrings;
                App.WriteStartupStage("PropertiesPage.InitializeComponent complete");
                foreach (var button in new[] { RemoveCurve1, RemoveCurve2, RemoveCurve3 })
                    SetCurveButtonHint(button, "CurvePreview.Clear");
                foreach (var button in new[] { PreviewCurve1, PreviewCurve2, PreviewCurve3 })
                {
                    button.Content = LocalizationService.Get("CurvePreview.Title");
                    SetCurveButtonHint(button, "CurvePreview.Title");
                }
                TestConnectionButton.Content = LocalizationService.Get("Code.Test");
                MainPage.ConfigureNetworkSearchButton(SearchNetworkButton);
                NetworkHostLabel.Text = LocalizationService.Get("Auto/5C063BCAA06D/Header");
                NetworkPortLabel.Text = LocalizationService.Get("Auto/89BFB53203CE/Header");
                NetworkSearchResults.Header = LocalizationService.Get("Network.Device");
                NetworkSearchResults.PlaceholderText = LocalizationService.Get("Network.Choose");
                ToolTipService.SetToolTip(NetworkSearchResults, LocalizationService.Get("Network.DeviceHint"));
                ReadStatusButton.Content = LocalizationService.Get("Code.ReadPrinterStatus");
                ToolTipService.SetToolTip(PreviewEnabledBox, new ToolTip
                {
                    Content = new TextBlock { Text = LocalizationService.Get("Preview.EnabledHelp"), TextWrapping = TextWrapping.Wrap, MaxWidth = 420 },
                });
                ToolTipService.SetToolTip(PreviewObaRadio, new ToolTip
                {
                    Content = new TextBlock { Text = LocalizationService.Get("Preview.WithObaHelp"), TextWrapping = TextWrapping.Wrap, MaxWidth = 360 },
                });
                ToolTipService.SetToolTip(PreviewObaFreeRadio, new ToolTip
                {
                    Content = new TextBlock { Text = LocalizationService.Get("Preview.WithoutObaHelp"), TextWrapping = TextWrapping.Wrap, MaxWidth = 360 },
                });
                UpdatePreviewControls();
                InkTitleText.Text = LocalizationService.Get("Code.InkLevels");
                InkReadoutText.Text = LocalizationService.Get("Code.InkUnavailable");
                ConnectionStatusText.Text = LocalizationService.Get("Choice.Unknown");
                UsbRadio.Content = LocalizationService.Get("Usb.DirectPrint");
                UsbRecommendation.Text = LocalizationService.Get("Usb.DirectPrintRecommendation");
                ToolTipService.SetToolTip(UsbRadio, new ToolTip
                {
                    Content = new TextBlock { Text = LocalizationService.Get("Usb.DirectPrintHint"), TextWrapping = TextWrapping.Wrap, MaxWidth = 320 },
                });
                UsbDeviceBox.Header = LocalizationService.Get("Usb.Device");
                WindowsQueueRadio.Content = LocalizationService.Get("Queue.Title");
                WindowsQueueRecommendation.Text = LocalizationService.Get("Queue.Recommended");
                WindowsQueueBox.Header = LocalizationService.Get("Queue.Select");
#if USB_PHYSICAL_QUEUE_FALLBACK
                UsbPortBox.Header = LocalizationService.Get("Usb.PhysicalQueue");
#endif
                RefreshUsbButton.Content = LocalizationService.Get("Usb.Refresh");
                var previewPaperGroup = "PreviewPaperWhite-" + Guid.NewGuid().ToString("N");
                PreviewObaRadio.GroupName = PreviewObaFreeRadio.GroupName = previewPaperGroup;
                InitializeBlendControls();

                if (session != null)
                {
                    printerUri = session.SessionInfo?.Printer?.PrinterUri?.ToString();
                    printerName = session.SessionInfo?.Printer?.PrinterName;
                }
            }
            catch (Exception error)
            {
                App.WriteStartupException("PropertiesPage.InitializeComponent failed", error);
                throw;
            }
            Loaded += async (_, __) =>
            {
                if (!localizationStarted)
                {
                    localizationStarted = true;
                    _ = ApplyDeferredLocalizationAsync();
                }
                // Loaded precedes the first presented frame. Let Windows draw
                // the settings controls before touching the model catalog.
                await System.Threading.Tasks.Task.Delay(16);
                await LoadAsync();
            };
            Unloaded += (_, __) => ClearNetworkSearch();
            App.WriteStartupStage("PropertiesPage constructor complete");
        }

        private async System.Threading.Tasks.Task ApplyDeferredLocalizationAsync()
        {
            try
            {
                App.WriteStartupStage("PropertiesPage deferred localization begin");
                await DeferredLocalization.ApplyAsync(deferredStrings);
                App.WriteStartupStage("PropertiesPage deferred localization complete");
            }
            catch (Exception error)
            {
                App.WriteStartupException("PropertiesPage deferred localization failed", error);
            }
        }

        protected override void OnNavigatedTo(NavigationEventArgs args)
        {
            base.OnNavigatedTo(args);
            var navigation = args.Parameter as PrinterSettingsNavigation;
            instance = navigation?.Printer ?? args.Parameter as PrinterInstanceRecord;
            if (instance != null)
            {
                printerUri = instance.PrinterUri;
                printerName = instance.QueueName;
                if (navigation?.OpenConnection == true)
                    PreferencesPivot.SelectedItem = ConnectionPivot;
            }
        }

        private void InitializeBlendControls()
        {
            blendSliders = new[]
            {
                new[] { AllTone1, AllTone2, AllTone3 },
                new[] { Highlights1, Highlights2, Highlights3 },
                new[] { Midtones1, Midtones2, Midtones3 },
                new[] { Shadows1, Shadows2, Shadows3 },
            };
            blendValues = new[]
            {
                new[] { AllTone1Value, AllTone2Value, AllTone3Value },
                new[] { Highlights1Value, Highlights2Value, Highlights3Value },
                new[] { Midtones1Value, Midtones2Value, Midtones3Value },
                new[] { Shadows1Value, Shadows2Value, Shadows3Value },
            };
            for (var group = 0; group < blendSliders.Length; group++)
                SetBlendGroup(group, new[] { 100, 0, 0 });
        }

        private async System.Threading.Tasks.Task LoadAsync()
        {
            if (loaded) return;
            loaded = true;
            try
            {
                App.WriteStartupStage(Diagnostics.PrintSettingsContext.Describe(
                    session == null ? "ManagerSettingsUI" : "SettingsUI", printerName));
                if (session != null && instance == null)
                {
                    var registry = await PrinterInstanceStore.ReadAsync();
                    instance = registry.Instances.FirstOrDefault(item =>
                        (!string.IsNullOrWhiteSpace(printerUri) && string.Equals(
                            item.PrinterUri, printerUri, StringComparison.OrdinalIgnoreCase))
                        || (!string.IsNullOrWhiteSpace(printerName) && string.Equals(
                            item.QueueName, printerName, StringComparison.OrdinalIgnoreCase)));
                }
                if (instance == null)
                {
                    throw new InvalidOperationException(
                        "The managed printer queue is not registered in pyToneRIP Manager.");
                }
                capabilities = await CapabilityCatalog.LoadForModelAsync(
                    instance.ModelId, instance.ModelCapability);
                var assignedModel = capabilities.Printers.FirstOrDefault(
                    item => item.Id == instance.ModelId);
                if (assignedModel == null)
                    throw new InvalidOperationException(
                        "The printer model assigned to this slot is absent from the registry.");
                if (session != null)
                {
                    App.WriteStartupStage(
                        "Print settings session: launch=" + session.LaunchKind
                        + "; queue=" + (printerName ?? ""));
                }
                PrinterBox.ItemsSource = new[] { assignedModel };
                PrinterBox.IsEnabled = false;
                foreach (var item in capabilities.Dither.Where(item=>ScreenPreset.Algorithms.Contains(item.Id)))
                    item.DisplayName=ScreenEditorStrings.Algorithm(item.Id);
                DitherBox.ItemsSource = assignedModel.CompatibleDithers(capabilities.Dither);
                DirectionBox.ItemsSource = LocalizedValues(capabilities.Layout.Directions);
                SizingBox.ItemsSource = LocalizedValues(capabilities.Layout.SizingModes);
                OrientationBox.ItemsSource = LocalizedValues(capabilities.Layout.Orientations);
                PlacementBox.ItemsSource = LocalizedValues(capabilities.Layout.PlacementModes);
                ResamplingBox.ItemsSource = LocalizedValues(capabilities.Layout.Resampling);
                GammaSlider.Minimum = capabilities.Adjustments.Gamma.Minimum;
                GammaSlider.Maximum = capabilities.Adjustments.Gamma.Maximum;
                InkLimitSlider.Minimum = capabilities.Adjustments.InkLimit.Minimum;
                InkLimitSlider.Maximum = capabilities.Adjustments.InkLimit.Maximum;
                WorkflowPrintTicket ticketForUi = session?.SessionPrintTicket;
                await CaptureSessionPrintTicketAsync(ticketForUi);
                var rasterChoices = PrintTicketSynchronization.ResolutionChoices(
                    ticketForUi);
                if (assignedModel.Id == "SureColorP900RIP")
                    foreach (var choice in rasterChoices.Where(item => item.X == 720 && item.Y == 720))
                        choice.DetailLabel = LocalizationService.Get("Printer.FinestDetail");
                RasterResolutionBox.ItemsSource = rasterChoices;
                RasterResolutionBox.SelectedItem = rasterChoices.FirstOrDefault(item =>
                    item.X == 600 && item.Y == 600) ?? rasterChoices.FirstOrDefault();
                // The Manager page can apply a queue default without a PSA
                // session ticket. Raster choices match the assigned model PDC.
                RasterResolutionBox.IsEnabled = true;
                RasterResolutionBox.Opacity = 1;

                if (string.IsNullOrWhiteSpace(printerUri) && string.IsNullOrWhiteSpace(printerName))
                    throw new InvalidOperationException("Printer queue identity is unavailable.");
                QueueIdentityText.Text = (printerName ?? LocalizationService.Get("Code.PyToneRIPQueue"))
                    + "  •  " + (printerUri ?? LocalizationService.Get("Code.NameFallback"));

                var saved = jobSettings?.Configuration ?? await ConfigurationCodec.ReadStoredAsync(printerUri, printerName);
                if (!string.IsNullOrWhiteSpace(saved) && saved != "{}")
                    originalConfiguration = ConfigurationCodec.Deserialize(saved);

                SelectPrinter(originalConfiguration?.Printer?.Model ?? instance?.ModelId);
                SelectString(DirectionBox, originalConfiguration?.Printer?.Direction);
                SelectOption(DitherBox, assignedModel.CompatibleDitherSelection(
                    originalConfiguration?.Adjustments?.Dither));
                SelectString(SizingBox, originalConfiguration?.Layout?.Sizing);
                SelectString(OrientationBox, originalConfiguration?.Layout?.Orientation);
                SelectString(PlacementBox, originalConfiguration?.Layout?.Placement);
                SelectString(ResamplingBox, originalConfiguration?.Layout?.Resampling);
                Processing16BitBox.IsChecked = originalConfiguration?.Adjustments?.ProcessingBits == 16;
                LoadConfigurationValues(originalConfiguration);
                await LoadScreenPresetChoicesAsync();
                var connection = originalConfiguration?.Connection;
                var connectionKind = connection?.Kind ?? instance.ConnectionKind;
                if (connectionKind == "usb" && connection?.UsbTransportMode == "windows_queue")
                    connectionKind = "windows_queue";
                if (connectionKind == "windows_queue") WindowsQueueRadio.IsChecked = true;
                else if (connectionKind == "usb") UsbRadio.IsChecked = true;
                else NetworkRadio.IsChecked = true;
                HostBox.Text = connection?.Host ?? instance.Host ?? "";
                if (connectionKind == "usb") await RefreshUsbDevicesAsync();
                if (connectionKind == "windows_queue") await RefreshWindowsQueuesAsync();
                UpdateRipLayoutControls();
                ApplyStoredRasterResolution(originalConfiguration?.Printer);
                if (ticketForUi != null)
                    await LoadSessionPrintTicketSelectionAsync(ticketForUi);
                try { await UpdateLogicalInksFromCurveAsync(false); }
                catch (Exception curveError)
                {
                    // Keep Preferences editable when a previously selected
                    // profile was removed; Apply performs the strict check.
                    App.WriteStartupException("QUAD channel preview failed", curveError);
                }
                ApplyButton.IsEnabled = true;
                ValidationSummary.Text = session == null
                    ? LocalizationService.Get("Code.ConfigurationIsStoredForThisPrinterSlotWindowsQueueRenameIsManagedInWind")
                    : LocalizationService.Get("Code.PreferencesLoadedForThisQueueURIApplyUpdatesOnlyThisPrinter");
                connectionReady = true;
                if (PreferencesPivot.SelectedItem == ConnectionPivot)
                    _ = RefreshConnectionAsync();
            }
            catch (Exception error)
            {
                App.WriteStartupException("PropertiesPage.LoadAsync failed", error);
                ValidationSummary.Text = LocalizationService.Format("Code.CapabilityLoadFailed", error.Message);
            }
        }

        private static async System.Threading.Tasks.Task CaptureSessionPrintTicketAsync(
            WorkflowPrintTicket ticket)
        {
            if (ticket == null) return;
            try
            {
                // Preserve the original settings ticket before native feature
                // access or configuration overlay, including missing features.
                var xml = ticket.XmlNode.GetXml();
                var file = await Windows.Storage.ApplicationData.Current.LocalFolder.CreateFileAsync(
                    "pyToneRIP-session-printticket.xml", Windows.Storage.CreationCollisionOption.ReplaceExisting);
                await Windows.Storage.FileIO.WriteTextAsync(file, xml);
                App.WriteStartupStage("Original session PrintTicket XML captured");
            }
            catch (Exception error)
            {
                App.WriteStartupException("Could not capture original session PrintTicket", error);
            }
        }

        private async System.Threading.Tasks.Task LoadSessionPrintTicketSelectionAsync(
            WorkflowPrintTicket ticket)
        {
            var configuration = originalConfiguration ?? new PyToneRipConfiguration
            {
                Printer = new PrinterSelection
                {
                    Model = Required<PrinterCapability>(PrinterBox, "registered printer").Id,
                    Page = RequiredOption(PageBox, "page").Id,
                    Media = RequiredOption(MediaBox, "media").Id,
                    InputSource = RequiredOption(InputSourceBox, "input source").Id,
                    RasterResolutionX = Required<RasterResolutionChoice>(
                        RasterResolutionBox, "Windows raster resolution").X,
                    RasterResolutionY = Required<RasterResolutionChoice>(
                        RasterResolutionBox, "Windows raster resolution").Y,
                },
                Layout = new LayoutSelection
                {
                    Orientation = RequiredString(OrientationBox, "orientation"),
                },
            };
            var capabilitiesJson = await CapabilityCatalog.ReadGeneratedCapabilitiesJsonAsync();
            var projected = PrintTicketSynchronization.OverlayConfiguration(
                ticket, ConfigurationCodec.Serialize(configuration), capabilitiesJson);
            if (session.LaunchKind == SettingsLaunchKind.UserDefaultPrintTicket)
            {
                try
                {
                    var legacyDefaults = await QueueHelperClient.ReadLegacyUserDefaultsAsync(
                        printerName);
                    projected = PrintTicketSynchronization.OverlayLegacyUserDefaults(
                        projected, capabilitiesJson, legacyDefaults);
                    App.WriteStartupStage(
                        "Legacy per-user DEVMODE loaded: page="
                        + legacyDefaults.PageWidthMm.ToString("0.###", CultureInfo.InvariantCulture)
                        + "x" + legacyDefaults.PageHeightMm.ToString("0.###", CultureInfo.InvariantCulture)
                        + "mm; borderless=" + (legacyDefaults.Borderless?.ToString() ?? "unknown"));
                }
                catch (Exception error)
                {
                    App.WriteStartupException(
                        "Could not apply legacy per-user defaults; using the session PrintTicket",
                        error);
                }
            }
            originalConfiguration = ConfigurationCodec.Deserialize(projected);
            originalConfiguration.Schema = "pytone-rip.configuration";
            originalConfiguration.Version = 1;

            SelectOption(MediaBox, originalConfiguration.Printer.Media);
            SelectOption(PageBox, originalConfiguration.Printer.Page);
            SelectOption(InputSourceBox, originalConfiguration.Printer.InputSource);
            SelectString(OrientationBox, originalConfiguration.Layout.Orientation);
            ApplyStoredRasterResolution(originalConfiguration.Printer);
            App.WriteStartupStage(
                "Print settings ticket loaded: launch=" + session.LaunchKind
                + "; page=" + originalConfiguration.Printer.Page
                + "; media=" + originalConfiguration.Printer.Media
                + "; orientation=" + originalConfiguration.Layout.Orientation
                + "; sessionOrientation=" + PrintTicketSynchronization.Read(ticket).OrientationOptionName
                + "; resolution=" + originalConfiguration.Printer.RasterResolutionX
                + "x" + originalConfiguration.Printer.RasterResolutionY);
        }

        private void LoadConfigurationValues(PyToneRipConfiguration value)
        {
            PreviewEnabledBox.IsChecked = value?.Preview?.Enabled == true;
            PreviewIccBox.Text = value?.Preview?.IccPath ?? "";
            PreviewObaRadio.IsChecked = false;
            PreviewObaFreeRadio.IsChecked = false;
            (value?.Preview?.PaperWithOba == true ? PreviewObaRadio : PreviewObaFreeRadio).IsChecked = true;
            App.WriteStartupStage("Preview paper restored: jobDraft=" + (jobSettings != null)
                + "; storedOBA=" + (value?.Preview?.PaperWithOba == true)
                + "; selectedOBA=" + PreviewObaRadio.IsChecked + "; selectedOBAFree=" + PreviewObaFreeRadio.IsChecked);
            PreviewIlluminantSlider.Value = Math.Max(0, Math.Min(3, value?.Preview?.IlluminantStep ?? 0));
            PreviewIlluminantChanged(null, null);
            UpdatePreviewControls();
            if (value == null)
            {
                HostBox.Text = instance?.Host ?? "";
                PortBox.Text = PrinterInstanceStore.RawTcpPort.ToString(CultureInfo.InvariantCulture);
                var printer = PrinterBox.SelectedItem as PrinterCapability;
                var defaults = DefaultRoutes(printer);
                routes.Clear();
                foreach (var item in defaults)
                    routes[item.Key] = item.Value;
                LogicalInksBox.Text = string.Join(",", defaults.Keys);
                RebuildRoutes();
                SetSplitToneVisibility(false);
                UpdateCurveActivity();
                return;
            }
            Curve1Box.Text = value.Profiles?.Curves?.ElementAtOrDefault(0) ?? "";
            Curve2Box.Text = value.Profiles?.Curves?.ElementAtOrDefault(1) ?? "";
            Curve3Box.Text = value.Profiles?.Curves?.ElementAtOrDefault(2) ?? "";
            var active = ActiveCurveCount();
            if (active > 0)
            {
                SetBlendGroup(0, CyclicBlendWeights.Normalize(value.Profiles?.Blend, active));
                SetBlendGroup(1, CyclicBlendWeights.Normalize(value.Profiles?.Highlights, active));
                SetBlendGroup(2, CyclicBlendWeights.Normalize(value.Profiles?.Midtones, active));
                SetBlendGroup(3, CyclicBlendWeights.Normalize(value.Profiles?.Shadows, active));
                SplitToneSwitch.IsOn = value.Profiles?.SplitTone == true;
            }
            else
            {
                // Calibration intentionally has no .quad curves. Do not pass
                // zero to CyclicBlendWeights.Normalize: it is a 1–3 curve
                // control and previously aborted loading before IP/routing.
                SetBlendGroup(0, new[] { 100, 0, 0 });
                SetBlendGroup(1, new[] { 100, 0, 0 });
                SetBlendGroup(2, new[] { 100, 0, 0 });
                SetBlendGroup(3, new[] { 100, 0, 0 });
                SplitToneSwitch.IsOn = false;
            }

            UpdateRosetteControls();
            GammaSlider.Value = value.Adjustments?.Gamma ?? 0;
            InkLimitSlider.Value = value.Adjustments?.InkLimit ?? 0;
            CalibrationEnabledBox.IsChecked = value.Calibration?.Enabled == true;
            CalibrationInkLimitSlider.Value = value.Calibration?.InkLimit ?? 100;
            SelectCalibrationMode(value.Calibration?.Mode ?? "rgb_selectors");
            var configuredInks = (value.Channels?.LogicalInks
                ?? new List<string> { "K" })
                .Select(item => (item ?? "").Trim())
                .Where(item => item.Length > 0)
                .Distinct()
                .ToList();
            var configuredRoutes = value.Channels?.Routing == null
                ? new Dictionary<string, string>()
                : new Dictionary<string, string>(value.Channels.Routing);
            MigrateBlackRoutes(
                PrinterBox.SelectedItem as PrinterCapability,
                value.Printer?.InkConfiguration,
                configuredInks,
                configuredRoutes);
            LogicalInksBox.Text = string.Join(",", configuredInks);
            routes.Clear();
            foreach (var item in configuredRoutes) routes[item.Key] = item.Value;
            WidthBox.Text = Number(value.Layout?.WidthMm);
            HeightBox.Text = Number(value.Layout?.HeightMm);
            ScaleBox.Text = Number(value.Layout?.ScalePercent);
            XBox.Text = Number(value.Layout?.XMm);
            YBox.Text = Number(value.Layout?.YMm);
            ApplyRipLayoutBox.IsChecked = value.Layout?.ApplyRipLayout == true;
            var connection = value.Connection;
            HostBox.Text = connection?.Host ?? instance?.Host ?? "";
            PortBox.Text = PrinterInstanceStore.RawTcpPort.ToString(CultureInfo.InvariantCulture);
            AllowUnsupportedPpdCombinationsBox.IsChecked =
                value.Printer?.AllowUnsupportedPpdCombinations == true;
            RebuildRoutes();
            SetSplitToneVisibility(SplitToneSwitch.IsOn);
            UpdateCurveActivity();
            UpdateCalibrationControls();
        }

        private void SelectPrinter(string id)
        {
            PrinterBox.SelectedItem = capabilities.Printers.FirstOrDefault(item => item.Id == id)
                ?? capabilities.Printers.FirstOrDefault();
        }

        private void PrinterChanged(object sender, SelectionChangedEventArgs args)
        {
            ClearNetworkSearch();
            var printer = PrinterBox.SelectedItem as PrinterCapability;
            if (printer == null) return;
            restoringInputSource = true;
            try
            {
                MediaBox.ItemsSource = printer.Media;
                PageBox.ItemsSource = printer.Pages;
                InputSourceBox.ItemsSource = printer.InputSources;
                InputSourcePanel.Visibility = printer.InputSources.Count > 1
                    ? Visibility.Visible : Visibility.Collapsed;
                var savedMedia = originalConfiguration?.Printer?.Media;
                if (!string.IsNullOrWhiteSpace(savedMedia)
                    && printer.MediaAliases != null
                    && printer.MediaAliases.TryGetValue(savedMedia, out string canonicalMedia))
                    savedMedia = canonicalMedia;
                SelectOption(MediaBox, savedMedia);
                UpdateModeOptions(originalConfiguration?.Printer?.Mode);
                SelectOption(PageBox, originalConfiguration?.Printer?.Page);
                SelectOption(InputSourceBox, originalConfiguration?.Printer?.InputSource);
            }
            finally { restoringInputSource = false; }
            RebuildDeviceSettings(printer);
            RebuildInkConfigurations(printer);
            RebuildRoutes();
            RebuildMaintenance(printer);
        }

        private void RebuildInkConfigurations(PrinterCapability printer)
        {
            var configurations = printer?.InkConfigurations
                ?? new List<InkConfigurationCapability>();
            InkConfigurationPanel.Visibility = configurations.Count > 1
                ? Visibility.Visible
                : Visibility.Collapsed;
            InkConfigurationBox.ItemsSource = configurations;
            var selectedId = originalConfiguration?.Printer?.Model == printer?.Id
                ? originalConfiguration.Printer.InkConfiguration
                : null;
            if (string.IsNullOrWhiteSpace(selectedId))
                selectedId = printer?.DefaultInkConfiguration;
            InkConfigurationBox.SelectedItem = configurations.FirstOrDefault(item =>
                string.Equals(item.Id, selectedId, StringComparison.OrdinalIgnoreCase))
                ?? configurations.FirstOrDefault();
        }

        private string SelectedInkConfiguration() =>
            (InkConfigurationBox?.SelectedItem as InkConfigurationCapability)?.Id;

        private static Dictionary<string, string> DefaultRoutes(PrinterCapability printer)
        {
            var result = new Dictionary<string, string>();
            var paths = printer?.PhysicalPaths ?? new List<PhysicalPathCapability>();
            for (var index = 0; index < paths.Count; index++)
            {
                var path = paths[index];
                var alternativeInks = (path.ConfigurationRoles
                    ?? new List<PhysicalPathConfigurationRole>())
                    .Select(item => InkLabels.ShortName(item.Role))
                    .Where(item => !string.IsNullOrWhiteSpace(item))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (alternativeInks.Count > 1)
                {
                    // PK and MK are two physical states of the same P0 path.
                    // QUAD exposes that path as one logical curve channel K.
                    if (alternativeInks.Contains("PK", StringComparer.OrdinalIgnoreCase)
                        && alternativeInks.Contains("MK", StringComparer.OrdinalIgnoreCase))
                    {
                        result["K"] = path.Id;
                        continue;
                    }
                    foreach (var alternative in alternativeInks)
                        result[alternative.ToUpperInvariant()] = path.Id;
                    continue;
                }
                // The left side is a logical QTR curve; the combo box on the
                // right describes a physical cartridge/head path. They may
                // intentionally have different names (for example LK -> PBK).
                var logical = (path.DefaultLogicalInk
                    ?? path.ShortName
                    ?? InkLabels.ShortName(path.FactoryRole)
                    ?? "")
                    .Trim().ToUpperInvariant();
                // Shared PK/MK states were handled above. An independent MK
                // path (P900) has its own QUAD curve and must remain separate.
                if (logical == "PK" || logical == "PBK"
                    || logical == "BK" || logical == "PK/MK" || logical == "MK/PK")
                    logical = "K";
                // Logical QUAD names differ from vivid cartridge labels.
                if (logical == "VM") logical = "M";
                if (logical == "VLM") logical = "LM";
                if (logical == "O") logical = "OR";
                if (logical == "G") logical = "GR";
                logical = new string(logical.Where(char.IsLetterOrDigit).ToArray());
                if (string.IsNullOrWhiteSpace(logical)) logical = "INK" + (index + 1);
                // Repeated K labels do not invent K2. An explicitly named
                // independent MK curve is retained above.
                if (logical == "K" && result.ContainsKey("K")) continue;
                var unique = logical;
                var suffix = 2;
                while (result.ContainsKey(unique)) unique = logical + suffix++;
                result[unique] = path.Id;
            }
            return result;
        }

        private static void MigrateBlackRoutes(
            PrinterCapability printer,
            string inkConfiguration,
            List<string> logicalInks,
            Dictionary<string, string> routing)
        {
            if (printer == null || logicalInks == null || routing == null) return;
            var blackPaths = new HashSet<string>((printer.PhysicalPaths
                ?? new List<PhysicalPathCapability>())
                .Where(item => new[] { "K", "PK", "MK", "PBK", "BK", "PK/MK" }
                    .Contains((item.ShortName ?? "").ToUpperInvariant())
                    || new[] { "K", "BLACK", "PHOTO_BLACK", "MATTE_BLACK", "PHOTOBLACK", "MATTEBLACK" }
                    .Contains((item.FactoryRole ?? "").ToUpperInvariant()))
                .Select(item => item.Id));
            // Separate black banks can carry independent K and MK curves.
            if (blackPaths.Count > 1) return;
            var aliasIndexes = logicalInks
                .Select((item, index) => new { Ink = item, Index = index })
                .Where(item => new[] { "PK", "MK", "PBK", "BK" }.Contains(item.Ink)
                    && routing.TryGetValue(item.Ink, out string aliasPath) && blackPaths.Contains(aliasPath))
                .ToList();
            if (aliasIndexes.Count == 0) return;

            string path = null;
            if (!routing.TryGetValue("K", out path))
            {
                var active = (printer.InkConfigurations
                    ?? new List<InkConfigurationCapability>())
                    .FirstOrDefault(item => string.Equals(
                        item.Id, inkConfiguration, StringComparison.OrdinalIgnoreCase))
                    ?.ActiveLogicalInk;
                if (string.IsNullOrWhiteSpace(active)
                    || !routing.TryGetValue(active.ToUpperInvariant(), out path))
                    path = aliasIndexes
                        .Select(item => routing.TryGetValue(item.Ink, out string candidate)
                            ? candidate : null)
                        .FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate));
            }

            var insertionIndex = aliasIndexes.Min(item => item.Index);
            logicalInks.RemoveAll(item => aliasIndexes.Any(alias => alias.Ink == item));
            if (!logicalInks.Contains("K"))
                logicalInks.Insert(Math.Min(insertionIndex, logicalInks.Count), "K");
            foreach (var alias in aliasIndexes) routing.Remove(alias.Ink);
            if (!string.IsNullOrWhiteSpace(path)) routing["K"] = path;
        }

        private void InkConfigurationChanged(object sender, SelectionChangedEventArgs args)
        {
            RebuildRoutes();
        }

        private void RebuildDeviceSettings(PrinterCapability printer)
        {
            deviceSettingBoxes.Clear();
            DeviceSettingsFields.Children.Clear();
            DeviceSettingsFields.RowDefinitions.Clear();
            DeviceSettingsFields.ColumnDefinitions.Clear();
            DeviceSettingsFields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            DeviceSettingsFields.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var settings = printer?.DeviceSettings ?? new List<DeviceSettingCapability>();
            DeviceSettingsPanel.Visibility = settings.Count == 0
                ? Visibility.Collapsed
                : Visibility.Visible;
            for (var index = 0; index < settings.Count; index++)
            {
                var setting = settings[index];
                foreach (var choice in setting.Choices ?? new List<DeviceSettingChoice>())
                    choice.LocalizedDisplayName = LocalizationService.DeviceSettingChoiceName(setting, choice);
                var row = index / 2;
                var column = index % 2;
                if (DeviceSettingsFields.RowDefinitions.Count <= row)
                    DeviceSettingsFields.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var field = new StackPanel
                {
                    Margin = new Thickness(column == 0 ? 0 : 16, 0, 12, 8),
                };
                field.Children.Add(new TextBlock
                {
                    Text = LocalizationService.DeviceSettingName(setting),
                    Margin = new Thickness(0, 5, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                var editor = new ComboBox
                {
                    ItemsSource = setting.Choices ?? new List<DeviceSettingChoice>(),
                };
                var savedChoice = setting.DefaultChoice;
                if (originalConfiguration?.Printer?.Model == printer.Id
                    && originalConfiguration.Printer.DeviceSettings != null
                    && originalConfiguration.Printer.DeviceSettings.TryGetValue(
                        setting.Id, out string configuredChoice))
                    savedChoice = configuredChoice;
                editor.SelectedItem = (setting.Choices ?? new List<DeviceSettingChoice>())
                    .FirstOrDefault(item => string.Equals(
                        item.Id, savedChoice, StringComparison.OrdinalIgnoreCase))
                    ?? setting.Choices?.FirstOrDefault();
                field.Children.Add(editor);
                Grid.SetRow(field, row);
                Grid.SetColumn(field, column);
                DeviceSettingsFields.Children.Add(field);
                deviceSettingBoxes[setting.Id] = editor;
            }
        }

        private Dictionary<string, string> SelectedDeviceSettings()
        {
            var result = new Dictionary<string, string>();
            foreach (var item in deviceSettingBoxes)
            {
                var selected = item.Value.SelectedItem as DeviceSettingChoice;
                if (selected == null)
                    throw new InvalidOperationException(
                        "Select a value for printer setting " + item.Key + ".");
                result[item.Key] = selected.Id;
            }
            return result;
        }

        private void RebuildMaintenance(PrinterCapability printer)
        {
            var actions = printer?.MaintenanceActions ?? new List<MaintenanceActionCapability>();
            MaintenancePivot.Visibility = actions.Count == 0
                ? Visibility.Collapsed
                : Visibility.Visible;
            SetMaintenanceActionVisibility(
                HeadCleanButton, HeadCleanDescription, actions, "head_clean");
            SetMaintenanceActionVisibility(
                NozzleCheckButton, NozzleCheckDescription, actions, "nozzle_check");
            SetMaintenanceActionVisibility(
                RipTestPageButton, RipTestPageDescription, actions, "test_page");
            MaintenanceResult.Text = "";
        }

        private static void SetMaintenanceActionVisibility(
            Button button,
            TextBlock description,
            IEnumerable<MaintenanceActionCapability> actions,
            string id)
        {
            var action = actions.FirstOrDefault(item => string.Equals(
                item.Id, id, StringComparison.OrdinalIgnoreCase));
            var visibility = action == null ? Visibility.Collapsed : Visibility.Visible;
            button.Visibility = visibility;
            description.Visibility = visibility;
            if (action == null) return;
            button.Content = LocalizationService.Get("Maintenance." + action.Id + ".Title");
            description.Text = LocalizationService.Get("Maintenance." + action.Id + ".Description");
        }

        private async void RunMaintenance(object sender, RoutedEventArgs args)
        {
            if (printerInformationRunning || connectionRefreshRunning || MaintenanceProgress.IsActive)
            {
                MaintenanceResult.Text = LocalizationService.Get("PrinterInfo.Busy");
                return;
            }
            var button = sender as Button;
            var actionId = button?.Tag as string;
            var printer = PrinterBox?.SelectedItem as PrinterCapability;
            var action = printer?.MaintenanceActions?.FirstOrDefault(item => string.Equals(
                item.Id, actionId, StringComparison.OrdinalIgnoreCase));
            if (action == null)
            {
                MaintenanceResult.Text = LocalizationService.Get("Code.ThisMaintenanceActionIsNotSupportedByTheSelectedPrinter");
                return;
            }
            try
            {
                SetMaintenanceBusy(true);
                string host;
                if (!TryMaintenanceTarget(out host))
                {
                    MaintenanceResult.Text = LocalizationService.Get(WindowsQueueRadio.IsChecked == true
                        ? "Queue.Select" : UsbRadio.IsChecked == true ? "Usb.SelectMatchingDevice" : "Maintenance.InvalidAddress");
                    return;
                }
                if (!await VerifyMaintenanceReadyAsync(host))
                    return;
                if (action.ConsumesInk || action.Id == "test_page")
                {
                    var confirmation = new ContentDialog
                    {
                        Title = LocalizationService.Get("Maintenance." + action.Id + ".Title"),
                        Content = LocalizationService.Get(action.ConsumesInk
                            ? "Code.CleaningConsumesInkStartOneStandardCleaningCycleNow" : "Maintenance.test_page.Description"),
                        PrimaryButtonText = LocalizationService.Get(action.ConsumesInk ? "Code.Clean" : "Code.Continue"),
                        CloseButtonText = LocalizationService.Get("Code.Cancel"),
                        DefaultButton = ContentDialogButton.Close,
                    };
                    if (await confirmation.ShowAsync() != ContentDialogResult.Primary)
                    {
                        MaintenanceResult.Text = string.Empty;
                        return;
                    }
                    if (!await VerifyMaintenanceReadyAsync(host))
                        return;
                }
                var request = BuildMaintenanceRequest(action.Id);
                var localizedAction = LocalizationService.Get("Maintenance." + action.Id + ".Title");
                MaintenanceResult.Text = LocalizationService.Format("Code.Sending", localizedAction);
                var transport = await QueueHelperClient.RunMaintenanceAsync(request);
                MaintenanceResult.Text = transport == "windows_queue"
                    ? localizedAction + " — " + LocalizationService.Get("Choice.Queued")
                    : action.RequiresPaper
                    ? LocalizationService.Format("Code.WasSentCheckTheLoadedPaperAndPrinterPanel", localizedAction)
                    : LocalizationService.Format("Code.WasSentToThePrinter", localizedAction);
            }
            catch (Exception error)
            {
                MaintenanceResult.Text = LocalizationService.Format("Code.MaintenanceFailed", error.Message);
            }
            finally
            {
                SetMaintenanceBusy(false);
            }
        }

        private async System.Threading.Tasks.Task<bool> VerifyMaintenanceReadyAsync(
            string host)
        {
            MaintenanceResult.Text = LocalizationService.Get("Choice.Checking") + "…";
            PrinterNetworkState state;
            try
            {
                state = await ReadMaintenanceStateAsync(host);
            }
            catch (Exception error)
            {
                ManagerLogger.WriteException("Checking printer before maintenance", error);
                state = PrinterNetworkState.Unknown;
            }
            string currentHost;
            if (!TryMaintenanceTarget(out currentHost) ||
                !string.Equals(currentHost, host, StringComparison.OrdinalIgnoreCase))
                state = PrinterNetworkState.Unknown;
            SetConnectionTestResult(state);
            if (state == PrinterNetworkState.Online)
                return true;
            MaintenanceResult.Text = LocalizationService.Format(
                "Maintenance.NotOnline", LocalizationService.Get("Choice." + state));
            ManagerLogger.Write("Maintenance not started for " + host
                + ": printer state is " + state + ".");
            return false;
        }

        private async System.Threading.Tasks.Task<PrinterNetworkState>
            ReadMaintenanceStateAsync(string host)
        {
            if (WindowsQueueRadio.IsChecked == true)
            {
                var selected = WindowsQueueBox.SelectedItem as WindowsQueueDescriptor;
                var queues = await QueueHelperClient.ListAsync();
                var queue = queues.FirstOrDefault(item => item.MatchesDestination(host, selected?.DriverName));
                const uint blocked = 0x0001 | 0x0002 | 0x100000;
                if (queue == null || queue.IsOffline || (queue.Status & blocked) != 0)
                    return PrinterNetworkState.Offline;
                var active = await JobProgressReader.ReadActiveJobActivitiesAsync();
                if (queue.IsPrinting || active.Any(activity =>
                    string.Equals(activity.QueueName, printerName, StringComparison.OrdinalIgnoreCase)))
                    return PrinterNetworkState.Printing;
                return PrinterNetworkState.Online;
            }
            if (UsbRadio.IsChecked == true)
            {
                var usbActivities = await JobProgressReader.ReadActiveJobActivitiesAsync();
                if (usbActivities.Any(activity => string.Equals(activity.QueueName, printerName,
                    StringComparison.OrdinalIgnoreCase)))
                    return PrinterNetworkState.Printing;
                var devices = await QueueHelperClient.DiscoverUsbPrintersAsync();
                return devices.Any(device => string.Equals(device.DeviceInstanceId, host,
                    StringComparison.OrdinalIgnoreCase)) ? PrinterNetworkState.Online : PrinterNetworkState.Offline;
            }
            var transmissions = await JobProgressReader.ReadActiveTransmissionsAsync();
            if (transmissions.Contains(host, StringComparer.OrdinalIgnoreCase))
                return PrinterNetworkState.Printing;

            var activities = await JobProgressReader.ReadActiveJobActivitiesAsync();
            var busy = activities.Where(activity =>
                (!string.IsNullOrWhiteSpace(activity.Host)
                    ? string.Equals(activity.Host, host,
                        StringComparison.OrdinalIgnoreCase)
                        && activity.Port == PrinterInstanceStore.RawTcpPort
                    : string.Equals(activity.QueueName, printerName,
                        StringComparison.OrdinalIgnoreCase))).ToList();
            if (busy.Any(activity => activity.State == "Processing"))
                return PrinterNetworkState.Processing;
            if (busy.Any(activity => activity.State == "Queued"))
                return PrinterNetworkState.Queued;
            if (busy.Any(activity => activity.State == "Preparing"))
                return PrinterNetworkState.Preparing;

            var state = await PrinterConnectivityService.TestAsync(
                host, PrinterInstanceStore.RawTcpPort);
            if (state != PrinterNetworkState.Online)
                return state;
            // ENPC confirms reachability but does not report whether another
            // application is currently printing. Use SNMP when available.
            if (await PrinterSnmpService.ReadStatusAsync(host)
                == PrinterNetworkState.Printing)
                return PrinterNetworkState.Printing;
            // Maintenance uses RAW TCP, so an ENPC/SNMP reply alone is not
            // sufficient to start an operation when port 9100 is closed.
            return await PrinterConnectivityService.TestRawTcpPortAsync(
                host, PrinterInstanceStore.RawTcpPort);
        }

        private bool TryMaintenanceTarget(out string target)
        {
            if (WindowsQueueRadio.IsChecked == true)
            {
                var queue = WindowsQueueBox.SelectedItem as WindowsQueueDescriptor;
                target = queue?.Name;
                return !windowsQueueRefreshRunning && queue?.IsEpsonRawDestination == true
                    && queue.MatchesModel(PrinterBox.SelectedItem as PrinterCapability);
            }
            if (UsbRadio.IsChecked == true)
            {
                target = (UsbDeviceBox.SelectedItem as UsbPrinterDescriptor)?.DeviceInstanceId;
                return !string.IsNullOrWhiteSpace(target) && target.StartsWith("USBPRINT\\", StringComparison.OrdinalIgnoreCase);
            }
            target = null;
            return NetworkRadio.IsChecked == true && PrinterInstanceStore.TryNormalizeIpv4(HostBox.Text, out target);
        }

        private MaintenanceRuntimeRequest BuildMaintenanceRequest(string action)
        {
            var printer = Required<PrinterCapability>(PrinterBox, "registered printer");
            string host;
            if (!TryMaintenanceTarget(out host))
                throw new InvalidOperationException(
                    "Select a valid physical printer connection for maintenance.");
            var queue = WindowsQueueRadio.IsChecked == true
                ? WindowsQueueBox.SelectedItem as WindowsQueueDescriptor : null;
            var request = new MaintenanceRuntimeRequest
            {
                Action = action,
                Model = printer.Id,
                ConnectionKind = queue != null ? "windows_queue" : UsbRadio.IsChecked == true ? "usb" : "network",
                UsbDeviceId = UsbRadio.IsChecked == true ? host : null,
                Host = NetworkRadio.IsChecked == true ? host : null,
                Port = NetworkRadio.IsChecked == true ? PrinterInstanceStore.RawTcpPort : 0,
                PhysicalQueueName = queue?.Name,
                PhysicalQueueDriver = queue?.DriverName,
            };
            if (!string.Equals(action, "test_page", StringComparison.OrdinalIgnoreCase))
                return request;

            var inks = LogicalInks();
            if (inks.Count == 0)
                throw new InvalidOperationException(
                    "The pyToneRIP test page requires at least one logical ink.");
            var mapping = new Dictionary<string, string>();
            foreach (var ink in inks)
            {
                if (!routes.TryGetValue(ink, out string path))
                    throw new InvalidOperationException(
                        "Select a PhysicalPath for logical ink " + ink + ".");
                mapping[ink] = path;
            }
            var media = RequiredOption(MediaBox, "media");
            var displayedMode = RequiredOption(ModeBox, "mode");
            var resolvedMode = ResolveModeForMedia(printer, media, displayedMode)
                ?? displayedMode;
            request.Mode = resolvedMode.Id;
            request.Media = media.Id;
            request.Page = "A4";
            request.InputSource = RequiredOption(InputSourceBox, "input source").Id;
            request.Direction = RequiredString(DirectionBox, "direction");
            request.AllowUnsupportedPpdCombinations =
                AllowUnsupportedPpdCombinationsBox.IsChecked == true;
            request.DeviceSettings = SelectedDeviceSettings();
            request.InkConfiguration = SelectedInkConfiguration();
            request.LogicalInks = inks;
            request.Routing = mapping;
            request.ConfigurationJson = ConfigurationCodec.Serialize(BuildConfiguration());
            return request;
        }

        private void SetMaintenanceBusy(bool busy)
        {
            MaintenanceProgress.IsActive = busy;
            MaintenanceProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            HostBox.IsEnabled = !busy && NetworkRadio.IsChecked == true;
            UpdateNetworkSearchButton();
            UsbDeviceBox.IsEnabled = !busy;
            WindowsQueueBox.IsEnabled = !busy && !windowsQueueRefreshRunning;
            UsbRadio.IsEnabled = NetworkRadio.IsEnabled = WindowsQueueRadio.IsEnabled = !busy;
            UpdateReadStatusButton();
            ReadPrinterInformationButton.IsEnabled = !busy && WindowsQueueRadio.IsChecked != true;
            foreach (var button in new[]
            {
                HeadCleanButton,
                NozzleCheckButton,
                RipTestPageButton,
            })
                button.IsEnabled = !busy;
        }

        private void PageChanged(object sender, SelectionChangedEventArgs args)
        {
            var page = PageBox?.SelectedItem as CapabilityOption;
            if (!restoringInputSource && page != null
                && page.Id.StartsWith("Roll", StringComparison.OrdinalIgnoreCase))
            {
                var sources = InputSourceBox?.ItemsSource as IEnumerable<CapabilityOption>;
                var roll = sources?.FirstOrDefault(item => item.Enabled
                    && (item.Id == "Roll_Paper" || item.Id == "Roll"));
                if (roll != null)
                {
                    restoringInputSource = true;
                    try { InputSourceBox.SelectedItem = roll; }
                    finally { restoringInputSource = false; }
                }
            }
            UpdatePageMediaCompatibility();
        }

        private void InputSourceChanged(object sender, SelectionChangedEventArgs args)
        {
            if (restoringInputSource || PageBox == null) return;
            var printer = PrinterBox?.SelectedItem as PrinterCapability;
            var source = InputSourceBox?.SelectedItem as CapabilityOption;
            if (source?.Id != "Roll_Paper" && source?.Id != "Roll") return;
            var defaultPage = printer?.Id == "SureColorP900RIP"
                    || printer?.Id == "SureColorP800" ? "Roll17x22"
                : printer?.Id == "SureColorP700RIP"
                    || printer?.Id == "Stylus_Photo_R2880"
                    || printer?.Id == "Stylus_Photo_R3000"
                    || printer?.Id == "Stylus_Photo_1500W" ? "Roll13x19" : null;
            if (defaultPage == null) return;
            var pages = PageBox.ItemsSource as IEnumerable<CapabilityOption>;
            var page = pages?.FirstOrDefault(item => item.Enabled && item.Id == defaultPage);
            if (page != null) PageBox.SelectedItem = page;
        }

        private void MediaChanged(object sender, SelectionChangedEventArgs args)
        {
            UpdateModeOptions((ModeBox?.SelectedItem as CapabilityOption)?.Id);
            var printer = PrinterBox?.SelectedItem as PrinterCapability;
            var media = MediaBox?.SelectedItem as CapabilityOption;
            var selected = ModeBox?.SelectedItem as CapabilityOption;
            if (HasMediaSpecificModes(printer) && media != null
                && ResolveModeForMedia(printer, media, selected) == null)
            {
                var replacement = (ModeBox.ItemsSource as IEnumerable<CapabilityOption>)
                    ?.Where(mode => ResolveModeForMedia(printer, media, mode) != null)
                    .OrderByDescending(OutputResolutionArea)
                    .FirstOrDefault();
                if (replacement != null)
                {
                    updatingPrinterOptions = true;
                    try { ModeBox.SelectedItem = replacement; }
                    finally { updatingPrinterOptions = false; }
                }
            }
            UpdatePageMediaCompatibility();
        }

        private void ModeChanged(object sender, SelectionChangedEventArgs args)
        {
            UpdateRosetteControls();
            if (updatingPrinterOptions) return;
            var printer = PrinterBox?.SelectedItem as PrinterCapability;
            var mode = ModeBox?.SelectedItem as CapabilityOption;
            var media = MediaBox?.SelectedItem as CapabilityOption;
            if (!HasMediaSpecificModes(printer) || mode == null || media == null) return;
            if (ResolveModeForMedia(printer, media, mode) != null) return;

            var compatible = printer.Media?.FirstOrDefault(item =>
                ResolveModeForMedia(printer, item, mode) != null);
            if (compatible != null)
                MediaBox.SelectedItem = compatible;
        }

        private void UpdateModeOptions(string preferredMode)
        {
            var printer = PrinterBox?.SelectedItem as PrinterCapability;
            var media = MediaBox?.SelectedItem as CapabilityOption;
            if (printer?.Modes == null || ModeBox == null) return;
            preferredMode = printer.ResolveModeId(preferredMode);
            if (HasMediaSpecificModes(printer))
            {
                var preferred = printer.Modes.FirstOrDefault(mode => string.Equals(
                    mode.Id, preferredMode, StringComparison.OrdinalIgnoreCase));
                var displayedModes = printer.Modes
                    .Where(mode => mode.Enabled)
                    .GroupBy(OutputResolutionKey)
                    .Select(group => group.First())
                    .OrderBy(mode => OutputResolutionArea(mode))
                    .ThenBy(mode => OutputResolutionX(mode))
                    .ThenBy(mode => OutputResolutionY(mode))
                    .ToList();
                updatingPrinterOptions = true;
                try
                {
                    ModeBox.ItemsSource = displayedModes;
                    ModeBox.SelectedItem = displayedModes.FirstOrDefault(mode =>
                        string.Equals(mode.Id, preferredMode, StringComparison.OrdinalIgnoreCase))
                        ?? displayedModes.FirstOrDefault(mode => SameOutputResolution(mode, preferred))
                        ?? displayedModes.FirstOrDefault();
                }
                finally
                {
                    updatingPrinterOptions = false;
                }
                return;
            }
            IEnumerable<CapabilityOption> modes = printer.Modes;
            if (media?.SupportedModes != null && media.SupportedModes.Count > 0)
                modes = modes.Where(mode => media.SupportedModes.Any(id => string.Equals(
                    id, mode.Id, StringComparison.OrdinalIgnoreCase)));
            ModeBox.ItemsSource = modes.ToList();
            SelectOption(ModeBox, preferredMode);
        }

        private void UnsupportedPpdPolicyChanged(object sender, RoutedEventArgs args)
        {
            UpdatePageMediaCompatibility();
        }

        private void UpdatePageMediaCompatibility()
        {
            if (ApplyButton == null || ValidationSummary == null) return;
            var page = PageBox?.SelectedItem as CapabilityOption;
            var media = MediaBox?.SelectedItem as CapabilityOption;
            if (page == null || media == null) return;
            var compatible = page.AllowedMedia == null || page.AllowedMedia.Count == 0
                || page.AllowedMedia.Any(id => string.Equals(
                    id, media.Id, StringComparison.OrdinalIgnoreCase));
            var overrideEnabled = AllowUnsupportedPpdCombinationsBox?.IsChecked == true;
            ApplyButton.IsEnabled = !applyRunning && (compatible || overrideEnabled);
            if (!compatible)
            {
                ValidationSummary.Text = overrideEnabled
                    ? LocalizationService.Format("Code.WarningExpertOverrideEnabledWithThePPDRestrictionWillBeBypassed",
                        page.DisplayName, media.DisplayName)
                    : LocalizationService.Format("Code.UnsupportedCombinationWithSelectACompatibleMediaTypeOrEnableTheExpertOve",
                        page.DisplayName, media.DisplayName);
            }
            else if ((ValidationSummary.Text ?? "").StartsWith(
                LocalizationService.Get("Code.UnsupportedCombination"), StringComparison.Ordinal)
                || (ValidationSummary.Text ?? "").StartsWith(
                    LocalizationService.Get("Code.WarningExpertOverrideEnabled"), StringComparison.Ordinal))
            {
                ValidationSummary.Text = LocalizationService.Get("Code.ConfigurationCombinationIsSupported");
            }
        }

        private static void SelectOption(ComboBox box, string id)
        {
            var values = (box.ItemsSource as IEnumerable<CapabilityOption>)?.ToList();
            if (values == null) return;
            box.SelectedItem = values.FirstOrDefault(value => value.Id == id)
                ?? values.FirstOrDefault(value => value.Enabled);
        }

        private static void SelectString(ComboBox box, string value)
        {
            var values = (box.ItemsSource as IEnumerable<LocalizedValue>)?.ToList();
            if (values == null || values.Count == 0) return;
            box.SelectedItem = values.FirstOrDefault(item => string.Equals(
                item.Value, value, StringComparison.OrdinalIgnoreCase)) ?? values[0];
        }

        private static List<LocalizedValue> LocalizedValues(IEnumerable<string> values) =>
            (values ?? Enumerable.Empty<string>())
                .Select(value => new LocalizedValue(value)).ToList();

        private void ApplyStoredRasterResolution(PrinterSelection printer)
        {
            if (printer == null || !printer.RasterResolutionX.HasValue
                || !printer.RasterResolutionY.HasValue)
                return;
            var resolutions = (RasterResolutionBox.ItemsSource
                as IEnumerable<RasterResolutionChoice>)?.ToList()
                ?? new List<RasterResolutionChoice>();
            var resolution = resolutions.FirstOrDefault(item =>
                item.X == printer.RasterResolutionX.Value
                && item.Y == printer.RasterResolutionY.Value);
            if (resolution == null)
            {
                resolution = new RasterResolutionChoice
                {
                    X = printer.RasterResolutionX.Value,
                    Y = printer.RasterResolutionY.Value,
                };
                resolutions.Add(resolution);
                RasterResolutionBox.ItemsSource = resolutions;
            }
            RasterResolutionBox.SelectedItem = resolution;
        }

        private void ApplyPrintTicketResolutionToUi(WorkflowPrintTicket ticket)
        {
            var selection = PrintTicketSynchronization.Read(ticket);
            var resolutions = (RasterResolutionBox.ItemsSource
                as IEnumerable<RasterResolutionChoice>)?.ToList();
            var resolution = resolutions?.FirstOrDefault(item =>
                selection.ResolutionX.HasValue && selection.ResolutionY.HasValue
                && item.X == selection.ResolutionX.Value
                && item.Y == selection.ResolutionY.Value);
            if (resolution != null)
                RasterResolutionBox.SelectedItem = resolution;
        }

        private async void BrowsePreviewProfile(object sender, RoutedEventArgs args)
        {
            try
            {
                var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
                picker.FileTypeFilter.Add(".icc");
                var file = await picker.PickSingleFileAsync();
                if (file != null)
                {
                    PreviewIccBox.Text = ExternalIccAccessStore.Register(file);
                    previewProfilePicked = true; previewProfileRemoved = false;
                }
            }
            catch (Exception error)
            {
                ValidationSummary.Text = LocalizationService.Format("Code.NotApplied", error.Message);
            }
        }

        private void RemovePreviewProfile(object sender, RoutedEventArgs args)
        { PreviewIccBox.Text = ""; previewProfilePicked = false; previewProfileRemoved = true; }

        private void PreviewProfileChanged(object sender, TextChangedEventArgs args)
        {
            UpdateCurvePathToolTip(sender as TextBox);
            UpdatePreviewControls();
        }

        private void PreviewModeChanged(object sender, RoutedEventArgs args) => UpdatePreviewControls();

        private void PreviewIlluminantChanged(object sender, Windows.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs args)
        {
            if (PreviewIlluminantLabel == null || PreviewIlluminantSlider == null) return;
            PreviewIlluminantLabel.Text = new[] { "D50", "D55", "D60", "D65" }[(int)PreviewIlluminantSlider.Value];
            ToolTipService.SetToolTip(PreviewIlluminantSlider, LocalizationService.Get("Preview.IlluminantHelp"));
        }

        private void UpdatePreviewControls()
        {
            // XAML events can fire before the remaining named controls exist.
            if (PreviewSection == null || PreviewOptionsPanel == null || PreviewPaperPanel == null
                || PreviewIccBox == null || RemovePreviewProfileButton == null) return;
            var calibration = CalibrationEnabledBox?.IsChecked == true;
            PreviewSection.Visibility = calibration ? Visibility.Collapsed : Visibility.Visible;
            if (CalibrationSection != null)
            {
                Grid.SetColumnSpan(CalibrationSection, calibration ? 2 : 1);
                CalibrationSection.Margin = new Thickness(0, 0, calibration ? 0 : 7, 14);
            }
            var enabled = PreviewEnabledBox?.IsChecked == true;
            PreviewOptionsPanel.IsEnabled = enabled;
            PreviewOptionsPanel.Opacity = enabled ? 1 : 0.45;
            var hasProfile = !string.IsNullOrWhiteSpace(PreviewIccBox.Text);
            PreviewPaperPanel.IsEnabled = !hasProfile;
            PreviewPaperPanel.Opacity = hasProfile ? 0.45 : 1;
            RemovePreviewProfileButton.IsEnabled = hasProfile;
        }

        private async void BrowseCurve(object sender, RoutedEventArgs args)
        {
            var index = int.Parse(
                (string)(sender as FrameworkElement)?.Tag,
                CultureInfo.InvariantCulture) - 1;
            if (index > 0 && string.IsNullOrWhiteSpace(CurveBoxes()[index - 1].Text))
                return;
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
            picker.FileTypeFilter.Add(".quad");
            var file = await picker.PickSingleFileAsync();
            if (file == null) return;
            CurveBoxes()[index].Text = ExternalCurveAccessStore.Register(file);
            try { await UpdateLogicalInksFromCurveAsync(index == 0); }
            catch (Exception error)
            {
                ValidationSummary.Text = LocalizationService.Format("Code.NotApplied", error.Message);
            }
        }

        private static string DefaultMkRoute(
            Dictionary<string, string> defaults, Dictionary<string, string> existing)
        {
            var target = defaults["MK"];
            // A saved K -> physical MK assignment remains authoritative.
            // Give the newly restored MK curve the unused other black bank.
            if (existing.Values.Contains(target) && defaults.TryGetValue("K", out string other)
                && !existing.Values.Contains(other)) return other;
            return target;
        }

        private async System.Threading.Tasks.Task UpdateLogicalInksFromCurveAsync(bool replace)
        {
            Func<string, string> canonical = ink => ink == "VM" ? "M" : ink == "VLM" ? "LM"
                : ink == "O" ? "OR" : ink == "G" ? "GR" : ink;
            if (CalibrationEnabledBox.IsChecked == true || ActiveCurveCount() == 0)
            {
                var initialDefaults = DefaultRoutes(PrinterBox.SelectedItem as PrinterCapability);
                var initialInks = LogicalInks();
                if (initialDefaults.ContainsKey("MK") && !initialInks.Contains("MK")
                    && initialInks.Count == initialDefaults.Count - 1
                    && initialInks.All(ink => initialDefaults.ContainsKey(canonical(ink))))
                {
                    LogicalInksBox.Text = string.Join(",", initialInks.Concat(new[] { "MK" }));
                    routes["MK"] = DefaultMkRoute(initialDefaults, routes);
                    RebuildRoutes();
                }
                return;
            }
            var path = Curve1Box.Text.Trim();
            var inks = await ExternalCurveAccessStore.ReadLogicalInksAsync(path);
            if (!string.Equals(path, Curve1Box.Text.Trim(), StringComparison.Ordinal)) return;
            var defaults = DefaultRoutes(PrinterBox.SelectedItem as PrinterCapability);
            var current = LogicalInks();
            // Repair the old automatically generated cartridge-name list when
            // reopening settings; retain deliberate, valid custom routing.
            var wasDefault = current.Count == defaults.Count && current.All(ink =>
                defaults.TryGetValue(canonical(ink), out string destination)
                && routes.TryGetValue(ink, out string selected) && selected == destination);
            // Repair the previous automatic nine-channel P900 list which
            // omitted MK. Preserve every existing physical assignment.
            var missingIndependentMk = defaults.ContainsKey("MK") && !current.Contains("MK")
                && current.Count == defaults.Count - 1
                && current.All(ink => defaults.ContainsKey(canonical(ink)));
            // Reopening settings must preserve a saved subset of QUAD channels.
            // Import the full declaration only when explicitly choosing a curve
            // or repairing names that the curve does not actually contain.
            if (!replace && !missingIndependentMk && current.Count > 0
                && current.All(ink => inks.Contains(ink))) return;
            if (!replace && !wasDefault && !missingIndependentMk) return;
            var mapping = new Dictionary<string, string>();
            foreach (var ink in inks)
            {
                if (routes.TryGetValue(ink, out string selected)) mapping[ink] = selected;
                else if (routes.TryGetValue(ink == "M" ? "VM" : ink == "LM" ? "VLM" : ink, out selected))
                    mapping[ink] = selected;
                else if (defaults.TryGetValue(ink, out selected))
                    mapping[ink] = ink == "MK" ? DefaultMkRoute(defaults, routes) : selected;
            }
            routes.Clear();
            foreach (var item in mapping) routes[item.Key] = item.Value;
            LogicalInksBox.Text = string.Join(",", inks);
            RebuildRoutes();
        }

        private static async System.Threading.Tasks.Task ValidateCurveChannelsAsync(PyToneRipConfiguration configuration)
        {
            if (configuration.Calibration?.Enabled == true) return;
            foreach (var path in configuration.Profiles.Curves)
            {
                var inks = await ExternalCurveAccessStore.ReadLogicalInksAsync(path);
                var missing = configuration.Channels.LogicalInks.Where(ink => !inks.Contains(ink)).ToList();
                if (missing.Count > 0)
                    throw new InvalidOperationException("QUAD does not contain logical inks: "
                        + string.Join(", ", missing) + ". Available: " + string.Join(", ", inks));
            }
        }

        private static bool HasMediaSpecificModes(PrinterCapability printer) =>
            printer?.MediaSpecificModes == true;

        private static int OutputResolutionX(CapabilityOption mode) =>
            mode?.OutputResolutionDpi != null && mode.OutputResolutionDpi.Count > 0
                ? mode.OutputResolutionDpi[0]
                : mode?.PrinterResolutionDpi != null && mode.PrinterResolutionDpi.Count > 0
                    ? mode.PrinterResolutionDpi[0]
                    : mode?.ResolutionDpi != null && mode.ResolutionDpi.Count > 0
                        ? mode.ResolutionDpi[0]
                        : 0;

        private static int OutputResolutionY(CapabilityOption mode) =>
            mode?.OutputResolutionDpi != null && mode.OutputResolutionDpi.Count > 1
                ? mode.OutputResolutionDpi[1]
                : mode?.PrinterResolutionDpi != null && mode.PrinterResolutionDpi.Count > 1
                    ? mode.PrinterResolutionDpi[1]
                    : mode?.ResolutionDpi != null && mode.ResolutionDpi.Count > 1
                        ? mode.ResolutionDpi[1]
                        : 0;

        private static long OutputResolutionArea(CapabilityOption mode) =>
            (long)OutputResolutionX(mode) * OutputResolutionY(mode);

        private static string OutputResolutionKey(CapabilityOption mode) =>
            OutputResolutionX(mode).ToString(CultureInfo.InvariantCulture) + "x"
            + OutputResolutionY(mode).ToString(CultureInfo.InvariantCulture);

        private static bool SameOutputResolution(
            CapabilityOption left, CapabilityOption right) =>
            left != null && right != null
            && OutputResolutionX(left) == OutputResolutionX(right)
            && OutputResolutionY(left) == OutputResolutionY(right);

        private static CapabilityOption ResolveModeForMedia(
            PrinterCapability printer,
            CapabilityOption media,
            CapabilityOption displayedMode)
        {
            if (printer?.Modes == null || media == null || displayedMode == null)
                return null;
            if (media.SupportedModes == null || media.SupportedModes.Count == 0)
                return displayedMode;
            var exact = printer.Modes.FirstOrDefault(mode =>
                string.Equals(mode.Id, displayedMode.Id, StringComparison.OrdinalIgnoreCase)
                && media.SupportedModes.Any(id => string.Equals(
                    id, mode.Id, StringComparison.OrdinalIgnoreCase)));
            if (exact != null) return exact;
            return printer.Modes.FirstOrDefault(mode =>
                media.SupportedModes.Any(id => string.Equals(
                    id, mode.Id, StringComparison.OrdinalIgnoreCase))
                && SameOutputResolution(mode, displayedMode));
        }

        private static void SetCurveButtonHint(Button button, string key)
        {
            var label = LocalizationService.Get(key);
            ToolTipService.SetToolTip(button, label);
            Windows.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
        }

        private async void ShowCurvePreview(object sender, RoutedEventArgs args)
        {
            if (curvePreviewOpen || !(sender is Button button)) return;
            var index = int.Parse((string)button.Tag, CultureInfo.InvariantCulture) - 1;
            var path = CurveBoxes()[index].Text.Trim();
            if (path.Length == 0) return;
            curvePreviewOpen = true;
            try
            {
                var file = await ExternalCurveAccessStore.OpenCurrentAsync(path);
                var profile = RipCore.QuadProfile.Parse(await Windows.Storage.FileIO.ReadTextAsync(file));
                var curves = profile.InkNames.Select(ink => new KeyValuePair<string, ushort[]>(ink,
                    Enumerable.Range(0, 256).Select(code => profile.Sample(ink, code)).ToArray())).ToList();
                if (!string.Equals(path, CurveBoxes()[index].Text.Trim(), StringComparison.Ordinal)) return;
                var chart = CreateCurveChart(curves);
                var title = LocalizationService.Get("CurvePreview.Title") + " · " + System.IO.Path.GetFileName(path);
                if (jobSettings?.ShowCurvePreview != null)
                {
                    jobSettings.ShowCurvePreview(title, chart, button);
                    return;
                }
                var dialog = new ContentDialog
                {
                    Title = title, Content = chart, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    CloseButtonText = LocalizationService.Get("Code.Close"), DefaultButton = ContentDialogButton.Close,
                };
                dialog.Resources["ContentDialogMaxWidth"] = 720d;
                await dialog.ShowAsync();
            }
            catch (Exception error)
            {
                ValidationSummary.Text = LocalizationService.Format("Code.NotApplied", error.Message);
            }
            finally { curvePreviewOpen = false; }
        }

        private FrameworkElement CreateCurveChart(IReadOnlyList<KeyValuePair<string, ushort[]>> curves)
        {
            const double left = 56, top = 27, width = 488, height = 241;
            var canvas = new Canvas { Width = 564, Height = 320 };
            var dark = ActualTheme == ElementTheme.Dark;
            var foreground = new SolidColorBrush(dark ? Colors.WhiteSmoke : Colors.Black);
            var grid = new SolidColorBrush(dark ? Colors.DimGray : Colors.LightGray);
            void AddLabel(string text, double x, double y)
            {
                var label = new TextBlock { Text = text, Foreground = foreground, FontSize = 13 };
                Canvas.SetLeft(label, x); Canvas.SetTop(label, y); canvas.Children.Add(label);
            }
            AddLabel(LocalizationService.Get("CurvePreview.Ink"), left, 3);
            AddLabel(LocalizationService.Get("CurvePreview.Tone"), width / 2 - 12, 294);
            for (var tick = 0; tick <= 4; tick++)
            {
                var x = left + width * tick / 4;
                var y = top + height * (4 - tick) / 4;
                canvas.Children.Add(new Line { X1 = x, X2 = x, Y1 = top, Y2 = top + height, Stroke = grid, StrokeThickness = 1 });
                canvas.Children.Add(new Line { X1 = left, X2 = left + width, Y1 = y, Y2 = y, Stroke = grid, StrokeThickness = 1 });
                var label = (tick * 25).ToString(CultureInfo.CurrentCulture);
                AddLabel(label, x - 8, top + height + 5);
                AddLabel(label, 22, y - 8);
            }
            var legend = new RichTextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = false };
            var legendItems = new Paragraph();
            legend.Blocks.Add(legendItems);
            foreach (var curve in curves)
            {
                var color = InkColor(curve.Key);
                if (dark && color.Equals(Colors.Black)) color = Colors.WhiteSmoke;
                var brush = new SolidColorBrush(color);
                var line = new Polyline { Stroke = brush, StrokeThickness = 2, Points = new PointCollection() };
                for (var index = 0; index < curve.Value.Length; index++)
                    line.Points.Add(new Point(left + width * index / (curve.Value.Length - 1),
                        top + height * (1.0 - curve.Value[index] / 65535.0)));
                canvas.Children.Add(line);
                var entry = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 5,
                    Margin = new Thickness(0, 0, 12, 4),
                };
                entry.Children.Add(new Rectangle { Width = 15, Height = 3, Fill = brush, VerticalAlignment = VerticalAlignment.Center });
                entry.Children.Add(new TextBlock { Text = curve.Key, VerticalAlignment = VerticalAlignment.Center });
                legendItems.Inlines.Add(new InlineUIContainer { Child = entry });
            }
            var chart = new StackPanel { MaxWidth = 640, Spacing = 8 };
            chart.Children.Add(new Viewbox { Child = canvas, Stretch = Stretch.Uniform, MaxHeight = 350 });
            chart.Children.Add(legend);
            return chart;
        }

        private void RemoveCurve(object sender, RoutedEventArgs args)
        {
            var index = int.Parse(
                (string)(sender as FrameworkElement)?.Tag,
                CultureInfo.InvariantCulture) - 1;
            var boxes = CurveBoxes();
            if (index < 0 || index >= boxes.Length || string.IsNullOrWhiteSpace(boxes[index].Text))
                return;
            var paths = boxes.Select(box => box.Text).ToArray();
            var weights = Enumerable.Range(0, blendSliders.Length)
                .Select(GetBlendGroup)
                .ToArray();
            for (var position = index; position < paths.Length - 1; position++)
                paths[position] = paths[position + 1];
            paths[paths.Length - 1] = "";
            updatingCurves = true;
            for (var position = 0; position < boxes.Length; position++)
                boxes[position].Text = paths[position];
            updatingCurves = false;
            var active = ActiveCurveCount();
            for (var group = 0; group < weights.Length; group++)
            {
                var shifted = weights[group].ToList();
                shifted.RemoveAt(index);
                shifted.Add(0);
                SetBlendGroup(
                    group,
                    active == 0
                        ? new[] { 100, 0, 0 }
                        : CyclicBlendWeights.Normalize(shifted, active));
            }
            UpdateCurveActivity();
        }

        private void CurvesChanged(object sender, TextChangedEventArgs args)
        {
            UpdateCurvePathToolTip(sender as TextBox);
            if (!updatingCurves && blendSliders != null) UpdateCurveActivity();
            UpdateRequiredFieldStates();
        }

        private static void UpdateCurvePathToolTip(TextBox box)
        {
            if (box == null) return;
            var path = box.Text?.Trim();
            if (string.IsNullOrWhiteSpace(path))
            {
                ToolTipService.SetToolTip(box, null);
                return;
            }
            ToolTipService.SetToolTip(
                box,
                new ToolTip
                {
                    Content = new TextBlock
                    {
                        Text = path,
                        TextWrapping = TextWrapping.Wrap,
                        MaxWidth = 720,
                    },
                });
        }

        private TextBox[] CurveBoxes() => new[] { Curve1Box, Curve2Box, Curve3Box };

        private int ActiveCurveCount()
        {
            if (Curve1Box == null || string.IsNullOrWhiteSpace(Curve1Box.Text)) return 0;
            if (string.IsNullOrWhiteSpace(Curve2Box.Text)) return 1;
            return string.IsNullOrWhiteSpace(Curve3Box.Text) ? 2 : 3;
        }

        private void UpdateCurveActivity()
        {
            var active = ActiveCurveCount();
            var hasCurve1 = active >= 1;
            var hasCurve2 = active >= 2;
            Curve1Box.IsEnabled = true;
            Curve2Box.IsEnabled = hasCurve1;
            Curve3Box.IsEnabled = hasCurve2;
            Curve2Field.Opacity = hasCurve1 ? 1 : 0.55;
            Curve3Field.Opacity = hasCurve2 ? 1 : 0.55;
            BrowseCurve1.IsEnabled = true;
            BrowseCurve2.IsEnabled = hasCurve1;
            BrowseCurve3.IsEnabled = hasCurve2;
            RemoveCurve1.Visibility = hasCurve1 ? Visibility.Visible : Visibility.Collapsed;
            RemoveCurve2.Visibility = hasCurve2 ? Visibility.Visible : Visibility.Collapsed;
            RemoveCurve3.Visibility = active >= 3 ? Visibility.Visible : Visibility.Collapsed;
            PreviewCurve1.IsEnabled = hasCurve1;
            PreviewCurve2.IsEnabled = hasCurve2;
            PreviewCurve3.IsEnabled = active >= 3;
            for (var group = 0; group < blendSliders.Length; group++)
            {
                SetBlendGroup(
                    group,
                    active == 0
                        ? new[] { 100, 0, 0 }
                        : CyclicBlendWeights.Normalize(GetBlendGroup(group), active));
                for (var index = 0; index < 3; index++)
                {
                    blendSliders[group][index].IsEnabled = index < active;
                    blendValues[group][index].Opacity = index < active ? 1 : 0.35;
                }
            }
            UpdateRequiredFieldStates();
        }

        private void UpdateRequiredFieldStates()
        {
            var calibrationEnabled = CalibrationEnabledBox?.IsChecked == true;
            SetRequiredFieldState(
                Curve1Box,
                !calibrationEnabled && string.IsNullOrWhiteSpace(Curve1Box?.Text));

            SetRequiredFieldState(UsbDeviceBox, UsbRadio?.IsChecked == true && UsbDeviceBox?.SelectedItem == null);
            SetRequiredFieldState(WindowsQueueBox,
                WindowsQueueRadio?.IsChecked == true && WindowsQueueBox?.SelectedItem == null);
            SetRequiredFieldState(
                HostBox,
                NetworkRadio?.IsChecked == true && !PrinterInstanceStore.TryNormalizeIpv4(HostBox?.Text, out _),
                useSystemBackground: true);
        }

        private static void SetRequiredFieldState(
            Control control, bool isMissing, bool useSystemBackground = false)
        {
            if (control == null) return;
            if (isMissing)
            {
                // Preserve the system text/background pair while an IP is
                // incomplete; the border still marks the required field.
                if (useSystemBackground)
                    control.ClearValue(Control.BackgroundProperty);
                else
                    control.Background = (Brush)Application.Current.Resources["RequiredFieldBackgroundBrush"];
                control.BorderBrush = (Brush)Application.Current.Resources["RequiredFieldBorderBrush"];
                control.BorderThickness = new Thickness(2);
                return;
            }
            control.ClearValue(Control.BackgroundProperty);
            control.ClearValue(Control.BorderBrushProperty);
            control.ClearValue(Control.BorderThicknessProperty);
        }

        private int[] GetBlendGroup(int group) => blendSliders[group]
            .Select(slider => (int)Math.Round(slider.Value)).ToArray();

        private void SetBlendGroup(int group, IEnumerable<int> weights)
        {
            var values = weights.ToArray();
            updatingBlend = true;
            for (var index = 0; index < 3; index++)
            {
                var value = index < values.Length ? values[index] : 0;
                blendSliders[group][index].Value = value;
                blendValues[group][index].Text = value + "%";
            }
            updatingBlend = false;
        }

        private void BlendChanged(
            int group,
            object sender,
            Windows.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs args)
        {
            if (updatingBlend || blendSliders == null) return;
            var slider = (Slider)sender;
            var index = int.Parse((string)slider.Tag, CultureInfo.InvariantCulture);
            var active = ActiveCurveCount();
            if (active == 0 || index >= active)
            {
                UpdateCurveActivity();
                return;
            }
            var previous = GetBlendGroup(group);
            previous[index] = (int)Math.Round(args.OldValue);
            var adjusted = CyclicBlendWeights.ApplyChange(
                previous, index, (int)Math.Round(args.NewValue), active);
            SetBlendGroup(group, adjusted);
        }

        private void AllToneChanged(object sender, Windows.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs args) => BlendChanged(0, sender, args);
        private void HighlightsChanged(object sender, Windows.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs args) => BlendChanged(1, sender, args);
        private void MidtonesChanged(object sender, Windows.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs args) => BlendChanged(2, sender, args);
        private void ShadowsChanged(object sender, Windows.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs args) => BlendChanged(3, sender, args);

        private void SplitToneChanged(object sender, RoutedEventArgs args)
        {
            if (AllTonesPanel != null) SetSplitToneVisibility(SplitToneSwitch.IsOn);
        }

        private void SetSplitToneVisibility(bool split)
        {
            AllTonesPanel.Visibility = split ? Visibility.Collapsed : Visibility.Visible;
            SplitTonesPanel.Visibility = split ? Visibility.Visible : Visibility.Collapsed;
        }

        private void LogicalInksChanged(object sender, TextChangedEventArgs args)
        {
            if (updatingLogicalInks) return;
            var original = LogicalInksBox.Text ?? "";
            var caret = Math.Min(LogicalInksBox.SelectionStart, original.Length);
            var normalized = NormalizeLogicalInkText(original);
            if (!string.Equals(original, normalized, StringComparison.Ordinal))
            {
                var normalizedPrefix = NormalizeLogicalInkText(original.Substring(0, caret));
                updatingLogicalInks = true;
                LogicalInksBox.Text = normalized;
                LogicalInksBox.SelectionStart = Math.Min(normalizedPrefix.Length, normalized.Length);
                updatingLogicalInks = false;
            }
            RebuildRoutes();
            RefreshScreenInkRows();
        }

        private static string NormalizeLogicalInkText(string value) =>
            new string((value ?? "").Where(character =>
                char.IsLetterOrDigit(character) || character == ',').ToArray());

        private void RebuildRoutes()
        {
            RefreshScreenInkRows();
            if (RoutePanel == null) return;
            RoutePanel.Children.Clear();
            var printer = PrinterBox.SelectedItem as PrinterCapability;
            if (printer == null) return;
            var inkConfiguration = SelectedInkConfiguration();
            foreach (var path in printer.PhysicalPaths ?? new List<PhysicalPathCapability>())
                path.ActiveInkConfiguration = inkConfiguration;
            foreach (var ink in LogicalInks())
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 8) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var swatch = new Ellipse { Width = 14, Height = 14, Fill = new SolidColorBrush(InkColor(ink)), VerticalAlignment = VerticalAlignment.Center };
                var label = new TextBlock { Text = ink, FontWeight = Windows.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(label, 1);
                var box = new ComboBox { ItemsSource = printer.PhysicalPaths, Tag = ink, HorizontalAlignment = HorizontalAlignment.Stretch };
                Grid.SetColumn(box, 2);
                if (routes.TryGetValue(ink, out string selected))
                    box.SelectedItem = printer.PhysicalPaths.FirstOrDefault(path => path.Id == selected);
                box.SelectionChanged += RouteChanged;
                row.Children.Add(swatch); row.Children.Add(label); row.Children.Add(box);
                RoutePanel.Children.Add(row);
            }
        }

        private static Color InkColor(string ink)
        {
            switch ((ink ?? "").Trim().ToUpperInvariant())
            {
                case "C": case "CYAN": return Colors.DeepSkyBlue;
                case "M": case "MAGENTA": return Colors.Magenta;
                case "VM": case "VIVID_MAGENTA": return Color.FromArgb(255, 226, 0, 126);
                case "Y": case "YELLOW": return Colors.Gold;
                case "LC": return Color.FromArgb(255, 120, 210, 255);
                case "LM": return Color.FromArgb(255, 255, 145, 210);
                case "VLM": case "VIVID_LIGHT_MAGENTA": return Color.FromArgb(255, 255, 105, 180);
                case "V": case "VIOLET": return Color.FromArgb(255, 138, 43, 226);
                case "O": case "OR": case "ORANGE": return Colors.DarkOrange;
                case "G": case "GR": case "GREEN": return Colors.ForestGreen;
                case "R": case "RED": return Colors.IndianRed;
                case "B": case "BLUE": return Colors.RoyalBlue;
                case "K": case "BLACK": case "PK": case "MK": return Colors.Black;
                case "LK": return Color.FromArgb(255, 95, 95, 95);
                case "LLK": return Color.FromArgb(255, 180, 180, 180);
                default: return Colors.Gray;
            }
        }

        private void RouteChanged(object sender, SelectionChangedEventArgs args)
        {
            var box = (ComboBox)sender;
            var path = box.SelectedItem as PhysicalPathCapability;
            if (path != null) routes[(string)box.Tag] = path.Id;
        }

        private void ConnectionChanged(object sender, RoutedEventArgs args)
        {
            if (NetworkPanel != null)
            {
                var enabled = NetworkRadio.IsChecked == true;
                if (!enabled) ClearNetworkSearch();
                HostBox.IsEnabled = enabled;
                PortBox.IsEnabled = enabled;
                TestConnectionButton.IsEnabled = enabled && !networkPortTestRunning;
                UpdateReadStatusButton();
                NetworkPanel.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
                var usb = UsbRadio?.IsChecked == true;
                var windowsQueue = WindowsQueueRadio?.IsChecked == true;
                if (ReadPrinterInformationButton != null)
                    ReadPrinterInformationButton.IsEnabled = !windowsQueue;
                if (UsbPanel != null) UsbPanel.Visibility = usb ? Visibility.Visible : Visibility.Collapsed;
                if (WindowsQueuePanel != null)
                    WindowsQueuePanel.Visibility = windowsQueue ? Visibility.Visible : Visibility.Collapsed;
                if (connectionReady && usb) _ = RefreshUsbDevicesAsync();
                if (connectionReady && windowsQueue) _ = RefreshWindowsQueuesAsync();
                UpdateNetworkSearchButton();
            }
            UpdateRequiredFieldStates();
        }

        private async void RefreshUsb(object sender, RoutedEventArgs args) => await RefreshUsbDevicesAsync();

        private void UpdateNetworkSearchButton()
        {
            if (SearchNetworkButton != null)
                SearchNetworkButton.IsEnabled = NetworkRadio?.IsChecked == true && networkSearch == null
                    && MaintenanceProgress?.IsActive != true && PrinterBox?.SelectedItem is PrinterCapability;
        }

        private void ClearNetworkSearch()
        {
            networkSearch?.Cancel();
            networkSearchRegistry = null;
            if (NetworkSearchResults == null) return;
            NetworkSearchResults.Items.Clear();
            NetworkSearchResults.Visibility = Visibility.Collapsed;
            NetworkSearchStatus.Visibility = Visibility.Collapsed;
            NetworkSearchWarning.Visibility = Visibility.Collapsed;
            UpdateNetworkSearchButton();
        }

        private async void SearchNetwork(object sender, RoutedEventArgs args)
        {
            if (networkSearch != null || NetworkRadio.IsChecked != true
                || !(PrinterBox.SelectedItem is PrinterCapability model)) return;

            ClearNetworkSearch();
            var startHost = HostBox.Text;
            using (var cancellation = new CancellationTokenSource())
            {
                networkSearch = cancellation;
                UpdateNetworkSearchButton();
                NetworkSearchStatus.Text = LocalizationService.Get("Network.Searching");
                NetworkSearchStatus.Visibility = Visibility.Visible;
                try
                {
                    var printers = await EpsonNetworkDiscovery.DiscoverAsync(cancellation.Token);
                    cancellation.Token.ThrowIfCancellationRequested();
                    var matches = printers.Where(printer => EpsonNetworkDiscovery.MatchesModel(model, printer.ModelName)).ToList();
                    if (matches.Count > 0)
                    {
                        var registry = await PrinterInstanceStore.ReadAsync();
                        cancellation.Token.ThrowIfCancellationRequested();
                        networkSearchRegistry = registry;
                    }
                    NetworkSearchStatus.Text = LocalizationService.Format("Network.FoundCount", matches.Count);
                    ComboBoxItem firstAvailable = null;
                    ComboBoxItem current = null;
                    foreach (var printer in matches)
                    {
                        var item = MainPage.NetworkPrinterOption(printer, model.DisplayName);
                        NetworkSearchResults.Items.Add(item);
                        if (printer.Host == HostBox.Text) current = item;
                        if (firstAvailable == null && printer.RawPortReachable && !NetworkHostIsAssigned(printer.Host))
                            firstAvailable = item;
                    }
                    if (matches.Count > 0)
                    {
                        NetworkSearchResults.Visibility = Visibility.Visible;
                        NetworkSearchResults.SelectedItem = current
                            ?? (string.IsNullOrWhiteSpace(startHost) && HostBox.Text == startHost ? firstAvailable : null);
                    }
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                catch (Exception error)
                {
                    if (!cancellation.IsCancellationRequested)
                    {
                        ManagerLogger.WriteException("Searching the network for the configured printer", error);
                        NetworkSearchStatus.Text = LocalizationService.Get("Network.SearchFailed");
                    }
                }
                finally
                {
                    networkSearch = null;
                    UpdateNetworkSearchButton();
                }
            }
        }

        private bool NetworkHostIsAssigned(string host) =>
            PrinterInstanceStore.FindNetworkHostConflict(networkSearchRegistry, host,
                networkSearchRegistry != null && instance != null ? FindStoredInstance(networkSearchRegistry) : null) != null;

        private void NetworkSearchResultChanged(object sender, SelectionChangedEventArgs args)
        {
            if (NetworkSearchWarning == null) return;
            var printer = (NetworkSearchResults.SelectedItem as ComboBoxItem)?.Tag as NetworkPrinterDescriptor;
            NetworkSearchWarning.Visibility = Visibility.Collapsed;
            if (printer == null || NetworkRadio.IsChecked != true) return;
            if (NetworkHostIsAssigned(printer.Host))
                NetworkSearchWarning.Text = LocalizationService.Format("Network.AddressAssigned", printer.Host);
            else if (!printer.RawPortReachable)
                NetworkSearchWarning.Text = LocalizationService.Get("Network.RawUnavailable");
            else
            {
                HostBox.Text = printer.Host;
                return;
            }
            NetworkSearchWarning.Visibility = Visibility.Visible;
        }

        private void WindowsQueueChanged(object sender, SelectionChangedEventArgs args)
        {
            if (WindowsQueueBox?.SelectedItem is WindowsQueueDescriptor selected && WindowsQueueStatus != null)
                WindowsQueueStatus.Text = selected.RequiresRawDriver ? LocalizationService.Get("Queue.RawDriverRequired") : "";
            if (connectionReady && WindowsQueueRadio.IsChecked == true)
            {
                SetConnectionTestResult(QueueState(WindowsQueueBox.SelectedItem as WindowsQueueDescriptor));
                RenderInkLevels(Array.Empty<PrinterInkLevel>());
            }
            UpdateReadStatusButton();
            UpdateRequiredFieldStates();
        }

        private async System.Threading.Tasks.Task RefreshWindowsQueuesAsync()
        {
            if (windowsQueueRefreshRunning || WindowsQueueBox == null) return;
            windowsQueueRefreshRunning = true;
            WindowsQueueBox.IsEnabled = false;
            UpdateReadStatusButton();
            WindowsQueueStatus.Text = LocalizationService.Get("Queue.Searching");
            try
            {
                var model = PrinterBox.SelectedItem as PrinterCapability;
                var configured = originalConfiguration?.Connection?.PhysicalQueueName ?? instance?.PhysicalQueueName;
                var previous = (WindowsQueueBox.SelectedItem as WindowsQueueDescriptor)?.Name ?? configured;
                var matches = (await QueueHelperClient.ListAsync()).Where(queue => queue.MatchesModel(model)).ToList();
                var choices = matches.Where(queue => queue.IsEpsonRawDestination && (!queue.RequiresRawDriver
                        || string.Equals(queue.Name, configured, StringComparison.OrdinalIgnoreCase)))
                    .OrderBy(queue => queue.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                WindowsQueueBox.ItemsSource = choices;
                WindowsQueueBox.SelectedItem = previous == null ? choices.FirstOrDefault()
                    : choices.FirstOrDefault(queue => string.Equals(queue.Name, previous, StringComparison.OrdinalIgnoreCase))
                        ?? choices.FirstOrDefault(queue => !queue.RequiresRawDriver);
                var selected = WindowsQueueBox.SelectedItem as WindowsQueueDescriptor;
                WindowsQueueStatus.Text = selected?.RequiresRawDriver == true || (choices.Count == 0 && matches.Any(queue => queue.RequiresRawDriver))
                    ? LocalizationService.Get("Queue.RawDriverRequired")
                    : choices.Count == 0 ? LocalizationService.Get("Queue.None")
                    : selected == null ? LocalizationService.Get("Queue.Select") : "";
                if (WindowsQueueRadio.IsChecked == true)
                {
                    var target = WindowsQueueBox.SelectedItem as WindowsQueueDescriptor;
                    SetConnectionTestResult(QueueState(target));
                    RenderInkLevels(new List<PrinterInkLevel>());
                }
            }
            catch (Exception error)
            {
                ManagerLogger.WriteException("Finding Epson Windows queues", error);
                WindowsQueueStatus.Text = LocalizationService.Get("Queue.SearchFailed");
            }
            finally
            {
                WindowsQueueBox.IsEnabled = true;
                windowsQueueRefreshRunning = false;
                UpdateReadStatusButton();
                UpdateRequiredFieldStates();
            }
        }

        private async System.Threading.Tasks.Task RefreshUsbDevicesAsync()
        {
            if (usbRefreshRunning || UsbDeviceBox == null) return;
            usbRefreshRunning = true;
            RefreshUsbButton.IsEnabled = false;
            UsbStatusText.Text = LocalizationService.Get("Usb.Searching");
            var previous = (UsbDeviceBox.SelectedItem as UsbPrinterDescriptor)?.DeviceInstanceId
                ?? originalConfiguration?.Connection?.UsbDeviceId ?? instance?.UsbDeviceId;
#if USB_PHYSICAL_QUEUE_FALLBACK
            var previousQueue = UsbPortBox.SelectedItem as string
                ?? originalConfiguration?.Connection?.PhysicalQueueName ?? instance?.PhysicalQueueName;
#endif
            try
            {
                var model = PrinterBox.SelectedItem as PrinterCapability;
                var devices = (await QueueHelperClient.DiscoverUsbPrintersAsync())
                    .Where(device => UsbPrinterModelMatcher.Matches(model?.Id, model?.DisplayName, device)).ToList();
                UsbDeviceBox.ItemsSource = devices;
                UsbDeviceBox.SelectedItem = !string.IsNullOrWhiteSpace(previous)
                    ? devices.FirstOrDefault(device => device.DeviceInstanceId == previous)
                    : devices.Count == 1 ? devices[0] : null;
#if USB_PHYSICAL_QUEUE_FALLBACK
                if (previousQueue != null && UsbPortBox.Items.Contains(previousQueue))
                    UsbPortBox.SelectedItem = previousQueue;
#endif
                if (devices.Count == 0) UsbStatusText.Text = LocalizationService.Get("Usb.None");
                else if (UsbDeviceBox.SelectedItem == null) UsbStatusText.Text = LocalizationService.Get("Usb.SelectMatchingDevice");
            }
            catch (Exception error)
            {
                UsbDeviceBox.ItemsSource = new List<UsbPrinterDescriptor>();
#if USB_PHYSICAL_QUEUE_FALLBACK
                UsbPortBox.ItemsSource = new List<string>();
#endif
                UsbStatusText.Text = LocalizationService.Format("Usb.DiscoveryFailed", error.Message);
                ManagerLogger.WriteException("Discovering USB printer destinations", error);
            }
            finally { RefreshUsbButton.IsEnabled = true; usbRefreshRunning = false; }
        }

        private void UsbDeviceChanged(object sender, SelectionChangedEventArgs args)
        {
#if USB_PHYSICAL_QUEUE_FALLBACK
            if (UsbPortBox == null) return;
            var device = UsbDeviceBox.SelectedItem as UsbPrinterDescriptor;
            var queues = device?.QueueNames ?? new List<string>();
            UsbPortBox.ItemsSource = queues;
            UsbPortBox.IsEnabled = queues.Count > 0;
            UsbPortBox.SelectedItem = queues.Count == 1 ? queues[0] : null;
#endif
            var selected = UsbDeviceBox.SelectedItem as UsbPrinterDescriptor;
            UsbStatusText.Text = selected == null ? LocalizationService.Get("Usb.SelectMatchingDevice") : selected.ToString();
            UpdateRequiredFieldStates();
        }

        private async System.Threading.Tasks.Task ValidateUsbDestinationAsync(ConnectionSelection connection)
        {
            var devices = await QueueHelperClient.DiscoverUsbPrintersAsync();
            var device = devices.FirstOrDefault(item => item.DeviceInstanceId == connection.UsbDeviceId);
#if USB_PHYSICAL_QUEUE_FALLBACK
            if (connection.UsbTransportMode == "windows_queue"
                && (device == null || !device.QueueNames.Contains(connection.PhysicalQueueName)))
                throw new InvalidOperationException(LocalizationService.Get("Usb.DestinationChanged"));
#else
            if (connection.UsbTransportMode == "windows_queue")
                throw new InvalidOperationException(LocalizationService.Get("Usb.DestinationChanged"));
#endif
            if (device == null)
                throw new InvalidOperationException(LocalizationService.Get("Usb.DestinationChanged"));
            connection.UsbPort = device.PortName;
        }

        private void PreferencesPivotSizeChanged(object sender, SizeChangedEventArgs args)
        {
            if (ConnectionContentHost == null || ConnectionCards == null)
                return;

            // PivotItem content can be arranged at its desired width rather
            // than across the Pivot viewport. Give the Connection page a
            // viewport-sized host so both cards share the same center.
            var width = Math.Max(0, args.NewSize.Width);
            ConnectionContentHost.Width = width;
            ConnectionCards.Width = Math.Min(760, Math.Max(0, width - 24));
        }

        private void PreferencesPivotSelectionChanged(
            object sender, SelectionChangedEventArgs args)
        {
            if (connectionReady && PreferencesPivot.SelectedItem == ConnectionPivot)
                _ = RefreshConnectionAsync();
            else if (networkSearch != null)
                ClearNetworkSearch();
        }

        private async void TestConnection(object sender, RoutedEventArgs args)
        {
            if (networkPortTestRunning) return;
            var host = HostBox.Text?.Trim();
            if (!IsValidIpv4(host))
            {
                SetPortTestResult(PrinterNetworkState.Unknown);
                ValidationSummary.Text = LocalizationService.Get("Code.TestFailedEnterAValidIPv4Address");
                return;
            }

            var port = PrinterInstanceStore.RawTcpPort;
            networkPortTestRunning = true;
            TestConnectionButton.IsEnabled = false;
            SetPortTestResult(PrinterNetworkState.Checking);
            try
            {
                var result = await PrinterConnectivityService.TestRawTcpPortAsync(host, port);
                if (NetworkRadio.IsChecked != true || HostBox.Text?.Trim() != host) return;
                SetPortTestResult(result);
                ValidationSummary.Text = result == PrinterNetworkState.Online
                    ? LocalizationService.Format("Code.OnlineAcceptsATCPConnection", host, port)
                    : LocalizationService.Format("Code.OfflineDidNotAcceptATCPConnection", host, port);
            }
            finally
            {
                networkPortTestRunning = false;
                TestConnectionButton.IsEnabled = NetworkRadio.IsChecked == true;
            }
        }

        private void SetPortTestResult(PrinterNetworkState state)
        {
            TestConnectionButton.Content = state == PrinterNetworkState.Unknown
                ? LocalizationService.Get("Code.Test")
                : LocalizationService.Get("Choice." + state);
            TestConnectionButton.ClearValue(Button.BackgroundProperty);
            switch (state)
            {
                case PrinterNetworkState.Online:
                    TestConnectionButton.ClearValue(Button.ForegroundProperty);
                    break;
                case PrinterNetworkState.Offline:
                    TestConnectionButton.Foreground = (Brush)Application.Current.Resources[
                        "SystemThemeErrorBrush"];
                    break;
                case PrinterNetworkState.Checking:
                    TestConnectionButton.Foreground = (Brush)Application.Current.Resources[
                        "SystemThemeAccentBrush"];
                    break;
                default:
                    TestConnectionButton.ClearValue(Button.BackgroundProperty);
                    TestConnectionButton.ClearValue(Button.ForegroundProperty);
                    break;
            }
        }

        private async void ReadStatus(object sender, RoutedEventArgs args)
        {
            await RefreshConnectionAsync(readQueueInk: true);
        }

        private void UpdateReadStatusButton()
        {
            if (ReadStatusButton == null) return;
            ReadStatusButton.IsEnabled = !connectionRefreshRunning && MaintenanceProgress?.IsActive != true
                && (NetworkRadio?.IsChecked == true || UsbRadio?.IsChecked == true
                    || (WindowsQueueRadio?.IsChecked == true && !windowsQueueRefreshRunning
                        && WindowsQueueBox?.SelectedItem is WindowsQueueDescriptor));
        }

        private string PrinterInformationTarget() => UsbRadio.IsChecked == true
            ? (UsbDeviceBox.SelectedItem as UsbPrinterDescriptor)?.DeviceInstanceId
            : NetworkRadio.IsChecked == true ? HostBox.Text?.Trim() : null;

        private async void ReadPrinterInformation(object sender, RoutedEventArgs args)
        {
            if (printerInformationRunning || connectionRefreshRunning || usbRefreshRunning || MaintenanceProgress.IsActive)
                return;
            var usb = UsbRadio.IsChecked == true;
            var target = PrinterInformationTarget();
            if (string.IsNullOrWhiteSpace(target) || !usb && !IsValidIpv4(target))
            {
                PrinterInformationMessage.Text = LocalizationService.Get(usb
                    ? "Usb.SelectMatchingDevice" : "Code.TestFailedEnterAValidIPv4Address");
                return;
            }
            printerInformationRunning = true;
            connectionRefreshRunning = true;
            ReadPrinterInformationButton.IsEnabled = false;
            ReadStatusButton.IsEnabled = false;
            PrinterInformationProgress.IsActive = true;
            PrinterInformationProgress.Visibility = Visibility.Visible;
            PrinterInformationPanel.Children.Clear();
            PrinterInformationMessage.Style = (Style)Resources["PrinterInfoRawStyle"];
            PrinterInformationMessage.Text = LocalizationService.Get("PrinterInfo.Reading");
            try
            {
                var activities = await JobProgressReader.ReadActiveJobActivitiesAsync();
                if (activities.Any(activity => activity.State != "Queued" &&
                    (string.Equals(activity.QueueName, printerName, StringComparison.OrdinalIgnoreCase) ||
                        !usb && string.Equals(activity.Host, target, StringComparison.OrdinalIgnoreCase))))
                {
                    PrinterInformationMessage.Text = LocalizationService.Get("PrinterInfo.Busy");
                    return;
                }
                var report = usb ? await QueueHelperClient.ReadUsbInformationAsync(target)
                    : await PrinterSnmpService.ReadInformationAsync(target);
                if (!string.Equals(target, PrinterInformationTarget(), StringComparison.OrdinalIgnoreCase)
                    || usb != (UsbRadio.IsChecked == true))
                {
                    PrinterInformationMessage.Text = LocalizationService.Get("PrinterInfo.Empty.Text");
                    return;
                }
                RenderPrinterInformation(report);
                PrinterInformationMessage.Text = "";
            }
            catch (Exception error)
            {
                ManagerLogger.WriteException("Reading printer information", error);
                PrinterInformationMessage.Style = (Style)Resources["PrinterInfoErrorStyle"];
                PrinterInformationMessage.Text = LocalizationService.Format("PrinterInfo.Failed", error.Message);
            }
            finally
            {
                printerInformationRunning = false;
                connectionRefreshRunning = false;
                ReadPrinterInformationButton.IsEnabled = true;
                UpdateReadStatusButton();
                PrinterInformationProgress.IsActive = false;
                PrinterInformationProgress.Visibility = Visibility.Collapsed;
            }
        }

        private void RenderPrinterInformation(PrinterInformationReport report)
        {
            PrinterInformationPanel.Children.Clear();
            var fields = PrinterInformationDecoder.Decode(report);
            foreach (var section in new[] { "Connection", "Identity", "Status", "Inks", "Details", "Raw" })
            {
                var selected = fields.Where(field => field.Section == section).ToList();
                if (selected.Count == 0) continue;
                PrinterInformationPanel.Children.Add(new TextBlock
                {
                    Text = LocalizationService.Get("PrinterInfo." + section),
                    Style = (Style)Resources["PrinterInfoLabelStyle"],
                    FontSize = 17, Margin = new Thickness(0, 14, 0, 8),
                });
                foreach (var field in selected)
                {
                    var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var label = field.LabelKey == null ? field.Label : LocalizationService.Get(field.LabelKey);
                    if (field.LabelKey == null && label?.StartsWith("0x", StringComparison.Ordinal) == true)
                        label = LocalizationService.Format("PrinterInfo.Field", label.Substring(2));
                    row.Children.Add(new TextBlock { Text = label, Style = (Style)Resources["PrinterInfoLabelStyle"],
                        Margin = new Thickness(0, 0, 12, 0) });
                    var value = new TextBlock
                    {
                        Text = field.ValueKey == null ? field.Value : LocalizationService.Get(field.ValueKey),
                        Style = (Style)Resources["PrinterInfo" + field.Severity + "Style"],
                    };
                    Grid.SetColumn(value, 1); row.Children.Add(value);
                    PrinterInformationPanel.Children.Add(row);
                }
            }
        }

        private async System.Threading.Tasks.Task RefreshConnectionAsync(bool readQueueInk = false)
        {
            if (connectionRefreshRunning || MaintenanceProgress.IsActive) return;
            if (WindowsQueueRadio.IsChecked == true)
            {
                if (readQueueInk) await RefreshWindowsQueueInkAsync();
                else await RefreshWindowsQueuesAsync();
                return;
            }
            if (UsbRadio.IsChecked == true)
            {
                await RefreshUsbStatusAsync();
                return;
            }
            if (connectionRefreshRunning || NetworkRadio.IsChecked != true) return;
            var host = HostBox.Text?.Trim();
            if (!IsValidIpv4(host))
            {
                SetConnectionTestResult(PrinterNetworkState.Unknown);
                ValidationSummary.Text = LocalizationService.Get("Code.TestFailedEnterAValidIPv4Address");
                return;
            }
            connectionRefreshRunning = true;
            ReadStatusButton.IsEnabled = false;
            SetConnectionTestResult(PrinterNetworkState.Checking);
            RenderInkLevels(new List<PrinterInkLevel>());
            var expectedInkCount = (PrinterBox.SelectedItem as PrinterCapability)
                ?.PhysicalPaths?.Count ?? 0;
            try
            {
                var active = await JobProgressReader.ReadActiveTransmissionsAsync();
                if (active.Contains(host, StringComparer.OrdinalIgnoreCase))
                {
                    var activeInks = await PrinterSnmpService.ReadInkAsync(
                        host, expectedInkCount);
                    SetConnectionTestResult(PrinterNetworkState.Printing);
                    RenderInkLevels(activeInks);
                    return;
                }
                var result = await PrinterConnectivityService.TestAsync(
                    host, PrinterInstanceStore.RawTcpPort);
                IReadOnlyList<PrinterInkLevel> inks = result == PrinterNetworkState.Online
                    ? await PrinterSnmpService.ReadInkAsync(host, expectedInkCount)
                    : new List<PrinterInkLevel>();
                SetConnectionTestResult(result);
                RenderInkLevels(inks);
            }
            catch (Exception error)
            {
                ManagerLogger.WriteException("Reading printer status and ink", error);
                SetConnectionTestResult(PrinterNetworkState.Unknown);
                RenderInkLevels(new List<PrinterInkLevel>());
            }
            finally
            {
                connectionRefreshRunning = false;
                UpdateReadStatusButton();
            }
        }

        private async System.Threading.Tasks.Task RefreshWindowsQueueInkAsync()
        {
            if (windowsQueueRefreshRunning || !(WindowsQueueBox.SelectedItem is WindowsQueueDescriptor selected)) return;
            connectionRefreshRunning = true;
            UpdateReadStatusButton();
            SetConnectionTestResult(PrinterNetworkState.Checking);
            RenderInkLevels(Array.Empty<PrinterInkLevel>());
            try
            {
                var response = await QueueHelperClient.ReadQueueInkAsync(selected);
                if (WindowsQueueRadio.IsChecked != true || WindowsQueueBox.SelectedItem != selected) return;
                var queue = response.Queues?.FirstOrDefault();
                SetConnectionTestResult(queue == null ? PrinterNetworkState.Offline : QueueState(queue));
                if (response.UsbInkLevels != null) RenderInkLevels(response.UsbInkLevels.Select(ink =>
                    new PrinterInkLevel { Name = ink.Name, Percent = ink.Percent }).ToList());
            }
            catch (Exception error)
            {
                ManagerLogger.WriteException("Reading Windows queue status and ink", error);
                if (WindowsQueueRadio.IsChecked == true && WindowsQueueBox.SelectedItem == selected)
                    SetConnectionTestResult(PrinterNetworkState.Unknown);
            }
            finally
            {
                connectionRefreshRunning = false;
                UpdateReadStatusButton();
            }
        }

        private static PrinterNetworkState QueueState(WindowsQueueDescriptor queue) =>
            queue == null ? PrinterNetworkState.Unknown : queue.IsOffline ? PrinterNetworkState.Offline
                : queue.IsPrinting ? PrinterNetworkState.Printing : PrinterNetworkState.Online;

        private async System.Threading.Tasks.Task RefreshUsbStatusAsync()
        {
            if (connectionRefreshRunning) return;
            var device = UsbDeviceBox.SelectedItem as UsbPrinterDescriptor;
            if (device == null || string.IsNullOrWhiteSpace(device.DeviceInstanceId))
            {
                SetConnectionTestResult(PrinterNetworkState.Unknown);
                RenderInkLevels(new List<PrinterInkLevel>());
                ValidationSummary.Text = LocalizationService.Get("Usb.SelectMatchingDevice");
                return;
            }
            connectionRefreshRunning = true;
            ReadStatusButton.IsEnabled = false;
            SetConnectionTestResult(PrinterNetworkState.Checking);
            try
            {
                var activities = await JobProgressReader.ReadActiveJobActivitiesAsync();
                if (activities.Any(activity => activity.State != "Queued" && string.Equals(
                    activity.QueueName, printerName, StringComparison.OrdinalIgnoreCase)))
                {
                    SetConnectionTestResult(PrinterNetworkState.Printing);
                    return;
                }
                RenderInkLevels(new List<PrinterInkLevel>());
                var usbInks = await QueueHelperClient.ReadUsbInkAsync(device.DeviceInstanceId);
                var inks = usbInks.Select(ink => new PrinterInkLevel
                {
                    Name = ink.Name,
                    Percent = ink.Percent,
                }).ToList();
                SetConnectionTestResult(PrinterNetworkState.Online);
                RenderInkLevels(inks);
            }
            catch (Exception error)
            {
                ManagerLogger.WriteException("Reading USB printer status and ink", error);
                SetConnectionTestResult(PrinterNetworkState.Unknown);
                RenderInkLevels(new List<PrinterInkLevel>());
            }
            finally
            {
                connectionRefreshRunning = false;
                UpdateReadStatusButton();
            }
        }

        private void SetConnectionTestResult(PrinterNetworkState state)
        {
            ConnectionStatusText.Text = LocalizationService.Get("Choice." + state);
            switch (state)
            {
                case PrinterNetworkState.Online:
                case PrinterNetworkState.Printing:
                case PrinterNetworkState.Checking:
                    ConnectionStatusText.Foreground = (Brush)Application.Current.Resources[
                        "SystemThemeAccentBrush"];
                    break;
                case PrinterNetworkState.Offline:
                    ConnectionStatusText.Foreground = (Brush)Application.Current.Resources[
                        "SystemThemeErrorBrush"];
                    break;
                default:
                    ConnectionStatusText.Foreground = (Brush)Application.Current.Resources[
                        "SystemThemeSecondaryBrush"];
                    break;
            }
        }

        private void RenderInkLevels(IReadOnlyList<PrinterInkLevel> inks)
        {
            InkLevelsPanel.Children.Clear();
            InkReadoutText.Visibility = inks.Count == 0
                ? Visibility.Visible : Visibility.Collapsed;
            if (inks.Count == 0)
            {
                foreach (var path in (PrinterBox.SelectedItem as PrinterCapability)
                    ?.PhysicalPaths ?? new List<PhysicalPathCapability>())
                {
                    InkLevelsPanel.Children.Add(new TextBlock
                    {
                        Text = (path.DisplayName ?? path.ShortName ?? path.Id) + " —",
                        Foreground = new SolidColorBrush(Colors.Gray),
                        Margin = new Thickness(0, 4, 0, 4),
                    });
                }
                return;
            }
            var paths = (PrinterBox.SelectedItem as PrinterCapability)?.PhysicalPaths;
            var reported = new HashSet<string>(inks.Select(ink =>
                FindInkPath(ink.Name)?.Id).Where(id => id != null),
                StringComparer.OrdinalIgnoreCase);
            var unnamed = inks.Where(ink => FindInkPath(ink.Name) == null).ToList();
            var missing = paths?.Where(path => !reported.Contains(path.Id)).ToList();
            var inferredInk = unnamed.Count == 1 && missing?.Count == 1
                ? unnamed[0] : null;
            var inferredPath = inferredInk == null ? null : missing[0];
            if (inferredPath != null) reported.Add(inferredPath.Id);
            foreach (var ink in inks)
            {
                var row = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Margin = new Thickness(0, 4, 0, 4),
                };
                row.Children.Add(new TextBlock
                {
                    Text = ReferenceEquals(ink, inferredInk)
                        ? (inferredPath.DisplayName ?? inferredPath.ShortName ?? ink.Name)
                        : InkDisplayName(ink.Name),
                    Width = 180,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                row.Children.Add(new ProgressBar
                {
                    Minimum = 0,
                    Maximum = 100,
                    Value = Math.Max(0, ink.Percent),
                    Opacity = ink.Percent < 0 ? 0 : 1,
                    Width = 240,
                    Height = 14,
                    Foreground = new SolidColorBrush(InkLevelColor(
                        ReferenceEquals(ink, inferredInk)
                            ? inferredPath.ShortName
                            : FindInkPath(ink.Name)?.ShortName ?? ink.Name)),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                row.Children.Add(new TextBlock
                {
                    Text = ink.Percent < 0 ? "—" : ink.Percent.ToString(CultureInfo.CurrentCulture) + "%",
                    Width = 54,
                    Margin = new Thickness(12, 0, 0, 0),
                    TextAlignment = TextAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                });
                InkLevelsPanel.Children.Add(row);
            }
            if (paths != null && inks.Count < paths.Count)
            {
                foreach (var path in paths.Where(path => !reported.Contains(path.Id)))
                    InkLevelsPanel.Children.Add(new TextBlock
                    {
                        Text = (path.DisplayName ?? path.ShortName ?? path.Id) + " —",
                        Foreground = new SolidColorBrush(Colors.Gray),
                        Margin = new Thickness(0, 4, 0, 4),
                    });
            }
        }

        private string InkDisplayName(string name)
        {
            var path = FindInkPath(name);
            // P600/P800 report two cartridge levels for one switchable raster
            // path. Keep each cartridge's own name in the status readout.
            if (IsSwitchableBlackPath(path))
            {
                switch (BlackCartridgeCode(name))
                {
                    case "PK": return "Photo Black (PK)";
                    case "MK": return "Matte Black (MK)";
                }
            }
            return string.IsNullOrWhiteSpace(path?.DisplayName)
                ? name : path.DisplayName;
        }

        private static string BlackCartridgeCode(string name)
        {
            var value = new string((name ?? "").Where(char.IsLetterOrDigit)
                .Select(char.ToLowerInvariant).ToArray());
            if (value == "pk" || value == "photoblack") return "PK";
            if (value == "mk" || value == "matteblack") return "MK";
            return null;
        }

        private static bool IsSwitchableBlackPath(PhysicalPathCapability path)
        {
            var roles = path?.ConfigurationRoles;
            return roles != null
                && roles.Any(role => InkLabels.ShortName(role.Role) == "PK")
                && roles.Any(role => InkLabels.ShortName(role.Role) == "MK");
        }

        private PhysicalPathCapability FindInkPath(string name)
        {
            var paths = (PrinterBox.SelectedItem as PrinterCapability)?.PhysicalPaths;
            var blackCartridgeCode = BlackCartridgeCode(name);
            var path = paths?.FirstOrDefault(item =>
                string.Equals(item.ShortName, name,
                    StringComparison.OrdinalIgnoreCase) ||
                (item.DisplayName ?? "").EndsWith("— " + name,
                    StringComparison.OrdinalIgnoreCase) ||
                (item.ConfigurationRoles ?? new List<PhysicalPathConfigurationRole>())
                    .Any(role => string.Equals(InkLabels.ShortName(role.Role), name,
                        StringComparison.OrdinalIgnoreCase) ||
                        (blackCartridgeCode != null && string.Equals(
                            InkLabels.ShortName(role.Role), blackCartridgeCode,
                            StringComparison.OrdinalIgnoreCase))));
            if (path != null || paths == null) return path;
            var expanded = string.Equals(name, "M", StringComparison.OrdinalIgnoreCase)
                ? "VM" : string.Equals(name, "LM", StringComparison.OrdinalIgnoreCase)
                ? "VLM" : null;
            return expanded == null ? null : paths.FirstOrDefault(item =>
                string.Equals(item.ShortName, expanded,
                    StringComparison.OrdinalIgnoreCase));
        }

        private static Color InkLevelColor(string name)
        {
            var value = new string((name ?? "").Where(char.IsLetterOrDigit)
                .Select(char.ToLowerInvariant).ToArray());
            if (value == "lc" || value.Contains("lightcyan"))
                return Color.FromArgb(255, 120, 210, 255);
            if (value == "vlm" || value.Contains("vividlightmagenta"))
                return Color.FromArgb(255, 255, 105, 180);
            if (value == "lm" || value.Contains("lightmagenta"))
                return Color.FromArgb(255, 255, 145, 210);
            if (value == "llk" || value.Contains("lightlightblack")
                || value.Contains("lightlightgray") || value.Contains("lightlightgrey"))
                return Color.FromArgb(255, 180, 180, 180);
            if (value == "lk" || value.Contains("lightblack")
                || value.Contains("lightgray") || value.Contains("lightgrey"))
                return Color.FromArgb(255, 95, 95, 95);
            if (value == "c" || value.Contains("cyan"))
                return Colors.DeepSkyBlue;
            if (value == "vm" || value.Contains("vividmagenta"))
                return Color.FromArgb(255, 226, 0, 126);
            if (value == "m"
                || value.Contains("magenta")) return Colors.MediumVioletRed;
            if (value == "y" || value.Contains("yellow")) return Colors.Goldenrod;
            if (value == "o" || value == "or" || value.Contains("orange"))
                return Colors.DarkOrange;
            if (value == "g" || value == "gr" || value.Contains("green")) return Colors.ForestGreen;
            if (value == "r" || value.Contains("red")) return Colors.IndianRed;
            if (value == "b" || value.Contains("blue")) return Colors.RoyalBlue;
            if (value == "v" || value.Contains("violet")) return Colors.DarkViolet;
            if (value == "k" || value == "bk" || value == "pk" || value == "mk"
                || value == "pkmk" || value == "mkpk"
                || value.Contains("black")) return Colors.Black;
            if (value.Contains("gray") || value.Contains("grey"))
                return Colors.DimGray;
            return Colors.SteelBlue;
        }

        private void NetworkHostBeforeTextChanging(
            TextBox sender,
            TextBoxBeforeTextChangingEventArgs args) =>
            args.Cancel = !PrinterInstanceStore.IsPartialIpv4(args.NewText);

        private void NetworkHostChanged(object sender, TextChangedEventArgs args)
        {
            UpdateRequiredFieldStates();
            SetPortTestResult(PrinterNetworkState.Unknown);
            if ((NetworkSearchResults?.SelectedItem as ComboBoxItem)?.Tag is NetworkPrinterDescriptor printer
                && printer.Host != HostBox.Text)
                NetworkSearchResults.SelectedItem = null;
        }

        private void SizingChanged(object sender, SelectionChangedEventArgs args)
        {
            if (ScaleBox == null) return;
            var isFit = string.Equals(
                (SizingBox.SelectedItem as LocalizedValue)?.Value,
                "fit",
                StringComparison.OrdinalIgnoreCase);
            ScaleBox.IsEnabled = !isFit;
            ScaleBox.Opacity = isFit ? 0.45 : 1;
        }

        private void RipLayoutModeChanged(object sender, RoutedEventArgs args) =>
            UpdateRipLayoutControls();

        private void ResamplingChanged(object sender, SelectionChangedEventArgs args)
        {
            if (ResamplingDescriptionText == null) return;
            var method = (ResamplingBox.SelectedItem as LocalizedValue)?.Value;
            ResamplingDescriptionText.Text = string.IsNullOrWhiteSpace(method)
                ? string.Empty
                : LocalizationService.Get("ResamplingHelp." + method);
        }

        private void UpdateRosetteControls() => RefreshScreenInkRows();

        private void DitherChanged(object sender, SelectionChangedEventArgs args)
        {
            UpdateRosetteControls();
            if (DitherDescriptionText == null) return;
            var algorithm = SelectedDitherId((DitherBox.SelectedItem as CapabilityOption)?.Id);
            if(IsPrecisionScreen(algorithm))
            {
                DitherDescriptionText.Text=LocalizationService.Get("DitherHelp."+PrecisionKey(algorithm));
                return;
            }
            string key;
            switch (algorithm)
            {
                case "AM Rosette": key = "Rosette"; break;
                case "Hybrid AM/FM": key = "HybridRosette"; break;
                case "AM Rosette / CV&C (2020)": key = "ClusteredVac"; break;
                case "Uniform Rosette": key = "UniformRosette"; break;
                case "Lattice-Based Screen Set": key = "LatticeRosette"; break;
                case "Lattice-Based Screen Set / 2016": key = "Lattice2016"; break;
                case "Ordered": key = "Ordered"; break;
                case "Adaptive Hybrid": key = "AdaptiveHybrid"; break;
                case "Fast": key = "Fast"; break;
                case "Very Fast": key = "VeryFast"; break;
                case "Blue Noise (FM)": key = "BlueNoiseFM"; break;
                case "Ostromoukhov (2001)": key = "Ostromoukhov"; break;
                case "Zhou-Fang (2003)": key = "ZhouFang"; break;
                case "Entropy-Constrained Zhou-Fang": key = "EntropyZhouFang"; break;
                case "X2Y1": key = "X2Y1"; break;
                case "Coupled ED": key = "CoupledED"; break;
                case "Coupled ED (C/M)": key = "CoupledEDCM"; break;
                case "Dot-aware ED": key = "DotAwareED"; break;
                case "Dot-aware ED (QUAD range)": key = "DotAwareQuadRangeED"; break;
                default: DitherDescriptionText.Text = string.Empty; return;
            }
            DitherDescriptionText.Text = LocalizationService.Get("DitherHelp." + key);
        }

        private void UpdateRipLayoutControls()
        {
            if (RipLayoutPanel == null) return;
            var enabled = ApplyRipLayoutBox?.IsChecked == true;
            RipLayoutPanel.IsEnabled = enabled;
            RipLayoutPanel.Opacity = enabled ? 1 : 0.45;
        }

        private void CalibrationModeChanged(object sender, RoutedEventArgs args)
        {
            // On first enable the ComboBox has no persisted selection yet. RGB
            // Selectors is the safe/default calibration input; preserve an
            // already selected Per-channel mode when toggling the checkbox.
            if (CalibrationEnabledBox?.IsChecked == true &&
                CalibrationModeBox?.SelectedItem == null)
                SelectCalibrationMode("rgb_selectors");
            UpdateCalibrationControls();
        }
        private void CalibrationInkLimitChanged(object sender, Windows.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs args)
        {
            if (CalibrationInkLimitLabel != null) CalibrationInkLimitLabel.Text = ((int)args.NewValue).ToString(CultureInfo.InvariantCulture) + "%";
        }
        private void UpdateCalibrationControls()
        {
            var enabled = CalibrationEnabledBox?.IsChecked == true;
            if (CalibrationPanel != null) CalibrationPanel.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            if (LayoutSection != null) LayoutSection.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
            if (ToneCurvesSection != null) ToneCurvesSection.Visibility = enabled ? Visibility.Collapsed : Visibility.Visible;
            UpdatePreviewControls();
            UpdateRequiredFieldStates();
            // RAW bypasses profile curves and blending. Gamma, normal ink
            // limit and dither remain active with their saved values.
        }
        private void SelectCalibrationMode(string mode)
        {
            foreach (var item in CalibrationModeBox.Items.OfType<ComboBoxItem>())
                if (string.Equals(item.Tag as string, mode, StringComparison.OrdinalIgnoreCase)) { CalibrationModeBox.SelectedItem = item; return; }
            CalibrationModeBox.SelectedIndex = 0;
        }
        private string SelectedCalibrationMode() => (CalibrationModeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "rgb_selectors";

        private void PlacementChanged(object sender, SelectionChangedEventArgs args)
        {
            if (OffsetPanel == null) return;
            var isOffset = string.Equals(
                (PlacementBox.SelectedItem as LocalizedValue)?.Value,
                "offset",
                StringComparison.OrdinalIgnoreCase);
            OffsetPanel.Visibility = isOffset ? Visibility.Visible : Visibility.Collapsed;
        }

        internal Button ApplyActionButton => ApplyButton;

        internal System.Threading.Tasks.Task ApplyJobSettingsAsync() => ApplyAsync();

        private async void Apply(object sender, RoutedEventArgs args) => await ApplyAsync();

        private async System.Threading.Tasks.Task ApplyAsync()
        {
            if (applyRunning) return;
            applyRunning = true;
            ApplyButton.IsEnabled = false;
            try
            {
                var configuration = BuildConfiguration();
                await ValidateCurveChannelsAsync(configuration);
                if (jobSettings == null)
                {
                    if (configuration.Connection.Kind == "usb") await ValidateUsbDestinationAsync(configuration.Connection);
                    else if (configuration.Connection.Kind == "windows_queue") await ValidateWindowsQueueAsync(configuration.Connection);
                    else await EnsureNetworkHostAvailableAsync(configuration.Connection.Host);
                }
                var json = ConfigurationCodec.Serialize(configuration);
                if (configuration.Preview?.Enabled == true && configuration.Calibration?.Enabled != true)
                {
                    var previewConfiguration = Windows.Data.Json.JsonObject.Parse(json);
                    if (previewProfilePicked) await PreviewProfileAssociations.RememberAsync(previewConfiguration);
                    else if (!previewProfileRemoved) await PreviewProfileAssociations.RestoreAsync(previewConfiguration);
                    json = previewConfiguration.Stringify();
                    configuration = ConfigurationCodec.Deserialize(json);
                    PreviewIccBox.Text = configuration.Preview.IccPath ?? "";
                }
                VerifyCalibrationPersistence(configuration, json, "serialization");
                var page = RequiredOption(PageBox, "page");
                var rasterResolution = Required<RasterResolutionChoice>(
                    RasterResolutionBox, "Windows raster resolution");
                if (!page.WidthMm.HasValue || !page.HeightMm.HasValue)
                    throw new InvalidOperationException("Selected page has no physical dimensions.");
                if (jobSettings != null)
                {
                    jobSettings.Applied?.Invoke(json);
                    return;
                }
                // RIP settings belong to our store. A Windows PrintTicket
                // failure must not discard them or leave a new queue unconfigured.
                await ConfigurationCodec.WriteStoredAsync(printerUri, printerName, json);
                var storedJson = await ConfigurationCodec.ReadStoredAsync(printerUri, printerName);
                if (!string.Equals(json, storedJson, StringComparison.Ordinal))
                    throw new InvalidOperationException("Saved RIP configuration does not match the requested settings.");
                VerifyCalibrationPersistence(configuration, storedJson, "storage");
                await UpdateInstanceAsync(configuration);
                try
                {
                    await ApplyWindowsSettingsAsync(configuration, page, rasterResolution);
                }
                catch (Exception windowsError)
                {
                    await SettingsApplyNotifications.ReportFailureAsync(printerName, windowsError);
                    CompleteAndClose();
                    return;
                }
                ValidationSummary.Text = LocalizationService.Format("Code.ConfigurationSavedFor", QueueIdentityText.Text);
                CompleteAndClose();
            }
            catch (Exception error)
            {
                App.WriteStartupException("PropertiesPage.Apply failed: queue=" + printerName, error);
                ValidationSummary.Text = LocalizationService.Format("Code.NotApplied", error.Message);
            }
            finally
            {
                applyRunning = false;
                UpdatePageMediaCompatibility();
            }
        }

        private async System.Threading.Tasks.Task ApplyWindowsSettingsAsync(
            PyToneRipConfiguration configuration, CapabilityOption page,
            RasterResolutionChoice rasterResolution)
        {
            if (session == null)
            {
                await PrinterSystemDefaultsService.ApplyUserDefaultsAsync(
                    printerName, page.Id, page.WidthMm.Value, page.HeightMm.Value,
                    configuration.Layout.Orientation, rasterResolution.X, rasterResolution.Y,
                    configuration.Printer.Media, configuration.Printer.InputSource, page.Borderless,
                    configuration.Printer.Model == "SureColorP900RIP");
                return;
            }
            var ticket = session.SessionPrintTicket;
            App.WriteStartupStage(Diagnostics.PrintSettingsContext.Describe("SettingsUI", printerName));
            PrintTicketSynchronization.Apply(
                ticket, page.Id, page.WidthMm.Value, page.HeightMm.Value,
                configuration.Layout.Orientation, rasterResolution.X, rasterResolution.Y,
                configuration.Printer.Media, configuration.Printer.InputSource, page.Borderless);
            var validation = await PrintTicketSynchronization.ValidateAsync(
                ticket, message => App.WriteStartupStage("queue=" + printerName
                    + "; launch=" + session.LaunchKind + "; " + message));
            if (!validation.Validated)
                throw new InvalidOperationException("PrintTicket validation failed: " + validation.ExtendedError);
            session.UpdatePrintTicket(ticket);
            if (session.LaunchKind != SettingsLaunchKind.UserDefaultPrintTicket) return;
            try
            {
                await PrinterSystemDefaultsService.SetLegacyUserDefaultsAsync(
                    printerName, page.Id, page.WidthMm.Value, page.HeightMm.Value,
                    configuration.Layout.Orientation,
                    rasterResolution.X, rasterResolution.Y, page.Borderless);
                await PrinterSystemDefaultsService.VerifyAndNotifyLegacyUserDefaultsAsync(
                    printerName, page.Id, page.WidthMm.Value, page.HeightMm.Value,
                    configuration.Layout.Orientation,
                    rasterResolution.X, rasterResolution.Y, page.Borderless);
            }
            catch (Exception legacyError)
            {
                App.WriteStartupException(
                    "PSA user defaults were updated, but legacy DEVMODE synchronization failed",
                    legacyError);
                await SettingsApplyNotifications.ReportFailureAsync(printerName, legacyError);
            }
        }

        private async System.Threading.Tasks.Task UpdateInstanceAsync(PyToneRipConfiguration configuration)
        {
            if (instance == null) return;
            var registry = await PrinterInstanceStore.ReadAsync();
            var stored = FindStoredInstance(registry);
            if (stored == null) return;
            if (configuration.Connection.Kind == "network")
                PrinterInstanceStore.EnsureNetworkHostAvailable(registry, configuration.Connection.Host, stored);
            var selected = PrinterBox.SelectedItem as PrinterCapability;
            stored.ModelId = configuration.Printer.Model;
            stored.ModelName = selected?.DisplayName ?? stored.ModelName;
            stored.ConnectionKind = configuration.Connection.Kind;
            stored.Host = configuration.Connection.Host;
            stored.Port = configuration.Connection.Port;
            stored.UsbDeviceId = configuration.Connection.UsbDeviceId;
            stored.UsbPort = configuration.Connection.UsbPort;
            stored.PhysicalQueueName = configuration.Connection.PhysicalQueueName;
            stored.PhysicalQueueDriver = configuration.Connection.PhysicalQueueDriver;
            stored.Configured = true;
            stored.CalibrationMode = configuration.Calibration?.Enabled == true;
            await PrinterInstanceStore.WriteAsync(registry);
        }

        private static void VerifyCalibrationPersistence(
            PyToneRipConfiguration expected,
            string serialized,
            string stage)
        {
            if (expected?.Calibration?.Enabled != true) return;
            var actual = string.IsNullOrWhiteSpace(serialized)
                ? null : ConfigurationCodec.Deserialize(serialized)?.Calibration;
            if (actual?.Enabled != true
                || !string.Equals(actual.Mode, expected.Calibration.Mode,
                    StringComparison.OrdinalIgnoreCase)
                || actual.InkLimit != expected.Calibration.InkLimit)
            {
                throw new InvalidOperationException(
                    "RAW calibration was not preserved during " + stage + ".");
            }
        }

        private async System.Threading.Tasks.Task EnsureNetworkHostAvailableAsync(string host)
        {
            if (instance == null) return;
            var registry = await PrinterInstanceStore.ReadAsync();
            PrinterInstanceStore.EnsureNetworkHostAvailable(
                registry, host, FindStoredInstance(registry));
        }

        private async System.Threading.Tasks.Task ValidateWindowsQueueAsync(ConnectionSelection connection)
        {
            var model = PrinterBox.SelectedItem as PrinterCapability;
            var queues = await QueueHelperClient.ListAsync();
            if (queues.Any(queue => queue.RequiresRawDriver
                && string.Equals(queue.Name, connection.PhysicalQueueName, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException(LocalizationService.Get("Queue.RawDriverRequired"));
            if (!queues.Any(queue => queue.MatchesModel(model)
                && queue.MatchesDestination(connection.PhysicalQueueName, connection.PhysicalQueueDriver)))
                throw new InvalidOperationException(LocalizationService.Get("Queue.None"));
            var registry = await PrinterInstanceStore.ReadAsync();
            if (PrinterInstanceStore.FindPhysicalQueueConflict(
                registry, connection.PhysicalQueueName, FindStoredInstance(registry)) != null)
                throw new InvalidOperationException(LocalizationService.Format("Queue.Assigned", connection.PhysicalQueueName));
        }

        private PrinterInstanceRecord FindStoredInstance(PrinterInstanceRegistry registry)
        {
            // PrinterUri is the stable Windows identity and must be authoritative.
            var stored = registry.Instances.FirstOrDefault(item =>
                !string.IsNullOrWhiteSpace(printerUri)
                && string.Equals(item.PrinterUri, printerUri, StringComparison.OrdinalIgnoreCase));
            if (stored == null && !string.IsNullOrWhiteSpace(instance.SystemQueueId))
            {
                stored = registry.Instances.FirstOrDefault(item => string.Equals(
                    item.SystemQueueId, instance.SystemQueueId,
                    StringComparison.OrdinalIgnoreCase));
            }
            if (stored == null && !string.IsNullOrWhiteSpace(printerName))
            {
                stored = registry.Instances.FirstOrDefault(item => string.Equals(
                    item.QueueName, printerName, StringComparison.OrdinalIgnoreCase));
            }
            return stored;
        }

        private void Cancel(object sender, RoutedEventArgs args)
        {
            if (jobSettings != null) { jobSettings.Canceled?.Invoke(); return; }
            CompleteAndClose();
        }

        private PyToneRipConfiguration BuildConfiguration()
        {
            var printer = Required<PrinterCapability>(PrinterBox, "registered printer");
            var displayedMode = RequiredOption(ModeBox, "mode");
            var media = RequiredOption(MediaBox, "media");
            var mode = ResolveModeForMedia(printer, media, displayedMode)
                ?? displayedMode;
            var page = RequiredOption(PageBox, "page");
            var input = RequiredOption(InputSourceBox, "input source");
            var calibrationEnabled = CalibrationEnabledBox.IsChecked == true;
            var dither = RequiredOption(DitherBox, "dither");

            if (AllowUnsupportedPpdCombinationsBox.IsChecked != true
                && page.AllowedMedia != null && page.AllowedMedia.Count > 0
                && !page.AllowedMedia.Any(id => string.Equals(
                    id, media.Id, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException(
                    "Unsupported combination: " + page.DisplayName + " with "
                    + media.DisplayName + ". Select a compatible media type.");
            if (media.SupportedModes != null && media.SupportedModes.Count > 0 && !media.SupportedModes.Contains(mode.Id))
                throw new InvalidOperationException(media.Id + " does not support mode " + mode.Id + ".");
            if (!calibrationEnabled && string.IsNullOrWhiteSpace(Curve1Box.Text)) throw new InvalidOperationException("Curve 1 is required.");
            if (!calibrationEnabled && !string.IsNullOrWhiteSpace(Curve3Box.Text) && string.IsNullOrWhiteSpace(Curve2Box.Text))
                throw new InvalidOperationException("Curve 2 is required before Curve 3.");
            var curves = new[] { Curve1Box.Text, Curve2Box.Text, Curve3Box.Text }
                .Take(ActiveCurveCount()).Select(value => value.Trim()).ToList();
            var active = curves.Count;
            var inks = LogicalInks();
            if (inks.Count == 0) throw new InvalidOperationException("At least one logical ink is required.");
            if (!calibrationEnabled) ValidateSelectedScreenChoice(mode, inks);
            var mapping = new Dictionary<string, string>();
            foreach (var ink in inks)
            {
                if (!routes.TryGetValue(ink, out string path))
                    throw new InvalidOperationException("Select a PhysicalPath for logical ink " + ink + ".");
                mapping[ink] = path;
            }
            var useUsb = UsbRadio.IsChecked == true;
            var useWindowsQueue = WindowsQueueRadio.IsChecked == true;
            var windowsQueue = useWindowsQueue ? WindowsQueueBox.SelectedItem as WindowsQueueDescriptor : null;
            if (useWindowsQueue && (windowsQueueRefreshRunning || windowsQueue == null))
                throw new InvalidOperationException(LocalizationService.Get("Queue.Select"));
            var usbDevice = UsbDeviceBox.SelectedItem as UsbPrinterDescriptor;
#if USB_PHYSICAL_QUEUE_FALLBACK
            var usbQueue = UsbPortBox.SelectedItem as string;
            var usbTransportMode = !string.IsNullOrWhiteSpace(usbQueue) ? "windows_queue" : "usbprint";
            if (useUsb && usbTransportMode == "windows_queue"
                && (usbDevice == null || !usbDevice.QueueNames.Contains(usbQueue)))
                throw new InvalidOperationException(LocalizationService.Get("Usb.QueueMissing"));
#else
            const string usbTransportMode = "usbprint";
#endif
            if (useUsb && usbDevice == null)
                throw new InvalidOperationException(LocalizationService.Get("Usb.SelectMatchingDevice"));
            string host;
            if (!PrinterInstanceStore.TryNormalizeIpv4(HostBox.Text, out host) && !useUsb && !useWindowsQueue)
                throw new InvalidOperationException("Network host must be a valid IPv4 address.");
            var sizing = RequiredString(SizingBox, "sizing");
            var placement = RequiredString(PlacementBox, "placement");
            var isOffset = string.Equals(placement, "offset", StringComparison.OrdinalIgnoreCase);
            return new PyToneRipConfiguration
            {
                Printer = new PrinterSelection { Model = printer.Id, Mode = mode.Id, Media = media.Id, Page = page.Id, InputSource = input.Id, Direction = RequiredString(DirectionBox, "direction"), AllowUnsupportedPpdCombinations = AllowUnsupportedPpdCombinationsBox.IsChecked == true, DeviceSettings = SelectedDeviceSettings(), InkConfiguration = SelectedInkConfiguration(), RasterResolutionX = (RasterResolutionBox.SelectedItem as RasterResolutionChoice)?.X, RasterResolutionY = (RasterResolutionBox.SelectedItem as RasterResolutionChoice)?.Y },
                Profiles = new ProfileSelection
                {
                    Curves = curves,
                    Blend = GetBlendGroup(0).Take(active).ToList(),
                    SplitTone = SplitToneSwitch.IsOn,
                    Highlights = GetBlendGroup(1).Take(active).ToList(),
                    Midtones = GetBlendGroup(2).Take(active).ToList(),
                    Shadows = GetBlendGroup(3).Take(active).ToList(),
                },
                Preview = new PreviewSelection
                {
                    Enabled = PreviewEnabledBox.IsChecked == true,
                    IccPath = string.IsNullOrWhiteSpace(PreviewIccBox.Text) ? null : PreviewIccBox.Text.Trim(),
                    PaperWithOba = PreviewObaRadio.IsChecked == true,
                    IlluminantStep = (int)PreviewIlluminantSlider.Value,
                    ConditionFingerprint = !previewProfilePicked && !previewProfileRemoved ? originalConfiguration?.Preview?.ConditionFingerprint : null,
                    IccSha256 = !previewProfilePicked && !previewProfileRemoved ? originalConfiguration?.Preview?.IccSha256 : null,
                },
                Adjustments = new AdjustmentSelection { Gamma = (int)GammaSlider.Value, InkLimit = (int)InkLimitSlider.Value, Dither = SelectedDitherId(dither.Id), ProcessingBits = Processing16BitBox.IsChecked == true ? 16 : 8, RosetteLpi = SelectedScreenLpi, RosetteAngle = SelectedScreenAngle, RosetteDesign = SelectedScreenDesign, ScreenPresetId = SelectedScreenPresetId },
                Channels = new ChannelSelection { LogicalInks = inks, Routing = mapping },
                Layout = new LayoutSelection { Sizing = sizing, WidthMm = OptionalNumber(WidthBox.Text), HeightMm = OptionalNumber(HeightBox.Text), ScalePercent = string.Equals(sizing, "fit", StringComparison.OrdinalIgnoreCase) ? null : OptionalNumber(ScaleBox.Text), Orientation = RequiredString(OrientationBox, "orientation"), Placement = placement, XMm = isOffset ? OptionalNumber(XBox.Text) : null, YMm = isOffset ? OptionalNumber(YBox.Text) : null, Resampling = RequiredString(ResamplingBox, "resampling"), ApplyRipLayout = ApplyRipLayoutBox.IsChecked == true },
                Connection = new ConnectionSelection
                {
                    Kind = useWindowsQueue ? "windows_queue" : useUsb ? "usb" : "network",
                    Host = useWindowsQueue ? null : host, Port = useWindowsQueue ? 0 : PrinterInstanceStore.RawTcpPort,
                    UsbDeviceId = useWindowsQueue ? null : usbDevice?.DeviceInstanceId ?? originalConfiguration?.Connection?.UsbDeviceId ?? instance?.UsbDeviceId,
                    UsbPort = useWindowsQueue ? null : usbDevice?.PortName ?? originalConfiguration?.Connection?.UsbPort ?? instance?.UsbPort,
#if USB_PHYSICAL_QUEUE_FALLBACK
                    PhysicalQueueName = windowsQueue?.Name ?? (useUsb
                        ? usbQueue ?? originalConfiguration?.Connection?.PhysicalQueueName ?? instance?.PhysicalQueueName : null),
#else
                    PhysicalQueueName = useWindowsQueue ? windowsQueue.Name
                        : useUsb ? originalConfiguration?.Connection?.PhysicalQueueName ?? instance?.PhysicalQueueName : null,
#endif
                    PhysicalQueueDriver = windowsQueue?.DriverName,
                    UsbTransportMode = useUsb ? usbTransportMode : null,
                },
                DeliveryMode = originalConfiguration?.DeliveryMode == "strict_offline"
                    ? "strict_offline" : "online",
                Calibration = new CalibrationSelection { Enabled = calibrationEnabled, Mode = SelectedCalibrationMode(), InkLimit = (int)CalibrationInkLimitSlider.Value },
            };
        }

        private static T Required<T>(ComboBox box, string name) where T : class => box.SelectedItem as T ?? throw new InvalidOperationException("Select " + name + ".");
        private static CapabilityOption RequiredOption(ComboBox box, string name) { var option = Required<CapabilityOption>(box, name); if (!option.Enabled) throw new InvalidOperationException(option.Status + ": " + (option.BlockedReason ?? option.Id)); return option; }
        private static string RequiredString(ComboBox box, string name) =>
            (box.SelectedItem as LocalizedValue)?.Value
            ?? throw new InvalidOperationException("Select " + name + ".");
        private List<string> LogicalInks() => (LogicalInksBox?.Text ?? "").Split(',').Select(value => value.Trim()).Where(value => value.Length > 0).Distinct().ToList();
        private static bool IsValidIpv4(string value) { if (string.IsNullOrWhiteSpace(value)) return false; var parts = value.Split('.'); return parts.Length == 4 && parts.All(part => part.Length > 0 && part.All(char.IsDigit) && byte.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out byte _)); }
        private static double? OptionalNumber(string text) { if (string.IsNullOrWhiteSpace(text)) return null; if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value)) return value; throw new InvalidOperationException("Layout values must be numbers."); }
        private static string Number(double? value) => value?.ToString(CultureInfo.CurrentCulture) ?? "";
        private void GammaChanged(object sender, Windows.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs args) { if (GammaLabel != null) GammaLabel.Text = ((int)args.NewValue).ToString(CultureInfo.InvariantCulture); }
        private void InkLimitChanged(object sender, Windows.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs args) { if (InkLimitLabel != null) InkLimitLabel.Text = ((int)args.NewValue).ToString(CultureInfo.InvariantCulture); }

        private void CompleteAndClose()
        {
            activationDeferral?.Complete();
            if (session != null) Window.Current.Close();
            else if (Frame?.CanGoBack == true) Frame.GoBack();
        }
    }
}
