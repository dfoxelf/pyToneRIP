// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace pyToneRIP.RipCore
{
    public sealed class RemoteCommand
    {
        public string Id {get;set;}
        public byte[] Payload {get;set;}=new byte[0];
    }
    public sealed class DeviceSettingChoice
    {
        public string Id {get;set;}
        public string DisplayName {get;set;}
        public string RemoteCommand {get;set;}
        public byte[] Payload {get;set;}=new byte[0];
        public bool UseAlternatePrintMethod {get;set;}
    }
    public sealed class DeviceSetting
    {
        public string Id {get;set;}
        public string DisplayName {get;set;}
        public string DefaultChoice {get;set;}
        public DeviceSettingChoice[] Choices {get;set;}=new DeviceSettingChoice[0];
        public DeviceSettingChoice Select(IDictionary<string,string> selected)
        {
            string choice;choice=selected!=null && selected.TryGetValue(Id,out choice)?choice:DefaultChoice;
            return Choices.FirstOrDefault(c=>c.Id==choice)??throw new ArgumentException("Unknown device setting choice: "+Id+"/"+choice);
        }
    }
    public sealed class InkConfiguration
    {
        public string Id {get;set;}
        public string DisplayName {get;set;}
        public string ActiveLogicalInk {get;set;}
    }
    public sealed class PrintMedia
    {
        public string Id {get;set;}
        public string DisplayName {get;set;}
        public bool Implemented {get;set;}
        public string BlockedReason {get;set;}
        public string[] SupportedModes {get;set;}=new string[0];
        public string MediaClass {get;set;}
        public string PreviewMediaClass {get;set;}
        public int? MediaCode {get;set;}
        public int? RollMediaCode {get;set;}
        public int? FeedAdjustmentCode {get;set;}
        public int? VacuumIntensityCode {get;set;}
        public int? PaperThicknessCode {get;set;}
        public int? FeedSequenceCode {get;set;}
        public int? PlatenGapCode {get;set;}
        public Dictionary<string,int> PrintMethods {get;set;}=new Dictionary<string,int>(StringComparer.Ordinal);
        public int? Code(PrintFeed feed)=>feed.MediumKind=="roll" && RollMediaCode.HasValue?RollMediaCode:MediaCode;
    }
    public sealed class NativeJobFrames
    {
        public byte[] Prefix {get;}
        public byte[] Trailer {get;}
        private NativeJobFrames(byte[] prefix,byte[] trailer) {Prefix=prefix;Trailer=trailer;}
        public static NativeJobFrames CreateModel96(EpsonProtocolModel model,PrintMode mode,PrintMedia media,PrintablePage page,PrintFeed feed,NativePageGeometry geometry,
            bool legacy360=false,bool unidirectional=false,string label="EPSONRIP",IDictionary<string,string> selected=null)
        {
            ValidateSettings(model,selected);var n=Escp2ModeCompiler.Compile(mode,model);
            if(!media.MediaCode.HasValue) throw new ArgumentException("Medium has no native media code.");
            byte[] prefix;
            using(var stream=new MemoryStream())
            {
                var w=new Writer(stream);w.Bytes(Escp2Commands.EjlExit());w.Bytes(Escp2Commands.Reset());w.Bytes(Escp2Commands.Reset());w.Bytes(Escp2Commands.EnterRemote());w.Bytes(Escp2Commands.JobStart(label));w.Remote("SN",0);
                w.Bytes(Escp2Commands.PaperPath(feed.PathType,feed.PathNumber));w.Bytes(Escp2Commands.MediaInfo(1,legacy360?0:media.MediaCode.Value,legacy360?1:Model96PaperCode(page.Id)));
                Settings(w,model,selected);if(!legacy360) RollMechanics(w,feed,page,360);
                w.Bytes(Escp2Commands.ExitRemote());w.Bytes(Escp2Commands.Extended("G",new byte[] {1}));w.Bytes(Escp2Commands.Units(n.PageManagementUnits,n.VerticalUnits,n.HorizontalUnits,n.UnitScale));
                w.Bytes(Escp2Commands.Extended("K",new byte[] {0,2}));w.Bytes(Escp2Commands.Microweave(0));w.Bytes(Escp2Commands.Direction(unidirectional));w.Bytes(Escp2Commands.DotSize(n.InkType));w.Bytes(Escp2Commands.Resolution(n.ResolutionScale,n.HeadVerticalUnit,n.HeadHorizontalUnit));
                w.Bytes(Escp2Commands.PageLength(checked((uint)geometry.Height)));w.Bytes(Escp2Commands.PageFormat(geometry.Top,geometry.Bottom));w.Bytes(Escp2Commands.Dimensions(checked((uint)geometry.Width),checked((uint)geometry.Height)));
                int method;if(legacy360) method=0x10;else if(!media.PrintMethods.TryGetValue(mode.Id,out method)) throw new ArgumentException("Medium has no print method for the selected mode.");
                w.Bytes(Escp2Commands.PrintMethod(method));prefix=stream.ToArray();
            }
            using(var stream=new MemoryStream())
            {
                var w=new Writer(stream);if(legacy360 || !feed.SuppressFormFeedAfterPage) w.Bytes(new byte[] {12});
                w.Bytes(Escp2Commands.Reset());w.Bytes(Escp2Commands.EnterRemote());w.Remote("LD");w.Remote("JE",0);w.Bytes(Escp2Commands.ExitRemote());return new NativeJobFrames(prefix,stream.ToArray());
            }
        }
        private static int Model96PaperCode(string id)
        {
            switch(id)
            {
                case "A4":case "TA4":return 0;
                case "4X6FULL":case "T4X6FULL":return 10;
                case "2L":case "T2L":return 28;
                case "A3":case "TA3":return 62;
                case "B5":return 5;
                case "L":case "TL":return 15;
                case "INDEX5":return 11;
                case "8x10":case "T8x10":return 12;
                case "4X7":case "T4X7":case "Postcard":case "TPostcard":return 99;
                case "ENV10":return 29;case "ENVC6":return 30;case "EnvDL":return 31;
                case "Letter":case "TLetter":return 1;case "Legal":return 2;case "A5":return 3;case "A6":return 4;
                default:throw new ArgumentException("No native media-size mapping for model-96 page: "+id);
            }
        }
        public static NativeJobFrames Create(EpsonProtocolModel model,PrintMode mode,PrintMedia media,PrintablePage page,PrintFeed feed,NativePageGeometry geometry,
            bool unidirectional=false,string label="EPSONRIP",IDictionary<string,string> selected=null,string inkConfiguration=null,
            bool blackOnly=false)
        {
            if(model?.Profile==null || mode==null || media==null || page==null || feed==null) throw new ArgumentException("Complete native job parameters are required.");
            ValidateSettings(model,selected);
            byte[] prefix,trailer;
            using(var stream=new MemoryStream())
            {
                var w=new Writer(stream);
                w.Bytes(Escp2Commands.EjlExit());w.Bytes(Escp2Commands.Reset());w.Bytes(Escp2Commands.Reset());w.Bytes(Escp2Commands.EnterRemote());w.Bytes(Escp2Commands.JobStart(label));w.Remote("SN",0);
                int? mediaCode=media.Code(feed);if(mediaCode.HasValue) w.Bytes(Escp2Commands.MediaInfo(1,mediaCode.Value,page.MediaSizeCode??99));
                MediaMechanics(w,media);
                string profile=model.Profile.Id,id=model.CatalogPackageId;
                if(id=="pf--Epson_SureColorT5400") T5400(w,model,feed,selected);
                else if(profile=="P700RIP") P700(w,model,page,feed,selected);
                else if(profile=="ET8550" || profile=="L8050Photo") Et8550(w,model,page,feed,selected);
                else if(id=="gp--escp2-r2880" || id=="gp--escp2-r3000") R2880(w,model,page,feed,selected);
                else
                {
                    foreach(var command in model.Profile.RemoteExtras) w.Command(command);
                    if(id=="gp--escp2-artisan1430" && feed.MediumKind=="roll") {w.Remote("US",0,0,1);w.Remote("FP",0,page.Borderless?0xb0:0,page.Borderless?0xff:0);}
                    else if(page.Borderless && (id=="gp--escp2-p50" || id=="gp--escp2-t50" || id=="gp--escp2-t60" || id=="gp--escp2-artisan1430")) {w.Remote("FP",0,0xb0,0xff);w.Remote("US",0,0,2);}
                    Settings(w,model,selected,"Save_Paper_Roll_Paper");
                    if(feed.InitializationCommands.Length>0 || model.Profile.EmitPaperPath) Feed(w,feed);
                    foreach(var command in model.Profile.RemoteAfterPaperPath) w.Command(command);
                    var save=model.DeviceSettings.FirstOrDefault(s=>s.Id=="Save_Paper_Roll_Paper");
                    if(save!=null) w.Choice(save.Select(selected));
                }
                if(id!="pf--Epson_SureColorT5400") RollMechanics(w,feed,page,model.BaseSeparationDpi);
                bool wide=EpsonPagePolicy.WideSureColor(model);
                if(model.Id=="SureColorP600" || model.Id=="SureColorP800" || model.Id=="Stylus_Photo_R3000" || wide)
                {
                    string choice=inkConfiguration??model.DefaultInkConfiguration;
                    var ink=model.InkConfigurations.FirstOrDefault(i=>i.Id==choice)??throw new ArgumentException("Printer requires a valid black ink configuration.");
                    int value=ink.ActiveLogicalInk=="PK"?0x31:ink.ActiveLogicalInk=="MK"?0x51:throw new ArgumentException("Unsupported black ink configuration.");
                    if(wide && id.EndsWith("c",StringComparison.Ordinal)) value|=8;
                    w.Remote("IK",0,value);
                }
                w.Bytes(Escp2Commands.ExitRemote());w.Bytes(Escp2Commands.Extended("G",new byte[] {1}));
                var n=Escp2ModeCompiler.Compile(mode,model);
                Escp2ModeSetup setup=default(Escp2ModeSetup);
                if(model.Profile.ModeDerivedUnits) w.Bytes(Escp2Commands.Units(n.PageManagementUnits,n.VerticalUnits,n.HorizontalUnits,n.UnitScale));
                else {setup=Escp2ModeCompiler.Setup(mode,model);w.Bytes(Escp2Commands.Extended("U",setup.Units));}
                w.Bytes(Escp2Commands.Extended("K",new byte[] {0,(byte)(blackOnly?1:2)}));w.Bytes(Escp2Commands.Microweave(mode.PrinterWeaveMode??0,mode.PrinterWeaveVariant));w.Bytes(Escp2Commands.Direction(unidirectional || mode.Id==WorkForceRaster.PhotoFineMode));
                if(mode.EmitLegacySMode2) w.Bytes(Escp2Commands.Extended("s",new byte[] {2}));
                w.Bytes(Escp2Commands.DotSize(mode.DotSizeOverride??mode.DotSize));
                if(model.Profile.ModeDerivedUnits) w.Bytes(Escp2Commands.Resolution(n.ResolutionScale,n.HeadVerticalUnit,n.HeadHorizontalUnit));
                else if(profile!="ET8550" && profile!="L8050Photo") w.Bytes(Escp2Commands.Extended("D",setup.Head));
                w.Bytes(Escp2Commands.PageLength(checked((uint)geometry.Height)));w.Bytes(Escp2Commands.PageFormat(geometry.Top,geometry.Bottom));w.Bytes(Escp2Commands.Dimensions(checked((uint)geometry.Width),checked((uint)geometry.Height)));
                if(profile=="ET8550" || profile=="L8050Photo") w.Bytes(Escp2Commands.Extended("D",setup.Head));
                int? method=PrintMethod(model,mode,media,selected);if(method.HasValue) w.Bytes(Escp2Commands.PrintMethod(method.Value,mode.PrintMethodPayloadLength));
                if(mode.NativeRaster!=null)
                {
                    int rowUnits=n.VerticalUnits/mode.VerticalDpi;
                    int remainder=mode.NativeRaster.PageOrigin(page)%rowUnits;
                    if(remainder<0) remainder+=rowUnits;
                    if(remainder!=0) w.Bytes(Escp2Commands.RelativeVertical((uint)remainder));
                }
                prefix=stream.ToArray();
            }
            using(var stream=new MemoryStream())
            {
                var w=new Writer(stream);
                if(!feed.SuppressFormFeedAfterPage) w.Bytes(new byte[] {12});
                w.Bytes(Escp2Commands.Reset());w.Bytes(Escp2Commands.EnterRemote());
                if(model.CatalogPackageId!="gp--escp2-r2880" && model.CatalogPackageId!="gp--escp2-r3000") foreach(var command in feed.DeinitializationCommands) w.Command(command);
                w.Remote("LD");w.Remote("JE",0);w.Bytes(Escp2Commands.ExitRemote());trailer=stream.ToArray();
            }
            return new NativeJobFrames(prefix,trailer);
        }
        public static int? PrintMethod(EpsonProtocolModel model,PrintMode mode,PrintMedia media,IDictionary<string,string> selected)
        {
            if(model.DeviceSettings.Any(s=>s.Select(selected).UseAlternatePrintMethod) && mode.AlternatePrintMethod.HasValue) return mode.AlternatePrintMethod;
            if(mode.PrintMethodOverride.HasValue) return mode.PrintMethodOverride;
            int value;return media.PrintMethods.TryGetValue(mode.Id,out value)?value:model.Profile.DefaultPrintMethod;
        }
        public static byte[] UsbAbort(string modelId,string feedId)
        {
            if(!new[] {"Stylus_Photo_P50","Stylus_Photo_T50","Stylus_Photo_T60","EcoTank_ET18100","L18050","L8050"}.Contains(modelId,StringComparer.Ordinal)) return new byte[0];
            using(var stream=new MemoryStream())
            {
                var w=new Writer(stream);w.Bytes(Escp2Commands.EjlExit());w.Bytes(Escp2Commands.Reset());w.Bytes(Escp2Commands.Reset());
                if(feedId!="Roll_Paper") w.Bytes(new byte[] {12});
                w.Bytes(Escp2Commands.Reset());w.Bytes(Escp2Commands.EnterRemote());w.Remote("LD");w.Remote("JE",0);w.Bytes(Escp2Commands.ExitRemote());return stream.ToArray();
            }
        }
        public static byte[] Maintenance(string action)
        {
            using(var stream=new MemoryStream())
            {
                var w=new Writer(stream);w.Bytes(Escp2Commands.EjlExit());w.Bytes(Escp2Commands.Reset());w.Bytes(Escp2Commands.EnterRemote());
                if(action=="head_clean") w.Remote("CH",0,0);
                else if(action=="nozzle_check") {w.Remote("VI",0,0);w.Remote("NC",0,0x10);w.Remote("NC",0,0);}
                else throw new ArgumentException("Maintenance action has no firmware command: "+action);
                w.Bytes(Escp2Commands.ExitRemote());w.Bytes(new byte[] {27,0,12,27,0,27,0});return stream.ToArray();
            }
        }
        private static void ValidateSettings(EpsonProtocolModel model,IDictionary<string,string> selected)
        {
            if(selected!=null) foreach(string key in selected.Keys) if(!model.DeviceSettings.Any(s=>s.Id==key)) throw new ArgumentException("Unknown device setting: "+key);
        }
        private static void Settings(Writer w,EpsonProtocolModel model,IDictionary<string,string> selected,params string[] skip)
        {
            foreach(var setting in model.DeviceSettings)
            {
                if(skip.Contains(setting.Id,StringComparer.Ordinal)) continue;
                if(setting.Id=="Drying_Time" && (model.CatalogPackageId=="gp--escp2-r2400" || model.CatalogPackageId=="gp--escp2-r2880" || model.CatalogPackageId=="gp--escp2-artisan1430" || model.BackendFamily=="epson_escp2_model96") && (selected==null || !selected.ContainsKey(setting.Id))) continue;
                var choice=setting.Select(selected);if(!string.IsNullOrEmpty(choice.RemoteCommand)) w.Choice(choice);
            }
        }
        private static DeviceSetting Setting(EpsonProtocolModel model,string name)=>model.DeviceSettings.FirstOrDefault(s=>s.Id==name)??throw new ArgumentException("Required device setting is absent: "+name);
        private static byte[] Payload(EpsonProtocolModel model,string name,IDictionary<string,string> selected)=>Setting(model,name).Select(selected).Payload;
        private static void Feed(Writer w,PrintFeed feed) {if(feed.InitializationCommands.Length>0) foreach(var c in feed.InitializationCommands) w.Command(c);else w.Bytes(Escp2Commands.PaperPath(feed.PathType,feed.PathNumber));}
        private static void MediaMechanics(Writer w,PrintMedia media)
        {
            if(media.FeedAdjustmentCode.HasValue) w.Remote("SN",0,4,media.FeedAdjustmentCode.Value);
            if(media.VacuumIntensityCode.HasValue) w.Remote("SN",0,5,media.VacuumIntensityCode.Value);
            if(media.PaperThicknessCode.HasValue) w.Remote("PH",0,media.PaperThicknessCode.Value);
            if(media.FeedSequenceCode.HasValue) w.Remote("SN",0,0,media.FeedSequenceCode.Value);
            if(media.PlatenGapCode.HasValue) w.Remote("US",0,1,media.PlatenGapCode.Value);
        }
        private static void RollMechanics(Writer w,PrintFeed feed,PrintablePage page,int baseDpi)
        {
            if(feed.CutterEdgeTrimMode!=null && !feed.InitializationCommands.Any(c=>c.Id=="SN" && c.Payload.Length>=2 && c.Payload[0]==0 && c.Payload[1]==0x84))
            {
                int value=feed.CutterEdgeTrimMode=="standard"?0:feed.CutterEdgeTrimMode=="single_edge"?1:feed.CutterEdgeTrimMode=="double_edge"?2:throw new ArgumentException("Unsupported cutter edge trim mode.");w.Remote("SN",0,0x84,value);
            }
            if(feed.RollCutMode=="none") return;
            if(feed.MediumKind!="roll" || baseDpi<360 || baseDpi%360!=0) throw new ArgumentException("Roll cutting requires a roll feed and base separation divisible by 360 DPI.");
            int operation=feed.RollCutMode=="cut_each_page"?0:feed.RollCutMode=="cut_last_page"?2:throw new ArgumentException("Unsupported roll cut mode.");
            uint height=checked((uint)Math.Round(page.HeightPoints*5/(baseDpi/360),MidpointRounding.ToEven));
            w.Remote("CO",0,0,1,0,0,0,0,0);w.Remote("CO",0,0,operation,0,(int)(height&255),(int)((height>>8)&255),(int)((height>>16)&255),(int)(height>>24));
        }
        private static void T5400(Writer w,EpsonProtocolModel model,PrintFeed feed,IDictionary<string,string> selected)
        {
            if(feed.MediumKind=="roll") w.Remote("AC",0,feed.RollCutMode=="none"?0:1);
            w.Bytes(Escp2Commands.PaperPath(feed.PathType,feed.PathNumber));Settings(w,model,selected,"Save_Paper_Roll_Paper");w.Remote("EX",0,0,0,0,0x14,0);w.Choice(Setting(model,"Save_Paper_Roll_Paper").Select(selected));
        }
        private static void P700(Writer w,EpsonProtocolModel model,PrintablePage page,PrintFeed feed,IDictionary<string,string> selected)
        {
            byte[] platen=Payload(model,"Platen_Gap",selected);
            w.Remote("DP",0,0);w.Remote("US",0,0,page.Borderless && feed.MediumKind!="roll"?2:1);w.Bytes(Escp2Commands.Remote("US",platen));w.Remote("US",0,2,0);
            w.Remote("FP",0,page.Borderless?0xb0:0,page.Borderless?0xff:0);w.Remote("EX",0,0,0,0,5,feed.MediumKind=="roll"?1:0);Feed(w,feed);
            w.Bytes(Escp2Commands.Remote("DR",Payload(model,"Drying_Time",selected)));
            var drying=Setting(model,"Page_Drying_Time");if(drying.Select(selected).Id!=drying.DefaultChoice) w.Bytes(Escp2Commands.Remote("DR",drying.Select(selected).Payload));
            w.Bytes(Escp2Commands.Remote("PH",Payload(model,"Paper_Thickness",selected)));
            var save=model.DeviceSettings.FirstOrDefault(s=>s.Id=="Save_Paper_Roll_Paper");w.Bytes(Escp2Commands.Remote("AC",save!=null?save.Select(selected).Payload:new byte[] {0,0x40}));w.Bytes(Escp2Commands.Remote("US",platen));
        }
        private static void Et8550(Writer w,EpsonProtocolModel model,PrintablePage page,PrintFeed feed,IDictionary<string,string> selected)
        {
            w.Remote("DP",0,0);bool borderless=page.Borderless && !(model.Profile.Id=="L8050Photo" && feed.MediumKind=="roll");
            w.Remote("US",0,0,borderless?2:1);w.Remote("US",0,1,0);w.Remote("US",0,2,0);w.Remote("FP",0,page.Borderless?0xb0:0,page.Borderless?0xff:0);
            w.Remote("EX",0,0,0,0,5,feed.MediumKind=="roll"?1:0);w.Bytes(Escp2Commands.PaperPath(feed.PathType,feed.PathNumber));Settings(w,model,selected);
        }
        private static void R2880(Writer w,EpsonProtocolModel model,PrintablePage page,PrintFeed feed,IDictionary<string,string> selected)
        {
            w.Remote("DP",0,0);w.Remote("US",0,0,page.Borderless?2:1);w.Bytes(Escp2Commands.Remote("US",Payload(model,"Platen_Gap",selected)));w.Remote("US",0,2,0);
            w.Remote("FP",0,page.Borderless?0xb0:0,page.Borderless?0xff:0);w.Remote("EX",0,0,0,0,5,feed.MediumKind=="roll"?1:0);w.Bytes(Escp2Commands.PaperPath(feed.PathType,feed.PathNumber));Settings(w,model,selected,"Platen_Gap");
        }
        private sealed class Writer
        {
            private readonly Stream output;
            internal Writer(Stream output) {this.output=output;}
            internal void Bytes(byte[] bytes)=>output.Write(bytes,0,bytes.Length);
            internal void Remote(string id,params int[] data)=>Bytes(Escp2Commands.Remote(id,data.Select(v=>checked((byte)v)).ToArray()));
            internal void Command(RemoteCommand command)=>Bytes(Escp2Commands.Remote(command.Id,command.Payload));
            internal void Choice(DeviceSettingChoice choice)=>Bytes(Escp2Commands.Remote(choice.RemoteCommand,choice.Payload));
        }
    }
}
