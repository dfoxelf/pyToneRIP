// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
namespace pyToneRIP.RipCore
{
    public sealed class PhysicalPathDefinition
    {
        public string Id {get;set;}
        public string FactoryRole {get;set;}
        public string ShortName {get;set;}
        public string DisplayName {get;set;}
        public string DefaultLogicalInk {get;set;}
        public int[] Selectors {get;set;}
        public int RawHeadOffset {get;set;}
        public int AllocationIndex {get;set;}
        public string[] MediaClasses {get;set;}=new string[0];
        public Dictionary<string,string> ConfigurationRoles {get;set;}=new Dictionary<string,string>(StringComparer.Ordinal);
        public PhysicalPath Compile(Escp2ModeParameters mode)=>new PhysicalPath {Id=Id,Selectors=(int[])Selectors.Clone(),HeadOffsetRows=mode.EffectiveHeadOffset(RawHeadOffset),AllocationIndex=AllocationIndex};
    }
    public sealed class PpdConstraint
    {
        public string FirstOption {get;set;}
        public string FirstChoice {get;set;}
        public string SecondOption {get;set;}
        public string SecondChoice {get;set;}
        public bool Rejects(IDictionary<string,string> selected)
        {string first,second;return selected.TryGetValue(FirstOption,out first) && first==FirstChoice && selected.TryGetValue(SecondOption,out second) && second==SecondChoice;}
    }
    public sealed class LocalizedPpdLabel
    {
        public string Locale {get;set;}
        public string Option {get;set;}
        public string Choice {get;set;}
        public string Label {get;set;}
    }
    public sealed class MediaPagePair {public string Media {get;set;} public string Page {get;set;}}
    public sealed class ManagedPrinterDefinition
    {
        public string Schema {get;set;}
        public int Version {get;set;}
        public string DisplayName {get;set;}
        public EpsonProtocolModel Protocol {get;set;}
        public PhysicalPathDefinition[] PhysicalPaths {get;set;}
        public PrintMode[] Modes {get;set;}
        public PrintMedia[] Media {get;set;}
        public PrintablePage[] Pages {get;set;}
        public PrintFeed[] Feeds {get;set;}
        public Dictionary<string,string> MediaAliases {get;set;}=new Dictionary<string,string>(StringComparer.Ordinal);
        public Dictionary<string,string> ModeAliases {get;set;}=new Dictionary<string,string>(StringComparer.Ordinal);
        public string[] MaintenanceActions {get;set;}
        public MediaPagePair[] NativeMediaPageOverrides {get;set;}=new MediaPagePair[0];
        public string[] PpdMediaChoices {get;set;}=new string[0];
        public string[] PpdPageChoices {get;set;}=new string[0];
        public PpdConstraint[] Constraints {get;set;}=new PpdConstraint[0];
        public LocalizedPpdLabel[] LocalizedLabels {get;set;}=new LocalizedPpdLabel[0];
        public string DefaultPage {get;set;}
        public string DefaultMedia {get;set;}
        public string DefaultFeed {get;set;}
        public string Id=>Protocol.Id;
        public PrintMode Mode(string id)
        {
            if(id!=null && ModeAliases.TryGetValue(id,out string alias)) id=alias;
            return Modes.FirstOrDefault(m=>m.Id==id)??throw new ArgumentException("Unknown printer mode: "+id);
        }
        public bool SupportsMaintenance(string action)
        {
            if(MaintenanceActions!=null) return MaintenanceActions.Contains(action,StringComparer.Ordinal);
            if(!(Protocol.BackendFamily??"").StartsWith("epson_escp2_",StringComparison.Ordinal)) return false;
            return action=="head_clean" || action=="nozzle_check" ||
                action=="test_page" && (Protocol.Profile!=null || Protocol.BackendFamily=="epson_escp2_model96");
        }
        public PrintMedia Medium(string id)
        {string mapped;string canonical=MediaAliases.TryGetValue(id,out mapped)?mapped:id;return Media.FirstOrDefault(m=>m.Id==canonical)??throw new ArgumentException("Unknown medium: "+id);}
        public PrintablePage Page(string id)=>Pages.FirstOrDefault(p=>p.Id==id)??throw new ArgumentException("Unknown page: "+id);
        public PrintFeed Feed(string id)=>Feeds.FirstOrDefault(p=>p.Id==id)??throw new ArgumentException("Unknown physical paper feed: "+id);
        public bool RejectsMediaPage(string mediaId,string pageId)
        {
            var medium=Medium(mediaId);
            if(NativeMediaPageOverrides.Any(pair=>pair.Media==medium.Id && pair.Page==pageId)) return false;
            if(!PpdMediaChoices.Contains(medium.Id,StringComparer.Ordinal) || !PpdPageChoices.Contains(pageId,StringComparer.Ordinal)) return false;
            var selected=new Dictionary<string,string>(StringComparer.Ordinal) {{"MediaType",medium.Id},{"PageSize",pageId}};
            return Constraints.Any(c=>c.Rejects(selected));
        }
        public void ValidateSelection(PrintMode mode,PrintMedia media,PrintablePage page,PrintFeed feed,bool allowUnsupportedPpd=false)
        {
            if(!mode.Implemented || !media.Implemented || !page.Implemented || !feed.Implemented) throw new ArgumentException("Selected mode, medium, page or feed is unavailable.");
            if(media.SupportedModes.Length>0 && !media.SupportedModes.Contains(mode.Id,StringComparer.Ordinal)) throw new ArgumentException("Selected medium does not support this printer mode.");
            if(!allowUnsupportedPpd && RejectsMediaPage(media.Id,page.Id)) throw new ArgumentException("PPD forbids the selected medium and page combination.");
        }
        public void Validate()
        {
            if(Schema!="pytone-rip.managed-printer" || Version!=1 || Protocol==null || string.IsNullOrWhiteSpace(Protocol.Id) || string.IsNullOrWhiteSpace(DisplayName)) throw new ArgumentException("Invalid managed printer definition.");
            Unique(PhysicalPaths?.Select(p=>p.Id));Unique(Modes?.Select(p=>p.Id));Unique(Media?.Select(p=>p.Id));Unique(Pages?.Select(p=>p.Id));Unique(Feeds?.Select(p=>p.Id));
            if(Protocol.RawHeadOffsets==null || !Protocol.RawHeadOffsets.SequenceEqual(PhysicalPaths.Select(p=>p.RawHeadOffset))) throw new ArgumentException("Model head geometry differs from physical paths.");
            foreach(var feed in Feeds)
            {
                foreach(string value in new[] {feed.Id,feed.DisplayName})
                {
                    string key=new string((value??"").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
                    if(new[] {"auto","automatic","autoselect","automaticselect","autocont","autocontinuous"}.Contains(key,StringComparer.Ordinal)) throw new ArgumentException("Automatic paper-feed choices are forbidden.");
                }
                if(feed.PathType<0 || feed.PathType>255 || feed.PathNumber<0 || feed.PathNumber>255) throw new ArgumentException("Physical paper-feed code exceeds one byte.");
            }
            foreach(var mode in Modes)
            {
                if(mode.HorizontalDpi<=0 || mode.VerticalDpi<=0 || mode.PhysicalHorizontalDpi<=0 || mode.PhysicalVerticalDpi<=0 || mode.BaseResolutionDpi<=0 || mode.VerticalPasses<=0 || mode.NozzleCount<=0 || mode.NozzleSeparation<=0 || mode.DropSizes==null || mode.DropSizes.Length==0 || double.IsNaN(mode.Density) || double.IsInfinity(mode.Density) || mode.Density<=0) throw new ArgumentException("Invalid printer mode mechanics: "+mode.Id);
                if(Protocol.Profile?.Id=="WorkForceNative" && mode.NativeRaster==null)
                    throw new ArgumentException("WorkForce mode is missing its native raster geometry: "+mode.Id);
                mode.NativeRaster?.Validate();
            }
            foreach(var path in PhysicalPaths) if(path.Selectors==null || path.Selectors.Length==0 || path.Selectors.Any(s=>s<0 || s>255) || path.Selectors.Distinct().Count()!=path.Selectors.Length) throw new ArgumentException("Invalid physical raster selector: "+path.Id);
            foreach(var page in Pages) if(page.WidthPoints<=0 || page.HeightPoints<=0 || page.PrintableWidthPoints<=0 || page.PrintableHeightPoints<=0) throw new ArgumentException("Invalid printable page: "+page.Id);
        }
        private static void Unique(IEnumerable<string> ids)
        {
            if(ids==null) throw new ArgumentException("Missing model choices.");var values=ids.ToArray();
            if(values.Length==0 || values.Any(string.IsNullOrWhiteSpace) || values.Distinct(StringComparer.Ordinal).Count()!=values.Length) throw new ArgumentException("Model choices must have unique non-empty IDs.");
        }
    }
}
