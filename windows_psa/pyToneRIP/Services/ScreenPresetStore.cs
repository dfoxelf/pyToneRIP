using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Windows.Storage;
using pyToneRIP.Models;
using pyToneRIP.Shared;

namespace pyToneRIP.Services
{
    internal static class ScreenPresetStore
    {
        internal static async Task<StorageFolder> FolderAsync(string uri,string queue)
        {
            var root=await SharedApplicationStorage.Root.CreateFolderAsync("screen-presets",CreationCollisionOption.OpenIfExists);
            return await root.CreateFolderAsync(QueueIdentity.FileToken(uri,queue),CreationCollisionOption.OpenIfExists);
        }
        internal static async Task<List<ScreenPreset>> ListAsync(string uri,string queue)
        {
            var folder=await FolderAsync(uri,queue);
            await ImportLegacyAsync(folder,uri,queue);
            var result=new List<ScreenPreset>();
            foreach(var file in await folder.GetFilesAsync())
            {
                if(!file.Name.EndsWith(".json",StringComparison.OrdinalIgnoreCase))continue;
                try
                {
                    var preset=ScreenJson.Read<ScreenPreset>(await FileIO.ReadTextAsync(file));preset.Validate();
                    if(file.Name!=preset.Id+".json")throw new InvalidDataException("Screen preset identity does not match its file.");
                    result.Add(preset);
                }
                catch(Exception error){ManagerLogger.WriteException("Reading screen preset "+file.Name,error);}
            }
            return result.OrderBy(p=>p.Name,StringComparer.CurrentCultureIgnoreCase).ToList();
        }
        // Manager and model settings run in different packages. Only the
        // publisher folder is shared; preserve presets saved by older Manager builds.
        private static async Task ImportLegacyAsync(StorageFolder destination,string uri,string queue)
        {
            var local=ApplicationData.Current.LocalFolder;
            if(string.Equals(local.Path,SharedApplicationStorage.Root.Path,StringComparison.OrdinalIgnoreCase))return;
            var root=await local.TryGetItemAsync("screen-presets") as StorageFolder;
            if(root==null)return;
            var legacy=await root.TryGetItemAsync(QueueIdentity.FileToken(uri,queue)) as StorageFolder;
            if(legacy==null)return;
            foreach(var file in await legacy.GetFilesAsync())
            {
                if(!file.Name.EndsWith(".json",StringComparison.OrdinalIgnoreCase))continue;
                try
                {
                    if(await destination.TryGetItemAsync(file.Name)!=null)continue;
                    var preset=ScreenJson.Read<ScreenPreset>(await FileIO.ReadTextAsync(file));preset.Validate();
                    if(file.Name!=preset.Id+".json")throw new InvalidDataException("Screen preset identity mismatch.");
                    // A newer shared preset always wins over its original local copy.
                    await file.CopyAsync(destination,file.Name,NameCollisionOption.FailIfExists);
                }
                catch(Exception error)
                {
                    if(await destination.TryGetItemAsync(file.Name)==null)
                        ManagerLogger.WriteException("Importing screen preset "+file.Name,error);
                }
            }
        }
        internal static bool Compatible(ScreenPreset preset,PrinterCapability printer,CapabilityOption mode,IEnumerable<string> inks)
        {
            if(preset==null||printer==null||mode==null||preset.Model!=printer.Id||inks==null||!preset.Inks.SequenceEqual(inks))return false;
            var source=printer.Modes.FirstOrDefault(m=>m.Id==preset.Mode);
            var dpi=mode.RasterResolutionDpi??mode.ResolutionDpi;
            var sourceDpi=source?.RasterResolutionDpi??source?.ResolutionDpi;
            // Media-specific mode aliases are interchangeable only for the same
            // raster, drop encoding and density. Never change the printer's mode.
            return source!=null&&dpi?.Count>=2&&sourceDpi?.Count>=2
                &&preset.DpiX==dpi[0]&&preset.DpiY==dpi[1]
                &&preset.DpiX==sourceDpi[0]&&preset.DpiY==sourceDpi[1]
                &&mode.ScreenDropSizes!=null&&source.ScreenDropSizes!=null
                &&preset.Drops.SequenceEqual(mode.ScreenDropSizes)&&preset.Drops.SequenceEqual(source.ScreenDropSizes)
                &&mode.ScreenBitDepth==source.ScreenBitDepth&&mode.ScreenDensity==source.ScreenDensity;
        }
        internal static bool SameRaster(CapabilityOption left,CapabilityOption right)
        {
            var a=left?.RasterResolutionDpi??left?.ResolutionDpi;
            var b=right?.RasterResolutionDpi??right?.ResolutionDpi;
            return a?.Count>=2&&b?.Count>=2&&a[0]==b[0]&&a[1]==b[1]
                &&left.ScreenDropSizes!=null&&right.ScreenDropSizes!=null
                &&left.ScreenDropSizes.SequenceEqual(right.ScreenDropSizes)
                &&left.ScreenBitDepth==right.ScreenBitDepth&&left.ScreenDensity==right.ScreenDensity;
        }
        internal static List<CapabilityOption> EditorModes(PrinterCapability printer,string selectedId)
        {
            var result=new List<CapabilityOption>();
            // Prefer the actual configured mode as the representative of its
            // media aliases, so opening the editor cannot change its identity.
            foreach(var mode in printer.Modes.Where(m=>m.Enabled&&m.Implemented).OrderByDescending(m=>m.Id==selectedId))
                if(!result.Any(m=>m.DisplayName==mode.DisplayName&&SameRaster(m,mode)))result.Add(mode);
            return result.OrderBy(m=>printer.Modes.IndexOf(m)).ToList();
        }
        internal static async Task<ScreenPreset> ReadAsync(string uri,string queue,string id)
        {
            Guid parsed;if(!Guid.TryParseExact(id,"N",out parsed))throw new InvalidDataException("Invalid screen preset ID.");
            var folder=await FolderAsync(uri,queue);await ImportLegacyAsync(folder,uri,queue);var file=await folder.GetFileAsync(id+".json");
            var preset=ScreenJson.Read<ScreenPreset>(await FileIO.ReadTextAsync(file));preset.Validate();
            if(preset.Id!=id)throw new InvalidDataException("Screen preset identity mismatch.");return preset;
        }
    }
}
