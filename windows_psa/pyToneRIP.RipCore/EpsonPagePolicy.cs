// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
namespace pyToneRIP.RipCore
{
    public sealed class EpsonPageMargin
    {
        public string Interleave {get;set;}
        public string MediumKind {get;set;}
        public double Left {get;set;}
        public double Right {get;set;}
        public double Top {get;set;}
        public double Bottom {get;set;}
    }
    public sealed class PrintFeed
    {
        public string Id {get;set;}
        public string DisplayName {get;set;}
        public bool Implemented {get;set;}
        public string BlockedReason {get;set;}
        public string MediumKind {get;set;}
        public int PathType {get;set;}
        public int PathNumber {get;set;}
        public string RollCutMode {get;set;}="none";
        public string CutterEdgeTrimMode {get;set;}
        public bool SuppressFormFeedAfterPage {get;set;}
        public RemoteCommand[] InitializationCommands {get;set;}=new RemoteCommand[0];
        public RemoteCommand[] DeinitializationCommands {get;set;}=new RemoteCommand[0];
    }
    public struct ImageableOrigin {public int Top,Left;public ImageableOrigin(int top,int left) {Top=top;Left=left;}}
    public static class EpsonPagePolicy
    {
        private static readonly HashSet<string> AbsolutePackages=new HashSet<string>(StringComparer.Ordinal) {
            "gp--escp2-p50","gp--escp2-t50","gp--escp2-t60","gp--escp2-r200","gp--escp2-r300","gp--escp2-r260","gp--escp2-r280","gp--escp2-r380","gp--escp2-r800","gp--escp2-r1800","gp--escp2-r1900","gp--escp2-r2000","gp--escp2-r2400","gp--escp2-r2880","gp--escp2-r3000"};
        private static readonly HashSet<string> HeadSpanPackages=new HashSet<string>(StringComparer.Ordinal) {
            "pf--Epson_EcoTank_ET2550","pf--Epson_SureColorP400","pf--Epson_SureColorP600","pf--Epson_SureColorP700_RIP","pf--Epson_SureColorP800","pf--Epson_SureColorP900_RIP","pf--Epson_SureColorF500","pf--Epson_SureColorF100","pf--Epson_SureColorT3100","pf--Epson_SureColorT3100X","pf--Epson_SureColorT5100"};
        private static bool P50(EpsonProtocolModel m)=>m.CatalogPackageId=="gp--escp2-p50" || m.CatalogPackageId=="gp--escp2-t50" || m.CatalogPackageId=="gp--escp2-t60";
        private static bool Et85(EpsonProtocolModel m)=>m.CatalogPackageId=="pf--Epson_EcoTank_ET8500" || m.CatalogPackageId=="pf--Epson_EcoTank_ET8550" || m.CatalogPackageId=="pf--Epson_L8160" || m.CatalogPackageId=="pf--Epson_L8180";
        private static bool R28(EpsonProtocolModel m)=>m.CatalogPackageId=="gp--escp2-r2880" || m.CatalogPackageId=="gp--escp2-r3000";
        internal static bool WideSureColor(EpsonProtocolModel m)=>new[] {"gp--escp2-p6000","gp--escp2-p8000","gp--escp2-p7000","gp--escp2-p9000","gp--escp2-p7000c","gp--escp2-p9000c"}.Contains(m.CatalogPackageId,StringComparer.Ordinal);
        private static bool Roll(PrintFeed feed)=>feed?.MediumKind=="roll";
        private static int Round(double n)=>checked((int)Math.Round(n,MidpointRounding.ToEven));
        private static int Floor(long n,int d) {long q=n/d,r=n%d;return checked((int)(r<0?q-1:q));}

        public static PrintablePage NativePage(EpsonProtocolModel model,PrintablePage page,PrintMode mode,PrintFeed feed,PrintablePage original)
        {
            var p=page.Clone();string profile=model.Profile?.Id;var id=model.CatalogPackageId;
            if((id=="gp--escp2-r3000" || profile=="P700RIP") && p.Borderless && Roll(feed) && original.NativeWidthMils.HasValue)
            {p.NativeWidthMils=original.NativeWidthMils+200;p.NativeHeightMils=original.NativeHeightMils+300;p.NativeBottomMils=0;return p;}
            if(profile=="ET8550" || profile=="L8050Photo")
            {
                if(Roll(feed) && original.NativeWidthMils.HasValue)
                {
                    p.NativeWidthMils=original.NativeWidthMils;p.NativeHeightMils=original.NativeHeightMils+1000;p.NativeBottomMils=original.NativeBottomMils;
                    if(profile=="L8050Photo" && p.Borderless) {p.NativeWidthMils+=200;p.NativeHeightMils+=300;p.NativeBottomMils=0;return p;}
                }
                bool rear=feed.PathType==2 && feed.PathNumber==0;
                if(p.SheetGeometryClass=="long_sheet" && !rear) throw new ArgumentException("Long sheets require the rear paper feed slot.");
                if(rear && !p.SpecialMediaSelector.HasValue)
                {
                    if(p.Borderless) throw new ArgumentException("The rear paper feed slot requires a 20 mm bottom margin; select a page with borders.");
                    p.ImageableBottom=Math.Max(p.ImageableBottom,20.0*72.0/25.4);
                    if(p.PrintableHeightPoints<=0) throw new ArgumentException("Rear slot margin exceeds the page.");
                    return p;
                }
            }
            if(model.CommandSet!="Pro" || p.SpecialMediaSelector.HasValue) return p;
            string interleave=mode.PrinterWeaveMode.HasValue?"printer":"soft",medium=Roll(feed)?"roll":"sheet";
            foreach(var margin in model.PageMargins)
                if(margin.Interleave==interleave && margin.MediumKind==medium)
                {
                    p.ImageableLeft=Math.Max(p.ImageableLeft,margin.Left);p.ImageableRight=Math.Min(p.ImageableRight,p.WidthPoints-margin.Right);
                    p.ImageableTop=Math.Min(p.ImageableTop,p.HeightPoints-margin.Top);p.ImageableBottom=Math.Max(p.ImageableBottom,margin.Bottom);
                    if(p.PrintableHeightPoints<=0 || p.PrintableWidthPoints<=0) throw new ArgumentException("Native margins exceed the page.");
                    break;
                }
            return p;
        }
        public static bool UsesAbsoluteEdges(EpsonProtocolModel model,Escp2ModeParameters mode)
        {
            if(!AbsolutePackages.Contains(model.CatalogPackageId??"") || mode.NozzleCount<=1 || mode.VerticalUnits%mode.PrintedVerticalDpi!=0) return false;
            int scale,pitch;var profile=model.Profile;
            if(profile==null || profile.ModeDerivedUnits) {scale=mode.ResolutionScale;pitch=mode.HeadVerticalUnit;}
            else if(profile.Id=="P700RIP" || profile.Id=="ET8550" || profile.Id=="L8050Photo") {scale=180;pitch=1;}
            else {scale=profile.HeadResolutionPayload[0]|profile.HeadResolutionPayload[1]<<8;pitch=profile.HeadResolutionPayload[2];}
            return (long)mode.EffectiveNozzleSeparation*scale==(long)mode.PrintedVerticalDpi*pitch;
        }
        public static ImageableOrigin Origin(EpsonProtocolModel model,PrintablePage page,Escp2ModeParameters mode,PrintFeed feed)
        {
            if(mode.WorkForce!=null)
                return new ImageableOrigin(Floor((long)mode.WorkForce.PageOrigin(page)*mode.PrintedVerticalDpi,mode.VerticalUnits),0);
            string id=model.CatalogPackageId;
            if((id=="gp--escp2-r200" || id=="gp--escp2-r300" || id=="gp--escp2-r800" || id=="gp--escp2-r2400") && !page.Borderless && !page.SpecialMediaSelector.HasValue && feed!=null && !Roll(feed)) return new ImageableOrigin(Round((page.HeightPoints-page.ImageableTop)*mode.PrintedVerticalDpi/72),0);
            int units=mode.VerticalUnits,origin;
            if(id=="pf--Epson_SureColorT5400") {origin=Round(1333*units/1000.0)+Round(120*units/1000.0);return new ImageableOrigin(Floor((long)origin*mode.PrintedVerticalDpi,units),0);}
            if(id=="pf--Epson_EcoTank_ET14000") {origin=Round(1120*units/1000.0)-1-2*units/3;return new ImageableOrigin(Floor((long)origin*mode.PrintedVerticalDpi,units),0);}
            if(id=="pf--Epson_EcoTank_ET14100")
            {
                if(Roll(feed)) return new ImageableOrigin(0,0);
                origin=Round((page.Borderless?900:1120)*units/1000.0)-1;
                return new ImageableOrigin(Floor((long)origin*mode.PrintedVerticalDpi,units)-272*mode.PrintedVerticalDpi/300,0);
            }
            if(WideSureColor(model) || id=="gp--escp2-artisan1430" && Roll(feed)) return new ImageableOrigin(0,0);
            int left=Round(page.ImageableLeft*mode.HorizontalUnits/72);
            if(page.Borderless && (P50(model) || id=="gp--escp2-artisan1430")) return new ImageableOrigin(0,38*mode.HorizontalUnits/model.BaseSeparationDpi);
            if(P50(model)) return new ImageableOrigin(Round((page.HeightPoints-page.ImageableTop)*mode.PrintedVerticalDpi/72),0);
            if(model.CommandSet=="Pro") return new ImageableOrigin(0,left);
            if(!model.RasterOriginAtPageEdge) return new ImageableOrigin(0,0);
            int top=Round((page.HeightPoints-page.ImageableTop)*mode.PrintedVerticalDpi/72);
            // P600 bordered-sheet X is relative to the printable left edge:
            // ReferenceDriver A4/A6 captures start at X=0. The raster is already
            // cropped to the imageable rectangle; adding its left margin shifts it twice.
            if(id=="pf--Epson_SureColorP600" && !page.Borderless && !page.SpecialMediaSelector.HasValue && feed!=null && !Roll(feed)) left=0;
            if(id=="pf--Epson_SureColorP900_RIP") {left=0;if(Roll(feed)) top=0;}
            return new ImageableOrigin(top,left);
        }
        public static int InitialFeedRows(EpsonProtocolModel model,Escp2ModeParameters mode,PrintablePage page,PrintFeed feed)
        {
            string id=model.CatalogPackageId,profile=model.Profile?.Id;int units=mode.VerticalUnits;
            if(Et85(model)) return Roll(feed)?0:Floor((long)(Round((page!=null && page.Borderless?900:1120)*units/1000.0)-1)*mode.PrintedVerticalDpi,units);
            if(profile=="L8050Photo")
            {
                if(Roll(feed)) return mode.PrintedVerticalDpi/360;
                if(mode.PrintedVerticalDpi==180) return page==null || !page.Borderless?201:161;
                int origin=Round((page!=null && page.Borderless?900:1120)*units/1000.0)-1-units/360;
                return Floor((long)origin*mode.PrintedVerticalDpi,units);
            }
            if(id=="gp--escp2-artisan1430" && Roll(feed)) return 0;
            if(page!=null && page.Borderless)
            {
                if(id=="gp--escp2-artisan1430") return 80*mode.PrintedVerticalDpi/model.BaseSeparationDpi;
                if(P50(model)) return checked(mode.NozzleCount*mode.RawNozzleSeparation*mode.PrintedVerticalDpi)/model.BaseSeparationDpi;
            }
            if(id=="gp--escp2-r3000" && page!=null && !page.SpecialMediaSelector.HasValue && feed!=null || id=="gp--escp2-r2880")
            {
                if(page==null || feed==null) throw new ArgumentException("Feed origin requires the page and physical feed.");
                if(Roll(feed)) return 0;
                int origin=Round((page.Borderless?900:1120)*units/1000.0)-1,stagger=Round((double)units/model.BaseSeparationDpi);
                return Round((origin-stagger)*(double)mode.PrintedVerticalDpi/units);
            }
            if(id=="pf--Epson_SureColorP900_RIP")
            {
                if(page==null || feed==null) throw new ArgumentException("Feed origin requires the page and physical feed.");
                if(Roll(feed)) return 0;
                if(page.Borderless) return Round((Round(900*units/1000.0)-1)*(double)mode.PrintedVerticalDpi/units);
            }
            if(!HeadSpanPackages.Contains(id??"")) return 0;
            return Round((mode.NozzleCount-1)*(double)mode.RawNozzleSeparation*mode.PrintedVerticalDpi/mode.BaseSeparationDpi);
        }
        private static bool ImageableBottom(EpsonProtocolModel model,PrintablePage page,PrintFeed feed)=>R28(model) ? !page.Borderless && !page.SpecialMediaSelector.HasValue:(model.CatalogPackageId??"").StartsWith("pf--",StringComparison.Ordinal) && !Roll(feed) && !page.Borderless && !page.SpecialMediaSelector.HasValue;
        private static int? TopMargin(EpsonProtocolModel model,PrintablePage page,PrintFeed feed)
        {
            string id=model.CatalogPackageId,profile=model.Profile?.Id;
            if((profile=="ET8550" || profile=="L8050Photo") && Roll(feed)) return profile=="L8050Photo" && page.Borderless?0:120;
            if((id=="pf--Epson_SureColorP700_RIP" || id=="pf--Epson_SureColorP900_RIP" || R28(model)) && Roll(feed) && (!page.Borderless || profile=="P700RIP" || id=="gp--escp2-r3000")) return page.Borderless?0:120;
            if((id=="pf--Epson_SureColorT7000" || Escp2ModeCompiler.T7200(id)) && ImageableBottom(model,page,feed)) return 120;
            return null;
        }
        public static NativePageGeometry Geometry(EpsonProtocolModel model,PrintablePage page,Escp2ModeParameters mode,PrintFeed feed)
        {
            string id=model.CatalogPackageId,profile=model.Profile?.Id;int units=Escp2ModeCompiler.PageUnits(model,mode);
            bool photo=profile=="ET8550" || profile=="P700RIP" || profile=="L8050Photo";
            var options=new PageGeometryOptions {PageUnits=units,LeadingFeedMils=R28(model)?-1000:model.CommandLevel.HasValue?model.LeadingFeedOffsetMils:0,
                UseImageableMargins=model.CommandSet=="Pro",UseImageableBottom=ImageableBottom(model,page,feed),
                BottomMarginMils=R28(model) || (id??"").StartsWith("pf--",StringComparison.Ordinal) && id!="pf--Epson_XP980series"?(int?)120:null,
                TopMarginMils=TopMargin(model,page,feed),BorderlessBottomExtensionMils=(photo || R28(model)) && !Roll(feed)?(int?)1300:null,
                BorderlessTopExtraUnit=!R28(model) && !(photo && page.NativeWidthMils.HasValue)};
            NativePageGeometry g=NativePageGeometry.Calculate(page,options);
            if(P50(model) && page.Borderless)
            {
                int span=checked(mode.NozzleCount*mode.RawNozzleSeparation*units)/model.BaseSeparationDpi;
                g.Width=(int)(page.WidthPoints*units/72);g.Height=(int)(page.HeightPoints*units/72);g.Top=-span;g.Bottom=(int)((page.HeightPoints+1)*units/72)+span;
            }
            if(id=="gp--escp2-artisan1430")
            {
                if(Roll(feed))
                {
                    var sizes=new Dictionary<int,int[]> {{0,new[]{8268,11693}},{1,new[]{8500,11000}},{3,new[]{5846,8268}},{4,new[]{4134,5827}},{10,new[]{4000,6000}},{12,new[]{8000,10000}},{15,new[]{3500,5000}},{28,new[]{5000,7000}},{61,new[]{13000,19000}},{62,new[]{11693,16535}},{64,new[]{11000,17000}}};
                    int[] size;if(!page.MediaSizeCode.HasValue || !sizes.TryGetValue(page.MediaSizeCode.Value,out size)) size=new[] {Round(page.WidthPoints*1000/72),Round(page.HeightPoints*1000/72)};
                    g.Width=Round((size[0]+(page.Borderless?200:0))*units/1000.0);g.Height=Round((size[1]+1000+(page.Borderless?300:0))*units/1000.0);
                    g.Top=page.Borderless?0:Round(120*units/1000.0);g.Bottom=page.Borderless?g.Height:Round((size[1]+880)*units/1000.0);
                }
                else if(page.Borderless)
                {
                    int extra=80*units/model.BaseSeparationDpi;g.Width=(int)(page.WidthPoints*units/72);g.Height=(int)(page.HeightPoints*units/72);g.Top=-extra;g.Bottom=(int)((page.HeightPoints+1)*units/72)+extra;
                }
            }
            return g;
        }
        public static int WeavePageHeight(EpsonProtocolModel model,PrintablePage page,Escp2ModeParameters mode,PrintFeed feed)
        {
            int height=Round((page.HeightPoints+10)*mode.PrintedVerticalDpi/72);
            if(mode.WorkForce!=null)
            {
                var native=mode.WorkForce;
                int last=Origin(model,page,mode,feed).Top+Round(page.PrintableHeightPoints*mode.PrintedVerticalDpi/72)
                    +native.ChannelOffsets.Values.Max(mode.EffectiveHeadOffset);
                int jets=native.ChannelNozzleCounts.Values.DefaultIfEmpty(mode.NozzleCount).Max();
                return Math.Max(height,checked(last+Math.Max(jets,mode.NozzleCount)*mode.EffectiveNozzleSeparation+1));
            }
            if(Escp2ModeCompiler.NativeEdgePackages.Contains(model.CatalogPackageId??""))
            {
                int top=Origin(model,page,mode,feed).Top,initial=InitialFeedRows(model,mode,page,feed);
                int last=checked(top+initial+Round(page.PrintableHeightPoints*mode.PrintedVerticalDpi/72)+model.RawHeadOffsets.Max(mode.EffectiveHeadOffset));
                return Math.Max(height+initial,checked(last+mode.NozzleCount*mode.EffectiveNozzleSeparation+1));
            }
            if(model.CatalogPackageId=="pf--Epson_SureColorT5400") height+=Round(1333*mode.PrintedVerticalDpi/1000.0)+mode.NozzleCount*mode.EffectiveNozzleSeparation;
            return height;
        }
    }
}
