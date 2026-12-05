using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.ApplicationModel.Core;
using Windows.UI.Core;
using Windows.UI.ViewManagement;
using Windows.Foundation;
using Windows.UI.Xaml;
using pyToneRIP.Models;
using pyToneRIP.Services;

namespace pyToneRIP
{
    public sealed partial class MainPage
    {
        private readonly HashSet<string> screenEditorQueues=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private string ScreenEditorTitle=>LocalizationService.Get("ScreenEditor.Title");
        private string ScreenEditorHint=>LocalizationService.Get("ScreenEditor.ManagerHelp");
        private async void OpenScreenEditor(object sender,RoutedEventArgs e)
        {
            var selected=PrinterList.SelectedItem as PrinterInstanceRecord;if(selected?.Configured!=true)return;
            string identity=selected.PrinterUri??selected.QueueName;
            if(!screenEditorQueues.Add(identity))return;
            UpdateSelectedPrinterActions();
            try
            {
                var config=ConfigurationCodec.Deserialize(await ConfigurationCodec.ReadStoredAsync(selected.PrinterUri,selected.QueueName));
                if(config?.Printer==null||config.Adjustments==null||config.Channels?.LogicalInks==null)throw new ScreenEditorUiException(LocalizationService.Get("ScreenEditor.SaveFirst"));
                var capability=(await CapabilityCatalog.LoadForModelAsync(config.Printer.Model)).Printers.First(p=>p.Id==config.Printer.Model);
                config.Printer.Mode=capability.ResolveModeId(config.Printer.Mode);
                var session=Guid.NewGuid().ToString("N");
                var managerLanguages=Windows.ApplicationModel.Resources.Core.ResourceContext.GetForCurrentView().Languages.ToArray();
                var context=new ScreenEditorContext {Session=session,PrinterUri=selected.PrinterUri,QueueName=selected.QueueName,Language=managerLanguages.FirstOrDefault()??"en-US",Configuration=ScreenJson.Read<PyToneRipConfiguration>(ScreenJson.Write(config))};
                var view=CoreApplication.CreateNewView();
                ScreenEditorPage page=null;int viewId=0;
                await view.Dispatcher.RunAsync(CoreDispatcherPriority.Normal,()=>
                {
                    Windows.ApplicationModel.Resources.Core.ResourceContext.GetForCurrentView().Languages=managerLanguages;
                    page=new ScreenEditorPage(context,capability);
                    Window.Current.Content=page;
                    var appView=ApplicationView.GetForCurrentView();appView.Title=ScreenEditorTitle+" — "+selected.QueueName;
                    appView.SetPreferredMinSize(new Size(1100,720));
                    Window.Current.Activate();viewId=appView.Id;
                });
                if(!await ApplicationViewSwitcher.TryShowAsStandaloneAsync(viewId))throw new ScreenEditorUiException(LocalizationService.Get("ScreenEditor.CannotOpen"));
                string appliedPreset=await page.Completion;
                if(!string.IsNullOrEmpty(appliedPreset))
                {
                    if(registry?.Instances.Any(p=>string.Equals(p.PrinterUri??p.QueueName,identity,StringComparison.OrdinalIgnoreCase))!=true)
                        throw new ScreenEditorUiException(LocalizationService.Get("ScreenEditor.PrinterRemoved"));
                    var preset=await ScreenPresetStore.ReadAsync(selected.PrinterUri,selected.QueueName,appliedPreset);
                    var current=ConfigurationCodec.Deserialize(await ConfigurationCodec.ReadStoredAsync(selected.PrinterUri,selected.QueueName));
                    var model=(await CapabilityCatalog.LoadForModelAsync(current.Printer.Model)).Printers.First(p=>p.Id==current.Printer.Model);
                    current.Printer.Mode=model.ResolveModeId(current.Printer.Mode);
                    var mode=model.Modes.First(m=>m.Id==current.Printer.Mode);var dpi=mode.RasterResolutionDpi??mode.ResolutionDpi;
                    if(dpi==null||dpi.Count<2||!ScreenPresetStore.Compatible(preset,model,mode,current.Channels.LogicalInks)||!current.Channels.LogicalInks.SequenceEqual(config.Channels.LogicalInks))throw new ScreenEditorUiException(LocalizationService.Get("ScreenEditor.PrinterChanged"));
                    current.Adjustments.Dither=preset.Algorithm;current.Adjustments.RosetteLpi=preset.Lpi;current.Adjustments.RosetteAngle=preset.Angle;current.Adjustments.RosetteDesign=preset.Design;current.Adjustments.ScreenPresetId=preset.Id;
                    await ConfigurationCodec.WriteStoredAsync(selected.PrinterUri,selected.QueueName,ConfigurationCodec.Serialize(current));
                    StatusText.Text=LocalizationService.Format("ScreenEditor.Applied",preset.Name);
                }

            }
            catch(Exception error){ManagerLogger.WriteException("Screen editor",error);await MessageAsync(ScreenEditorTitle,error is ScreenEditorUiException?error.Message:LocalizationService.Get("ScreenEditor.Error"));}
            finally {screenEditorQueues.Remove(identity);UpdateSelectedPrinterActions();}
        }
    }
}
