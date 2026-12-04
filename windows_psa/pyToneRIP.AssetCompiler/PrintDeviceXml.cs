// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using pyToneRIP.RipCore;
namespace pyToneRIP.AssetCompiler
{
    public sealed class PrintDeviceXml
    {
        private readonly PrintSchemaData data;
        public PrintDeviceXml(PrintSchemaData data) {this.data=data??throw new ArgumentNullException(nameof(data));}
        public string Pdc(IReadOnlyList<ManagedPrinterDefinition> models,bool specific=true,bool fallbackOnly=false)
        {
            if(models==null || models.Count==0 || specific && models.Count!=1) throw new ArgumentException("Invalid PDC model scope.");
            var pages=new Dictionary<string,PrintablePage>(StringComparer.Ordinal);
            foreach(var model in models) foreach(var page in model.Pages)
            {
                if(!specific && page.Borderless || !page.Implemented || fallbackOnly && page.Id!="A4") continue;
                PrintablePage existing;
                if(pages.TryGetValue(page.Id,out existing))
                {
                    if(!specific && !string.IsNullOrEmpty(page.WindowsMediaSizeName)) continue;
                    if(!data.LegacyStandardPages.ContainsKey(page.Id) && (PrintSchemaData.Round(existing.WidthPoints*25.4/72*1000)!=PrintSchemaData.Round(page.WidthPoints*25.4/72*1000) || PrintSchemaData.Round(existing.HeightPoints*25.4/72*1000)!=PrintSchemaData.Round(page.HeightPoints*25.4/72*1000))) throw new ArgumentException("Conflicting PDC dimensions for page "+page.Id);
                    if(page.PhysicalMediaSizeMm!=null && existing.PhysicalMediaSizeMm==null) pages[page.Id]=page;
                }
                else pages.Add(page.Id,page);
            }
            var lines=new List<string> {
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>","<psf2:PrintDeviceCapabilities",
                "  xmlns:psf2=\"http://schemas.microsoft.com/windows/2013/12/printing/printschemaframework2\"",
                "  xmlns:psf=\"http://schemas.microsoft.com/windows/2003/08/printing/printschemaframework\"",
                "  xmlns:psk=\""+PrintSchemaData.Keywords+"\"",
                "  xmlns:psk12=\"http://schemas.microsoft.com/windows/2013/12/printing/printschemakeywordsv12\"",
                "  xmlns:ptr=\""+PrintSchemaData.PrivateNamespace+"\"",
                "  xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\"",
                "  xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">",
                "  <psk:JobCopiesAllDocuments psf2:psftype=\"ParameterDef\" psf2:deviceProcessed=\"true\">",
                "    <psf:DataType psf2:psftype=\"Property\" xsi:type=\"xsd:QName\">xsd:integer</psf:DataType>",
                "    <psf:DefaultValue psf2:psftype=\"Property\" xsi:type=\"xsd:integer\">1</psf:DefaultValue>",
                "    <psf:MaxValue psf2:psftype=\"Property\" xsi:type=\"xsd:integer\">99</psf:MaxValue>",
                "    <psf:MinValue psf2:psftype=\"Property\" xsi:type=\"xsd:integer\">1</psf:MinValue>",
                "    <psf:Multiple psf2:psftype=\"Property\" xsi:type=\"xsd:integer\">1</psf:Multiple>",
                "    <psf:Mandatory psf2:psftype=\"Property\" xsi:type=\"xsd:QName\">psk:Unconditional</psf:Mandatory>",
                "    <psf:UnitType psf2:psftype=\"Property\" xsi:type=\"xsd:string\">copies</psf:UnitType>",
                "  </psk:JobCopiesAllDocuments>",
                "  <psk:DocumentCollate psf2:psftype=\"Feature\" psf2:deviceProcessed=\"true\">",
                "    <psk:Uncollated psf2:psftype=\"Option\" psf2:default=\"true\" />","    <psk:Collated psf2:psftype=\"Option\" />","  </psk:DocumentCollate>",
                "  <psk:PageMediaSize psf2:psftype=\"Feature\">"};
            var ordered=pages.Values.OrderBy(p=>p.Id!="A4").ThenBy(p=>p.Id,StringComparer.Ordinal).ToArray();var emitted=new HashSet<string>(StringComparer.Ordinal);
            foreach(var page in ordered)
            {
                string[] identity=data.Identity(page);string key=identity[0]+"/"+identity[1];
                if(specific && models[0].Id=="SureColorP900RIP" && !emitted.Add(key)) continue;
                string prefix=identity[0]==PrintSchemaData.Keywords?"psk":"ptr",name=prefix+":"+identity[1];
                double[] dimensions=data.WindowsMm(page);var standard=data.Standard(page);
                int w=standard?.WidthUm??PrintSchemaData.Round(dimensions[0]*1000),h=standard?.HeightUm??PrintSchemaData.Round(dimensions[1]*1000);
                lines.Add("    <"+name+" psf2:psftype=\"Option\""+(page.Id=="A4"?" psf2:default=\"true\"":"")+">");
                if(prefix=="ptr")
                {
                    double[] physical=PrintSchemaData.PhysicalMm(page);string label=PrintSchemaData.ReadableLabel(page.DisplayName,physical[0],physical[1]);
                    lines.Add("      <psk:DisplayName psf2:psftype=\"Property\" xsi:type=\"xsd:string\">"+Escape(label)+"</psk:DisplayName>");
                }
                lines.Add("      <psk12:PortraitImageableSize psf2:psftype=\"Property\" xsi:type=\"psf2:ImageableAreaType\">0,0,"+w+","+h+"</psk12:PortraitImageableSize>");
                lines.Add("      <psk:MediaSizeHeight psf2:psftype=\"ScoredProperty\" xsi:type=\"xsd:integer\">"+h+"</psk:MediaSizeHeight>");
                lines.Add("      <psk:MediaSizeWidth psf2:psftype=\"ScoredProperty\" xsi:type=\"xsd:integer\">"+w+"</psk:MediaSizeWidth>");lines.Add("    </"+name+">");
            }
            lines.Add("  </psk:PageMediaSize>");
            if(pages.Values.Any(p=>p.Borderless)) lines.AddRange(new[] {"  <psk:PageBorderless psf2:psftype=\"Feature\">","    <psk:None psf2:psftype=\"Option\" psf2:default=\"true\" />","    <psk:Borderless psf2:psftype=\"Option\" />","  </psk:PageBorderless>"});
            if(specific)
            {
                var model=models[0];string page=pages.ContainsKey("A4")?"A4":ordered[0].Id;
                var media=model.Media.Where(m=>m.Implemented).ToArray();var defaults=media.Where(m=>!model.RejectsMediaPage(m.Id,page)).ToArray();if(defaults.Length==0) defaults=media;
                string selected=Choose(defaults.Select(m=>m.Id).ToArray(),model.DefaultMedia);
                Feature(lines,"PageMediaType","Media",media.Select(m=>m.Id),selected);
                var feeds=model.Feeds.Where(f=>f.Implemented).Select(f=>f.Id).ToArray();Feature(lines,"JobInputBin","Input",feeds,Choose(feeds,model.DefaultFeed));
            }
            lines.AddRange(new[] {"  <psk:PageOrientation psf2:psftype=\"Feature\">","    <psk:Portrait psf2:psftype=\"Option\" psf2:default=\"true\" />","    <psk:Landscape psf2:psftype=\"Option\" />","  </psk:PageOrientation>","  <psk:PageResolution psf2:psftype=\"Feature\">"});
            foreach(int dpi in PrintSchemaData.RasterDpi)
            {
                string name="ptr:Dpi"+dpi+"x"+dpi;
                lines.Add("    <"+name+" psf2:psftype=\"Option\""+(dpi==600?" psf2:default=\"true\"":"")+">");
                lines.Add("      <psk:ResolutionX psf2:psftype=\"ScoredProperty\" xsi:type=\"xsd:integer\">"+dpi+"</psk:ResolutionX>");
                lines.Add("      <psk:ResolutionY psf2:psftype=\"ScoredProperty\" xsi:type=\"xsd:integer\">"+dpi+"</psk:ResolutionY>");lines.Add("    </"+name+">");
            }
            lines.AddRange(new[] {"  </psk:PageResolution>","  <psk:PageOutputColor psf2:psftype=\"Feature\">","    <psk:Color psf2:psftype=\"Option\" psf2:default=\"true\">","      <psk:DeviceBitsPerPixel psf2:psftype=\"ScoredProperty\" xsi:type=\"xsd:integer\">24</psk:DeviceBitsPerPixel>","      <psk:DriverBitsPerPixel psf2:psftype=\"ScoredProperty\" xsi:type=\"xsd:integer\">24</psk:DriverBitsPerPixel>","    </psk:Color>","  </psk:PageOutputColor>","</psf2:PrintDeviceCapabilities>"});
            return string.Join("\n",lines)+"\n";
        }
        public string Pdr(ManagedPrinterDefinition model,string locale)
        {
            var lines=new List<string> {"<?xml version=\"1.0\" encoding=\"utf-8\"?>","<root>"};var emitted=new HashSet<string>(StringComparer.Ordinal);
            foreach(var page in model.Pages)
            {
                if(!page.Implemented) continue;string label=data.LocalizedPageLabel(model,page,locale);
                var identities=new List<string[]> {data.Identity(page)};if(model.Id=="SureColorP900RIP") identities.Add(data.Identity(page,true));
                foreach(var identity in identities)
                {
                    string name=(identity[0]==PrintSchemaData.PrivateNamespace?identity[0]:identity[0].Substring(identity[0].IndexOf("://",StringComparison.Ordinal)+3))+"/"+identity[1];
                    if(emitted.Add(name)) lines.Add(Resource(name,label));
                }
            }
            foreach(var medium in model.Media.Where(m=>m.Implemented)) lines.Add(Resource(PrintSchemaData.PrivateNamespace+"/"+PrintSchemaData.PaperOption("Media",medium.Id),PrintSchemaData.DecodeLabel(PrintSchemaData.Localized(model,locale,"MediaType",medium.Id)??medium.DisplayName)));
            foreach(var feed in model.Feeds.Where(f=>f.Implemented)) lines.Add(Resource(PrintSchemaData.PrivateNamespace+"/"+PrintSchemaData.PaperOption("Input",feed.Id),PrintSchemaData.DecodeLabel(PrintSchemaData.Localized(model,locale,"InputSlot",feed.Id)??feed.DisplayName)));
            foreach(int dpi in PrintSchemaData.RasterDpi) lines.Add(Resource(PrintSchemaData.PrivateNamespace+"/Dpi"+dpi+"x"+dpi,dpi+" x "+dpi+" DPI"));
            lines.Add("</root>");return string.Join("\n",lines)+"\n";
        }
        private static void Feature(List<string> lines,string feature,string kind,IEnumerable<string> choices,string selected)
        {
            var ids=choices.ToArray();if(ids.Length==0) return;
            lines.Add("  <psk:"+feature+" psf2:psftype=\"Feature\">");
            foreach(string id in ids) lines.Add("    <ptr:"+PrintSchemaData.PaperOption(kind,id)+" psf2:psftype=\"Option\""+(id==selected?" psf2:default=\"true\"":"")+" />");
            lines.Add("  </psk:"+feature+">");
        }
        private static string Choose(string[] choices,string preferred)=>choices.FirstOrDefault(id=>string.Equals(id,preferred??"",StringComparison.OrdinalIgnoreCase))??choices.FirstOrDefault(id=>id.IndexOf("plain",StringComparison.OrdinalIgnoreCase)>=0)??choices.FirstOrDefault();
        private static string Escape(string value)=>value.Replace("&","&amp;").Replace("<","&lt;").Replace(">","&gt;");
        private static string Resource(string name,string label)=>"  <data name=\""+Escape(name)+"\"><value>"+Escape(label)+"</value></data>";
    }
}
