// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using pyToneRIP.RipCore;
namespace pyToneRIP.AssetCompiler
{
    public sealed class CapabilityExporter
    {
        private readonly PrintSchemaData data;
        public CapabilityExporter(PrintSchemaData data) {this.data=data??throw new ArgumentNullException(nameof(data));}
        public Dictionary<string,object> Export(IReadOnlyList<ManagedPrinterDefinition> models)
        {
            string[] algorithms={"Hybrid EvenTone","Ordered","Adaptive Hybrid","Fast","Very Fast","AM Rosette","Hybrid AM/FM","AM Rosette / CV&C (2020)","Uniform Rosette","Lattice-Based Screen Set","Lattice-Based Screen Set / 2016","Rational Supercell AM","Precision Rosette AM","Adaptive Precision AM","Balanced Rosette AM","Blue Noise (FM)","Ostromoukhov (2001)","Zhou-Fang (2003)","Entropy-Constrained Zhou-Fang","X2Y1","Coupled ED","Coupled ED (C/M)","Dot-aware ED","Dot-aware ED (QUAD range)","EvenTone"};
            return D("schema","pytone-rip.capabilities","version",1,"printers",models.Select(Model).ToArray(),
                "adjustments",D("gamma",D("minimum",-15,"maximum",15),"ink_limit",D("minimum",-50,"maximum",50)),
                "dither",algorithms.Select(name=>Status(D("id",name,"display_name",name=="Hybrid EvenTone"?"EvenTone Hybrid":name=="Coupled ED"?"Coupled ED (C/M + LC/LM)":name=="AM Rosette"?"Raster rosette":name=="Hybrid AM/FM"?"Hybrid screen (AM/FM)":name),true,null)).ToArray(),
                "layout",D("orientations",new[] {"portrait","landscape","auto"},"resampling",new[] {"nearest","bilinear","bicubic","lanczos","mitchell"},"sizing_modes",new[] {"fit","native","scale","dimensions"},"placement_modes",new[] {"center","offset"},"directions",new[] {"bidirectional","unidirectional"}),
                "configuration",D("schema","pytone-rip.configuration","version",1));
        }
        public Dictionary<string,object> Model(ManagedPrinterDefinition model)
        {
            var result=D("id",model.Id,"display_name",model.DisplayName,"backend_family",model.Protocol.BackendFamily,
                "media_specific_modes",model.Modes.Any(mode=>(mode.MediaClass??"").StartsWith("pf:",StringComparison.Ordinal)),
                "physical_paths",model.PhysicalPaths.Select(path=>D("id",path.Id,"factory_role",path.FactoryRole,"short_name",path.ShortName,"display_name",path.DisplayName,"default_logical_ink",path.DefaultLogicalInk,"configuration_roles",path.ConfigurationRoles.Select(role=>D("configuration",role.Key,"role",role.Value)).ToArray())).ToArray(),
                "ink_configurations",model.Protocol.InkConfigurations.Select(ink=>D("id",ink.Id,"display_name",ink.DisplayName,"active_logical_ink",ink.ActiveLogicalInk)).ToArray(),
                "default_ink_configuration",model.Protocol.DefaultInkConfiguration,
                "modes",model.Modes.Select(mode=>Status(D("id",mode.Id,"display_name",mode.DisplayName,"resolution_dpi",new[] {mode.HorizontalDpi,mode.VerticalDpi},"raster_resolution_dpi",new[] {mode.HorizontalDpi,mode.VerticalDpi},"printer_resolution_dpi",new[] {mode.PhysicalHorizontalDpi,mode.PhysicalVerticalDpi},"output_resolution_dpi",mode.OutputResolutionDpi??new[] {mode.PhysicalHorizontalDpi,mode.PhysicalVerticalDpi},"screen_drop_sizes",mode.DropSizes,"screen_bit_depth",mode.BitDepth,"screen_density",mode.Density),mode.Implemented,mode.BlockedReason)).ToArray(),
                "media",model.Media.Select(media=>Status(D("id",media.Id,"display_name",media.DisplayName,"preview_media_class",media.PreviewMediaClass,"supported_modes",media.SupportedModes),media.Implemented,media.BlockedReason)).ToArray(),
                "media_aliases",model.MediaAliases,"pages",model.Pages.Select(page=>Page(model,page)).ToArray(),
                "input_sources",model.Feeds.Select(feed=>Status(D("id",feed.Id,"display_name",feed.DisplayName),feed.Implemented,feed.BlockedReason)).ToArray(),
                "device_settings",model.Protocol.DeviceSettings.Select(setting=>D("id",setting.Id,"display_name",setting.DisplayName,"default_choice",setting.DefaultChoice,"choices",setting.Choices.Select(choice=>D("id",choice.Id,"display_name",choice.DisplayName)).ToArray())).ToArray(),
                "maintenance_actions",Maintenance(model));
            if(model.ModeAliases.Count>0)
                result.Add("mode_aliases",model.ModeAliases.Select(alias=>D("id",alias.Key,"mode",alias.Value)).ToArray());
            return result;
        }
        private Dictionary<string,object> Page(ManagedPrinterDefinition model,PrintablePage page)
        {
            double[] size=data.WindowsMm(page);
            var result=Status(D("id",page.Id,"display_name",PrintSchemaData.ReadableLabel(page.DisplayName,size[0],size[1]),"width_mm",size[0],"height_mm",size[1],"preview_paper_points",new[] {page.WidthPoints,page.HeightPoints},"preview_imageable_points",Area(page),"preview_regions",Regions(model,page),"borderless",page.Borderless,
                "allowed_media",model.Media.Where(m=>m.Implemented && !model.RejectsMediaPage(m.Id,page.Id)).Select(m=>m.Id).ToArray()),page.Implemented,page.BlockedReason);
            if(!string.IsNullOrEmpty(page.WindowsMediaSizeName)) result.Add("windows_media_size_name",page.WindowsMediaSizeName);
            return result;
        }
        private static object[] Regions(ManagedPrinterDefinition model,PrintablePage page)
        {
            var result=new List<Region>();double[] baseline=Area(page);
            foreach(var feed in model.Feeds)
            {
                var rectangles=new List<Region>();
                foreach(var mode in model.Modes.Where(m=>m.Implemented))
                {
                    double[] area;
                    try {area=Area(EpsonPagePolicy.NativePage(model.Protocol,page,mode,feed,page));}
                    catch(ArgumentException) {continue;}
                    if(area.SequenceEqual(baseline)) continue;
                    var rectangle=rectangles.FirstOrDefault(r=>r.Points.SequenceEqual(area));
                    if(rectangle==null) {rectangle=new Region {Points=area};rectangles.Add(rectangle);}
                    rectangle.Modes.Add(mode.Id);
                }
                foreach(var rectangle in rectangles)
                {
                    var group=result.FirstOrDefault(r=>r.Points.SequenceEqual(rectangle.Points) && r.Modes.SequenceEqual(rectangle.Modes));
                    if(group==null) {group=rectangle;result.Add(group);}group.Feeds.Add(feed.Id);
                }
            }
            return result.Select(r=>(object)D("points",r.Points,"modes",r.Modes.ToArray(),"input_sources",r.Feeds.ToArray())).ToArray();
        }
        private static object[] Maintenance(ManagedPrinterDefinition model)
        {
            var actions=new List<object>();
            if(model.SupportsMaintenance("head_clean")) actions.Add(D("id","head_clean","display_name","Clean print head","description","Run one standard print-head cleaning cycle.","requires_paper",false,"consumes_ink",true));
            if(model.SupportsMaintenance("nozzle_check")) actions.Add(D("id","nozzle_check","display_name","Print nozzle check","description","Ask the printer firmware to print its native nozzle pattern.","requires_paper",true,"consumes_ink",false));
            if(model.SupportsMaintenance("test_page")) actions.Add(D("id","test_page","display_name","Print pyToneRIP test page","description","Print an A4 tonal test with gradients, circles and gray steps using the selected curves and print settings. Load a blank A4 sheet.","requires_paper",true,"consumes_ink",false));
            return actions.ToArray();
        }
        private static double[] Area(PrintablePage page)=>new[] {page.ImageableLeft,page.ImageableBottom,page.ImageableRight,page.ImageableTop};
        private sealed class Region {internal double[] Points;internal readonly List<string> Modes=new List<string>(),Feeds=new List<string>();}
        private static Dictionary<string,object> Status(Dictionary<string,object> value,bool implemented,string reason)
        {value.Add("implemented",implemented);value.Add("enabled",implemented);value.Add("status",implemented?"IMPLEMENTED":"NOT_IMPLEMENTED");value.Add("blocked_reason",reason);return value;}
        internal static Dictionary<string,object> D(params object[] pairs)
        {
            var result=new Dictionary<string,object>(StringComparer.Ordinal);for(int i=0;i<pairs.Length;i+=2) result.Add((string)pairs[i],pairs[i+1]);return result;
        }
    }
}
