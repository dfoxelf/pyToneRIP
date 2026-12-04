using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using pyToneRIP.Models;
using pyToneRIP.Services;

namespace pyToneRIP
{
    public sealed partial class PropertiesPage
    {
        private sealed class ScreenPresetChoice
        {
            public string Name {get;set;}
            internal ScreenPreset Preset;
            internal bool Retained;
            internal string Id=>Retained?"current":Preset.Id;
        }
        private bool loadingScreenPresets;
        private int screenPresetImageRevision;
        private List<ScreenPreset> availableScreenPresets;
        private string loadedScreenPresetQueue;
        private readonly Dictionary<string,string> screenPresetDrafts=new Dictionary<string,string>();
        private static bool IsPrecisionScreen(string id)=>id=="Adaptive Precision AM"||id=="Balanced Rosette AM"||id=="Rational Supercell AM"||id=="Precision Rosette AM";
        private static string PrecisionKey(string id)=>id=="Rational Supercell AM"?"RationalSupercell":id=="Precision Rosette AM"?"PrecisionRosette":id=="Adaptive Precision AM"?"AdaptivePrecision":"BalancedRosette";
        private ScreenPresetChoice SelectedScreenChoice=>ScreenPresetBox?.SelectedItem as ScreenPresetChoice;
        private ScreenPreset SelectedScreen=>SelectedScreenChoice?.Preset;
        private bool RetainCurrentScreen=>SelectedScreenChoice?.Retained==true&&CanRetainCurrentScreen();
        private string SelectedDitherId(string id)=>id;
        private double SelectedScreenLpi=>SelectedScreen?.Lpi??(RetainCurrentScreen?originalConfiguration.Adjustments.RosetteLpi:150);
        private double SelectedScreenAngle=>SelectedScreen?.Angle??(RetainCurrentScreen?originalConfiguration.Adjustments.RosetteAngle:45);
        private ScreeningSelection SelectedScreenDesign=>SelectedScreen?.Design??(RetainCurrentScreen?originalConfiguration.Adjustments.RosetteDesign:null);
        private string SelectedScreenPresetId=>SelectedScreen?.Id??(RetainCurrentScreen?originalConfiguration.Adjustments.ScreenPresetId:null);
        private string ScreenAlgorithm=>(DitherBox?.SelectedItem as CapabilityOption)?.Id;
        private string ScreenPresetState()=>(printerUri??printerName)+"|"+ScreenAlgorithm+"|"+CurrentScreenState();
        private bool CanRetainCurrentScreen()=>originalConfiguration?.Adjustments?.Dither==ScreenAlgorithm
            &&originalConfiguration?.Printer?.Model==(PrinterBox?.SelectedItem as PrinterCapability)?.Id
            &&originalConfiguration?.Printer?.Mode==CurrentScreenMode()?.Id
            &&originalConfiguration?.Channels?.LogicalInks!=null&&originalConfiguration.Channels.LogicalInks.SequenceEqual(LogicalInks());
        private void UpdateScreenPresetVisibility()
        {
            if(ScreenPresetPanel==null)return;
            if(!ScreenPreset.Algorithms.Contains(ScreenAlgorithm)){screenPresetImageRevision++;ScreenPresetImage.Source=null;ScreenPresetImagePanel.Visibility=Visibility.Collapsed;}
            ScreenPresetPanel.Visibility=ScreenPreset.Algorithms.Contains(ScreenAlgorithm)?Visibility.Visible:Visibility.Collapsed;
            ScreenPresetLabel.Text=LocalizationService.Get("ScreenEditor.SavedPresets");
            ScreenPresetBox.PlaceholderText=LocalizationService.Get("ScreenEditor.PresetPrompt");
        }
        private async void RefreshScreenInkRows()
        {
            UpdateScreenPresetVisibility();
            if(!loaded||loadingScreenPresets)return;
            try {await LoadScreenPresetChoicesAsync();}
            catch(Exception error){ManagerLogger.WriteException("Refreshing screen presets",error);}
        }
        private async Task LoadScreenPresetChoicesAsync(bool reload=false)
        {
            UpdateScreenPresetVisibility();
            if(loadingScreenPresets||ScreenPresetBox==null||DitherBox?.ItemsSource==null||string.IsNullOrWhiteSpace(printerUri)&&string.IsNullOrWhiteSpace(printerName))return;
            loadingScreenPresets=true;string state=ScreenPresetState();
            try
            {
                if(!ScreenPreset.Algorithms.Contains(ScreenAlgorithm)){ScreenPresetBox.ItemsSource=null;return;}
                var model=PrinterBox.SelectedItem as PrinterCapability;if(model==null)return;
                var mode=CurrentScreenMode();var logical=LogicalInks();string algorithm=ScreenAlgorithm;
                string queue=printerUri??printerName;
                if(availableScreenPresets==null||reload||loadedScreenPresetQueue!=queue)
                {
                    availableScreenPresets=await ScreenPresetStore.ListAsync(printerUri,printerName);
                    loadedScreenPresetQueue=queue;
                }
                if(state!=ScreenPresetState())return;
                var choices=availableScreenPresets.Where(p=>p.Algorithm==algorithm&&ScreenPresetStore.Compatible(p,model,mode,logical))
                    .Select(p=>new ScreenPresetChoice {Name=p.Name,Preset=p}).ToList();
                bool retain=CanRetainCurrentScreen();
                if(retain)choices.Add(new ScreenPresetChoice {Name=LocalizationService.Get("ScreenEditor.CurrentSettings"),Retained=true});
                string selected;
                if(!screenPresetDrafts.TryGetValue(state,out selected))selected=originalConfiguration?.Adjustments?.ScreenPresetId;
                var selectedChoice=choices.FirstOrDefault(p=>p.Id==selected);
                if(selectedChoice==null&&retain)selectedChoice=choices.FirstOrDefault(p=>p.Retained);
                ScreenPresetBox.ItemsSource=choices;ScreenPresetBox.SelectedItem=selectedChoice;
                _=UpdateScreenPresetThumbnailAsync();
                ScreenPresetHint.Text=LocalizationService.Get("ScreenEditor.PresetRequired");
                ScreenPresetHint.Visibility=choices.Count==0?Visibility.Visible:Visibility.Collapsed;
            }
            finally
            {
                loadingScreenPresets=false;
                if(state!=ScreenPresetState())await LoadScreenPresetChoicesAsync();
            }
        }
        private void ScreenPresetChanged(object sender,SelectionChangedEventArgs e)
        {
            if(loadingScreenPresets)return;
            var choice=SelectedScreenChoice;
            if(choice!=null)screenPresetDrafts[ScreenPresetState()]=choice.Id;
            _=UpdateScreenPresetThumbnailAsync();
        }
        private async Task UpdateScreenPresetThumbnailAsync()
        {
            int revision=++screenPresetImageRevision;var preset=SelectedScreen;
            ScreenPresetImage.Source=null;ScreenPresetImagePanel.Visibility=Visibility.Collapsed;
            byte[] png=ScreenPresetThumbnail.Decode(preset?.MicrostructurePng);if(png==null)return;
            try
            {
                using(var stream=new Windows.Storage.Streams.InMemoryRandomAccessStream())
                {
                    using(var writer=new Windows.Storage.Streams.DataWriter(stream.GetOutputStreamAt(0)))
                    {writer.WriteBytes(png);await writer.StoreAsync();await writer.FlushAsync();}
                    stream.Seek(0);var image=new Windows.UI.Xaml.Media.Imaging.BitmapImage {DecodePixelWidth=160};
                    await image.SetSourceAsync(stream);
                    if(revision!=screenPresetImageRevision||!ReferenceEquals(preset,SelectedScreen)||!ScreenPreset.Algorithms.Contains(ScreenAlgorithm))return;
                    ScreenPresetImage.Source=image;ScreenPresetImageLabel.Text=LocalizationService.Get("ScreenEditor.Micro");
                    ToolTipService.SetToolTip(ScreenPresetImage,preset.Name);ScreenPresetImagePanel.Visibility=Visibility.Visible;
                }
            }
            catch(Exception error){ManagerLogger.WriteException("Decoding preset microstructure",error);}
        }
        private async void ScreenPresetOpened(object sender,object e)
        {
            try {await LoadScreenPresetChoicesAsync(reload:true);}
            catch(Exception error){ManagerLogger.WriteException("Reloading screen presets",error);}
        }
        private CapabilityOption CurrentScreenMode()
        {
            var printer=PrinterBox?.SelectedItem as PrinterCapability;var mode=ModeBox?.SelectedItem as CapabilityOption;var media=MediaBox?.SelectedItem as CapabilityOption;
            return printer!=null&&mode!=null&&media!=null?ResolveModeForMedia(printer,media,mode)??mode:mode;
        }
        private string CurrentScreenState()=>CurrentScreenMode()?.Id+"|"+string.Join(",",LogicalInks());
        private void ValidateSelectedScreenChoice(CapabilityOption mode,IEnumerable<string> logical)
        {
            if(!ScreenPreset.Algorithms.Contains(ScreenAlgorithm))return;
            var preset=SelectedScreen;
            if(preset==null)
            {
                if(RetainCurrentScreen)return;
                throw new InvalidOperationException(LocalizationService.Get("ScreenEditor.PresetRequired"));
            }
            if(preset.Algorithm!=ScreenAlgorithm||!ScreenPresetStore.Compatible(preset,PrinterBox.SelectedItem as PrinterCapability,mode,logical))
                throw new InvalidOperationException(LocalizationService.Get("ScreenEditor.InvalidPreset"));
        }
    }
}
