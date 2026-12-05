// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
namespace pyToneRIP.RipCore
{
    // Typed job contract shared with the Desktop host. No CLI reconstruction
    // and no knowledge of a Python runtime, child process or executable path.
    public sealed class RipJobSettings
    {
        public ManagedPrinterDefinition Printer {get;set;}
        public string ModeId {get;set;}
        public string MediaId {get;set;}
        public string PageId {get;set;}
        public string FeedId {get;set;}
        public string[] LogicalInks {get;set;}
        public Dictionary<string,string> Routing {get;set;}
        public string InkConfiguration {get;set;}
        public Dictionary<string,string> DeviceSettings {get;set;}=new Dictionary<string,string>(StringComparer.Ordinal);
        public QuadProfile[] Profiles {get;set;}
        public int[] Blend {get;set;}
        public int[] Highlights {get;set;}
        public int[] Midtones {get;set;}
        public int[] Shadows {get;set;}
        public bool SplitTone {get;set;}
        public int Gamma {get;set;}
        public int InkLimit {get;set;}
        public int ProcessingBits {get;set;}=8;
        public string Dither {get;set;}="Ordered";
        public double RosetteLpi {get;set;}=150;
        public double RosetteAngle {get;set;}=45;
        public ScreenDesignOptions ScreenDesign {get;set;}
        public Action<string> ScreenPreparationProgress {get;set;}
        public int ScreenXOffset {get;set;}
        public int ScreenYOffset {get;set;}
        public bool Unidirectional {get;set;}
        public bool AllowUnsupportedPpd {get;set;}
        public bool Calibration {get;set;}
        public string CalibrationMode {get;set;}="rgb_selectors";
        public int CalibrationInkLimit {get;set;}=100;
        public ImageSizeRequest Layout {get;set;}=new ImageSizeRequest();
    }
    public sealed class PreparedRipPage
    {
        private readonly ManagedRipRenderer renderer;
        private readonly RasterPipeline pipeline;
        internal bool Legacy {get;}
        public PageLayout Layout {get;}
        public PrintablePage NativePage {get;}
        public int RasterWidth=>pipeline.Width;
        public int RasterHeight=>Legacy?Layout.CanvasHeight:pipeline.Height;
        internal PreparedRipPage(ManagedRipRenderer renderer,RasterPipeline pipeline,PageLayout layout,PrintablePage nativePage,bool legacy)
        {this.renderer=renderer;this.pipeline=pipeline;Layout=layout;NativePage=nativePage;Legacy=legacy;}
        public int WriteTo(Stream output,CancellationToken cancel,string label="EPSONRIP")=>renderer.Write(this,pipeline,output,cancel,label);
    }
    public sealed class ManagedRipRenderer
    {
        private readonly RipJobSettings settings;
        private CoordinatedRosetteScreens coordinatedScreens;
        private ClusteredVacScreen clusteredVac;
        public string ScreeningDetails=>clusteredVac!=null?string.Format(System.Globalization.CultureInfo.InvariantCulture,"CV&C: {0:F3} LPI; {1:F3} deg",clusteredVac.Basis.Frequency,clusteredVac.Basis.Angle):coordinatedScreens==null?null:
            (coordinatedScreens.LatticeDesignDetails==null?"":coordinatedScreens.LatticeDesignDetails+"; ")+
            string.Format(System.Globalization.CultureInfo.InvariantCulture,"{0}: {1} x {2} positions; closed primary triplet={3}; ",settings.Dither,coordinatedScreens.Width,coordinatedScreens.Height,coordinatedScreens.ClosedTriplet)+
            string.Join("; ",coordinatedScreens.Screens.Select((screen,c)=>string.Format(System.Globalization.CultureInfo.InvariantCulture,"{0}: {1:F3} LPI; {2:F3} deg; phase U={3:F6}, V={4:F6}",inks[c],screen.Frequency,screen.Angle,screen.PhaseU,screen.PhaseV)+
                (coordinatedScreens.LatticeDesignDetails==null?"":string.Format(System.Globalization.CultureInfo.InvariantCulture,"; f1=({0:F6},{1:F6}); f2=({2:F6},{3:F6}); C=[{4},{5};{6},{7}]; tonal positions={8}",screen.Ax,screen.Ay,screen.Bx,screen.By,screen.A,screen.C,screen.B,screen.D,screen.ThresholdPositions))));
        private readonly ManagedPrinterDefinition printer;
        private readonly PrintMode mode;
        private readonly PrintMedia media;
        private readonly PrintablePage page;
        private readonly PrintFeed feed;
        private readonly string[] inks;
        private readonly PhysicalPath[] paths;
        private readonly ushort[][] luts;
        private readonly DropModel drops;
        private readonly HalftoneKind algorithm;
        private readonly ThresholdMatrix matrix;
        public ManagedPrinterDefinition Printer=>printer;
        public PrintMode Mode=>mode;
        public PhysicalPath[] PhysicalPaths=>(PhysicalPath[])paths.Clone();
        public int MaximumRasterNozzles=>mode.NativeRaster?.MaximumNozzles(mode.NozzleCount,paths)
            ??(mode.PrinterWeaveMode.HasValue?1:mode.NozzleCount);
        public IReadOnlyList<string> LogicalInks=>Array.AsReadOnly(inks);
        public double DensityFactor {get;}
        public ManagedRipRenderer(RipJobSettings settings,ThresholdMatrixResources matrices=null)
        {
            this.settings=settings??throw new ArgumentNullException(nameof(settings));printer=settings.Printer??throw new ArgumentException("Printer definition is required.");
            if(settings.ProcessingBits!=8 && settings.ProcessingBits!=16) throw new ArgumentException("Processing precision must be 8 or 16 bits.");
            if(settings.LogicalInks==null || settings.LogicalInks.Length==0 || settings.LogicalInks.Any(string.IsNullOrWhiteSpace) || settings.LogicalInks.Distinct(StringComparer.Ordinal).Count()!=settings.LogicalInks.Length || settings.Routing==null || !new HashSet<string>(settings.LogicalInks,StringComparer.Ordinal).SetEquals(settings.Routing.Keys)) throw new ArgumentException("Routing must map every and only the selected logical ink.");
            mode=printer.Mode(settings.ModeId);media=printer.Medium(settings.MediaId);page=printer.Page(settings.PageId);feed=printer.Feed(settings.FeedId);
            printer.ValidateSelection(mode,media,page,feed,settings.AllowUnsupportedPpd);settings.Layout.Validate();
            InkConfiguration ink=null;
            if(printer.Protocol.InkConfigurations.Length>0)
            {
                string selected=settings.InkConfiguration??printer.Protocol.DefaultInkConfiguration;ink=printer.Protocol.InkConfigurations.FirstOrDefault(i=>i.Id==selected)??throw new ArgumentException("Unknown ink configuration.");
            }
            else if(settings.InkConfiguration!=null) throw new ArgumentException("Printer has no selectable ink configuration.");
            if(settings.DeviceSettings==null) throw new ArgumentException("Device settings must be a dictionary.");
            foreach(string name in settings.DeviceSettings.Keys) if(!printer.Protocol.DeviceSettings.Any(s=>s.Id==name)) throw new ArgumentException("Unknown device setting: "+name);
            foreach(var option in printer.Protocol.DeviceSettings) option.Select(settings.DeviceSettings);
            var routes=new Dictionary<string,string>(settings.Routing,StringComparer.Ordinal);
            inks=MigrateBlackAliases(printer,settings.LogicalInks,routes,ink);
            string[] targets=inks.Select(i=>routes[i]).ToArray();
            if(targets.Distinct(StringComparer.Ordinal).Count()!=targets.Length) throw new ArgumentException("Multiple logical inks target one physical path; mixing is disabled.");
            var native=Escp2ModeCompiler.Compile(mode,printer.Protocol);
            paths=targets.Select(id=>(printer.PhysicalPaths.FirstOrDefault(p=>p.Id==id)??throw new ArgumentException("Routing references an unavailable physical path: "+id)).Compile(native)).ToArray();
            DensityFactor=Math.Min(1.0,mode.Density);if(double.IsNaN(DensityFactor) || double.IsInfinity(DensityFactor) || DensityFactor<=0) throw new ArgumentException("Invalid mode coverage coefficient.");
            luts=new ushort[inks.Length][];
            if(settings.Calibration)
            {
                if(settings.CalibrationMode!="rgb_selectors" && settings.CalibrationMode!="per_channel" || settings.CalibrationInkLimit<0 || settings.CalibrationInkLimit>100) throw new ArgumentException("Invalid calibration mode/ink limit.");
                var lut=settings.ProcessingBits==8?QuadRuntime.CompileRaw8(settings.Gamma,settings.InkLimit,DensityFactor):QuadRuntime.CompileRaw16(settings.Gamma,settings.InkLimit,DensityFactor);
                for(int c=0;c<inks.Length;c++) luts[c]=lut;
            }
            else
            {
                if(settings.Profiles==null || settings.Profiles.Length<1 || settings.Profiles.Length>3) throw new ArgumentException("One to three QUAD profiles are required.");
                int[] blend=settings.Blend??(settings.Profiles.Length==1?new[] {100}:null);
                var runtime=new QuadRuntime(settings.Profiles,settings.SplitTone?settings.Highlights??blend:blend,settings.SplitTone?settings.Midtones??blend:blend,settings.SplitTone?settings.Shadows??blend:blend,settings.SplitTone,settings.Gamma,settings.InkLimit,DensityFactor);
                for(int c=0;c<inks.Length;c++) luts[c]=settings.ProcessingBits==8?runtime.Compile8(inks[c]):runtime.Compile16(inks[c]);
            }
            drops=new DropModel(mode.DropSizes,mode.BitDepth);algorithm=RasterPipeline.ParseAlgorithm(settings.Dither);
            var thresholdResources=matrices??new ThresholdMatrixResources();
            matrix=algorithm==HalftoneKind.HybridEvenTone
                ?thresholdResources.SelectHybridEvenTone(mode.HorizontalDpi,mode.VerticalDpi)
                :thresholdResources.Select(algorithm,mode.OrderedMatrixId);
        }
        public PreparedRipPage PreparePage(IGrayRows gray,IRgbRows rgb,double? dpiX,double? dpiY,CancellationToken cancel)
        {
            if(gray==null || gray.BitsPerSample!=settings.ProcessingBits) throw new ArgumentException("Raster precision differs from the job's selected processing precision.");
            cancel.ThrowIfCancellationRequested();
            bool imported=printer.Protocol.Profile!=null && printer.Protocol.BackendFamily!="epson_escp2_model96";
            var nativePage=imported?EpsonPagePolicy.NativePage(printer.Protocol,page,mode,feed,page):page;
            IGrayRows[] channels=null;CalibrationRows calibration=null;
            if(settings.Calibration)
            {
                calibration=settings.CalibrationMode=="per_channel" ? CalibrationRows.PerChannel(gray,inks,settings.CalibrationInkLimit,cancel):CalibrationRows.RgbSelectors(rgb??throw new ArgumentException("RGB selector calibration requires original RGB samples."),inks,settings.CalibrationInkLimit,settings.ProcessingBits,cancel);
                gray=calibration.GrayView();
            }
            var layout=PageLayout.Calculate(gray,dpiX,dpiY,nativePage,mode,settings.Layout);
            if(calibration!=null) channels=inks.Select(ink=>PageLayout.Calculate(calibration.GrayView(ink),dpiX,dpiY,nativePage,mode,settings.Layout).Rendered).ToArray();
            bool legacy=mode.Id=="360x180sw" && media.Id=="PLAIN_NORMAL" && feed.Id=="LowerFront";
            int width=legacy?layout.CanvasWidth:checked((layout.Rendered.Width+7)/8*8);
            if((algorithm==HalftoneKind.UniformRosette || algorithm==HalftoneKind.LatticeScreenSet) && coordinatedScreens==null)
                coordinatedScreens=CoordinatedRosetteScreens.Build(inks,luts,drops,mode.HorizontalDpi,mode.VerticalDpi,settings.RosetteLpi,settings.RosetteAngle,algorithm==HalftoneKind.UniformRosette,cancel,settings.ScreenPreparationProgress,settings.ScreenDesign);
            if(algorithm==HalftoneKind.Lattice2016 && coordinatedScreens==null)
                coordinatedScreens=CoordinatedRosetteScreens.Build2016(inks,luts,drops,mode.HorizontalDpi,mode.VerticalDpi,settings.RosetteLpi,settings.RosetteAngle,cancel,settings.ScreenPreparationProgress,settings.ScreenDesign);
            var pipeline=new RasterPipeline(layout.Rendered,inks,luts,Enumerable.Range(0,inks.Length).ToArray(),inks.Length,drops,algorithm,matrix,width,
                x:legacy?layout.PlacementX:0,y:legacy?layout.PlacementY:0,xOffset:checked(settings.ScreenXOffset+(legacy?0:layout.PlacementX)),yOffset:checked(settings.ScreenYOffset+(legacy?0:layout.PlacementY)),channelSources:channels,rasterDpiX:mode.HorizontalDpi,rasterDpiY:mode.VerticalDpi,rosetteLpi:settings.RosetteLpi,rosetteAngle:settings.RosetteAngle);
            if(CoordinatedRosetteScreens.IsPrecision(algorithm) && coordinatedScreens==null)
                coordinatedScreens=CoordinatedRosetteScreens.BuildPrecision(inks,luts,drops,mode.HorizontalDpi,mode.VerticalDpi,settings.RosetteLpi,settings.RosetteAngle,algorithm,settings.ScreenDesign,cancel,settings.ScreenPreparationProgress);
            pipeline.CoordinatedScreens=coordinatedScreens;
            pipeline.ScreenDesign=settings.ScreenDesign;
            if(algorithm==HalftoneKind.AmClusteredVac && clusteredVac==null)
                clusteredVac=ClusteredVacScreen.Build(mode.HorizontalDpi,mode.VerticalDpi,settings.RosetteLpi,settings.RosetteAngle,cancel);
            pipeline.ClusteredVac=clusteredVac;
            return new PreparedRipPage(this,pipeline,layout,nativePage,legacy);
        }
        internal int Write(PreparedRipPage pagePlan,RasterPipeline pipeline,Stream output,CancellationToken cancel,string label)
        {
            var rows=pipeline.ReadRows(cancel);if(pagePlan.Legacy) rows=LegacyCanvas(rows,pagePlan.Layout,mode.BitDepth,paths.Length,cancel);
            return Escp2PageWriter.Write(output,printer.Protocol,mode,media,pagePlan.NativePage,feed,rows,paths,pagePlan.RasterWidth,pagePlan.RasterHeight,
                horizontalOffset:pagePlan.Legacy?0:pagePlan.Layout.PlacementX,verticalOffset:pagePlan.Legacy?0:pagePlan.Layout.PlacementY,
                unidirectional:settings.Unidirectional,label:label,selected:settings.DeviceSettings,inkConfiguration:settings.InkConfiguration,cancel:cancel);
        }
        private static IEnumerable<PhysicalRow> LegacyCanvas(IEnumerable<PhysicalRow> rows,PageLayout layout,int bits,int pathCount,CancellationToken cancel)
        {
            var planes=new byte[pathCount][][];for(int p=0;p<pathCount;p++) {planes[p]=new byte[bits][];for(int b=0;b<bits;b++) planes[p][b]=new byte[layout.CanvasWidth/8];}
            var blank=new PhysicalRow(planes);
            for(int y=0;y<layout.PlacementY;y++) {cancel.ThrowIfCancellationRequested();yield return blank;}
            foreach(var row in rows) yield return row;
            for(int y=layout.PlacementY+layout.Rendered.Height;y<layout.CanvasHeight;y++) {cancel.ThrowIfCancellationRequested();yield return blank;}
        }
        private static string[] MigrateBlackAliases(ManagedPrinterDefinition printer,string[] selected,Dictionary<string,string> routes,InkConfiguration ink)
        {
            var aliases=new HashSet<string>(new[] {"PK","MK","PBK","BK"},StringComparer.Ordinal);if(!selected.Any(aliases.Contains)) return (string[])selected.Clone();
            var blackPaths=new HashSet<string>(printer.PhysicalPaths.Where(p=>new[] {"K","PK","MK","PBK","BK","PK/MK"}.Contains((p.ShortName??"").ToUpperInvariant(),StringComparer.Ordinal) || new[] {"k","black","photoblack","matteblack","pbk","bk"}.Contains((p.FactoryRole??"").ToLowerInvariant().Replace("_",""),StringComparer.Ordinal)).Select(p=>p.Id),StringComparer.Ordinal);
            if(blackPaths.Count>1) return (string[])selected.Clone();
            var present=selected.Where(i=>aliases.Contains(i) && routes.ContainsKey(i) && blackPaths.Contains(routes[i])).ToArray();if(present.Length==0) return (string[])selected.Clone();
            string route;if(!routes.TryGetValue("K",out route) && ink?.ActiveLogicalInk!=null) routes.TryGetValue(ink.ActiveLogicalInk,out route);
            if(route==null) route=present.Select(i=>routes[i]).FirstOrDefault(value=>!string.IsNullOrEmpty(value));
            var migrated=new List<string>();bool inserted=selected.Contains("K",StringComparer.Ordinal);
            foreach(string item in selected)
            {
                if(present.Contains(item,StringComparer.Ordinal)) {if(!inserted) {migrated.Add("K");inserted=true;}routes.Remove(item);}
                else migrated.Add(item);
            }
            if(route!=null) routes["K"]=route;return migrated.ToArray();
        }
    }
}
