// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;

namespace pyToneRIP.RipCore
{
    public sealed class Escp2FamilyProfile
    {
        public string Id {get;set;}
        public byte[] UnitsPayload {get;set;}
        public byte[] HeadResolutionPayload {get;set;}
        public bool ModeDerivedUnits {get;set;}
        public int? DefaultPrintMethod {get;set;}
        public RemoteCommand[] RemoteExtras {get;set;}=new RemoteCommand[0];
        public bool EmitPaperPath {get;set;}=true;
        public RemoteCommand[] RemoteAfterPaperPath {get;set;}=new RemoteCommand[0];
    }
    public sealed class EpsonProtocolModel
    {
        public string Id {get;set;}
        public string CatalogPackageId {get;set;}
        public Escp2FamilyProfile Profile {get;set;}
        public int BaseSeparationDpi {get;set;}=360;
        public int UnitScale {get;set;}=5760;
        public int? CommandLevel {get;set;}
        public int LeadingFeedOffsetMils {get;set;}
        public string CommandSet {get;set;}
        public bool RasterOriginAtPageEdge {get;set;}
        public EpsonPageMargin[] PageMargins {get;set;}=new EpsonPageMargin[0];
        public int[] RawHeadOffsets {get;set;}=new int[0];
        public string BackendFamily {get;set;}
        public DeviceSetting[] DeviceSettings {get;set;}=new DeviceSetting[0];
        public InkConfiguration[] InkConfigurations {get;set;}=new InkConfiguration[0];
        public string DefaultInkConfiguration {get;set;}
    }
    public sealed class PrintMode
    {
        public string Id {get;set;}
        public string DisplayName {get;set;}
        public bool Implemented {get;set;}
        public bool OfflineValidated {get;set;}
        public string BlockedReason {get;set;}
        public string MediaClass {get;set;}
        public int[] OutputResolutionDpi {get;set;}
        public string DefaultDirection {get;set;}
        public int InternalLayoutFlags {get;set;}
        public int WeavePassGroupCount {get;set;}
        public int WeaveVariantCode {get;set;}
        public int[][] ExplicitWeaveSequence {get;set;}
        public int HorizontalDpi {get;set;}
        public int VerticalDpi {get;set;}
        public int PhysicalHorizontalDpi {get;set;}
        public int PhysicalVerticalDpi {get;set;}
        public int BaseResolutionDpi {get;set;}
        public int VerticalPasses {get;set;}
        public int NozzleCount {get;set;}
        public int NozzleSeparation {get;set;}
        public int BitDepth {get;set;}
        public int DotSize {get;set;}
        public double[] DropSizes {get;set;}
        public double Density {get;set;}
        public string OrderedMatrixId {get;set;}
        public int? PrinterWeaveMode {get;set;}
        public int? DotSizeOverride {get;set;}
        public int? PrintMethodOverride {get;set;}
        public int? AlternatePrintMethod {get;set;}
        public bool EmitLegacySMode2 {get;set;}
        public int PrintMethodPayloadLength {get;set;}=1;
        public int? PrinterWeaveVariant {get;set;}
        public WorkForceRaster NativeRaster {get;set;}
    }
    public sealed class Escp2ModeParameters
    {
        public string Id {get;set;}
        public int PhysicalHorizontalDpi {get;set;}
        public int PhysicalVerticalDpi {get;set;}
        public int PrintedHorizontalDpi {get;set;}
        public int PrintedVerticalDpi {get;set;}
        public int BaseResolutionDpi {get;set;}
        public int VerticalPasses {get;set;}
        public double Density {get;set;}
        public int InkType {get;set;}
        public int BitDepth {get;set;}
        public double[] DropSizes {get;set;}
        public string OrderedMatrixId {get;set;}
        public int NozzleCount {get;set;}=180;
        public int RawNozzleSeparation {get;set;}=2;
        public int BaseSeparationDpi {get;set;}=360;
        public int ResolutionScale {get;set;}=14400;
        public int UnitScale {get;set;}=5760;
        public int VerticalOversample {get;set;}=1;
        public int? PrinterWeaveMode {get;set;}
        public int? CommandVerticalUnits {get;set;}
        public int? CommandHorizontalUnits {get;set;}
        public int? WeaveVerticalDpi {get;set;}
        internal WorkForceRaster WorkForce {get;set;}
        public int PhysicalXDpi=>Math.Min(BaseResolutionDpi,PhysicalHorizontalDpi);
        public int HorizontalPasses=>PrintedHorizontalDpi/PhysicalXDpi;
        public int EffectiveNozzleSeparation=>Math.Max(1,checked(RawNozzleSeparation*(WeaveVerticalDpi??PhysicalVerticalDpi))/BaseSeparationDpi);
        public int Oversample=>checked(HorizontalPasses*VerticalPasses*VerticalOversample);
        public int HorizontalUnits=>CommandHorizontalUnits??PhysicalHorizontalDpi;
        public int VerticalUnits=>CommandVerticalUnits??(PhysicalVerticalDpi<BaseSeparationDpi*2 && PhysicalHorizontalDpi>=BaseSeparationDpi*2 ? BaseSeparationDpi*2:PhysicalVerticalDpi);
        public int PageManagementUnits=>VerticalUnits;
        public int HeadVerticalUnit=>PrinterWeaveMode.HasValue ? ResolutionScale/PhysicalVerticalDpi : checked(ResolutionScale*RawNozzleSeparation)/BaseSeparationDpi;
        public int HeadHorizontalUnit=>ResolutionScale/PhysicalXDpi;
        public int EffectiveHeadOffset(int rawOffset)=>checked((int)FloorDivide((long)rawOffset*(WeaveVerticalDpi??PhysicalVerticalDpi),BaseSeparationDpi));
        private static long FloorDivide(long n,int d) {long q=n/d,r=n%d;return r<0?q-1:q;}
    }
    public struct Escp2ModeSetup
    {
        public byte[] Units,Head;
        internal Escp2ModeSetup(byte[] units,byte[] head) {Units=units;Head=head;}
    }
    public static class Escp2ModeCompiler
    {
        internal static readonly HashSet<string> NativeEdgePackages=new HashSet<string>(StringComparer.Ordinal) {
            "pf--Epson_EcoTank_ET14000","pf--Epson_EcoTank_ET14100","pf--Epson_EcoTank_ET8500","pf--Epson_EcoTank_ET8550","pf--Epson_L8160","pf--Epson_L8180","pf--Epson_SureColorF500","pf--Epson_EcoTank_ET18100","pf--Epson_L18050","pf--Epson_L8050"};
        internal static bool T3100(string id)=>id=="pf--Epson_SureColorF500" || id=="pf--Epson_SureColorT5400";
        internal static bool T7200(string id)=>id=="pf--Epson_SureColorT3200" || id=="pf--Epson_SureColorT5200" || id=="pf--Epson_SureColorT7200";
        public static Escp2ModeSetup Setup(PrintMode mode,EpsonProtocolModel model)
        {
            if(mode==null || model?.Profile==null) throw new ArgumentException("A printer mode and profile are required.");
            if(mode.NativeRaster!=null) return new Escp2ModeSetup(mode.NativeRaster.Units,mode.NativeRaster.Resolution);
            string profile=model.Profile.Id;int horizontal,vertical,scale;
            if(T3100(model.CatalogPackageId))
            {
                horizontal=mode.PhysicalHorizontalDpi>=2400?2400:1200;vertical=1200;scale=horizontal;
                return Make(scale,vertical,horizontal,scale/300,scale/600);
            }
            if(profile=="ET14100") return new Escp2ModeSetup(new byte[] {1,1,1,0xb0,4},new byte[] {0xb0,4,4,(byte)(mode.DotSize==0x11?2:4)});
            if(profile=="P700RIP")
            {
                if(mode.PhysicalVerticalDpi>=1440) return new Escp2ModeSetup(new byte[] {2,2,1,0x40,0xb},new byte[] {0x40,0xb,0x10,4});
                if(mode.PhysicalHorizontalDpi>=1440) return new Escp2ModeSetup(new byte[] {2,2,1,0xa0,5},new byte[] {0xa0,5,8,2});
                return new Escp2ModeSetup(new byte[] {2,2,2,0xa0,5},new byte[] {0xa0,5,8,(byte)(mode.PhysicalHorizontalDpi>=720?2:4)});
            }
            if(profile=="ET8550" || profile=="L8050Photo" || profile=="B1100")
            {
                horizontal=Math.Max(720,Math.Max(mode.PhysicalHorizontalDpi,mode.PhysicalHorizontalDpi>=1440?2880:0));vertical=Math.Max(720,mode.PhysicalVerticalDpi);scale=Math.Max(1440,horizontal);
                return Make(scale,vertical,horizontal,scale/180,scale/(profile=="B1100"?360:Math.Min(720,mode.HorizontalDpi)));
            }
            if(T7200(model.CatalogPackageId))
            {
                horizontal=Math.Max(720,mode.PhysicalHorizontalDpi);vertical=Math.Max(720,mode.PhysicalVerticalDpi);scale=Math.Max(1440,horizontal);
                return Make(scale,vertical,horizontal,scale/mode.PhysicalVerticalDpi,scale/mode.PhysicalHorizontalDpi);
            }
            return new Escp2ModeSetup((byte[])model.Profile.UnitsPayload.Clone(),(byte[])model.Profile.HeadResolutionPayload.Clone());
        }
        public static Escp2ModeParameters Compile(PrintMode mode,EpsonProtocolModel model)
        {
            if(mode==null || model==null) throw new ArgumentNullException(nameof(mode));
            if(mode.NativeRaster!=null) return mode.NativeRaster.Compile(mode);
            string profile=model.Profile?.Id;int? cv=null,ch=null;
            bool derived=T3100(model.CatalogPackageId) || profile=="B1100" || profile=="ET14100" || T7200(model.CatalogPackageId) || profile=="P700RIP" || profile=="ET8550" || profile=="L8050Photo";
            if(derived)
            {
                byte[] units=Setup(mode,model).Units;int scale=units[3]|units[4]<<8;
                cv=scale/units[1];ch=scale/units[2];
            }
            else if(model.Profile!=null && !model.Profile.ModeDerivedUnits)
            {
                byte[] units=model.Profile.UnitsPayload;int scale=units[3]|units[4]<<8;
                if(units[1]==0 || scale==0 || scale%units[1]!=0) throw new ArgumentException("Invalid fixed ESC (U vertical unit.");
                cv=scale/units[1];
            }
            bool commandX=T3100(model.CatalogPackageId) || NativeEdgePackages.Contains(model.CatalogPackageId??"") || profile=="L8050Photo" || profile=="B1100" || profile=="ET14100";
            return new Escp2ModeParameters {
                Id=mode.Id,PhysicalHorizontalDpi=commandX?ch??throw new ArgumentException("Missing native horizontal grid."):mode.PhysicalHorizontalDpi,
                PhysicalVerticalDpi=mode.PhysicalVerticalDpi,PrintedHorizontalDpi=mode.HorizontalDpi,PrintedVerticalDpi=mode.VerticalDpi,BaseResolutionDpi=mode.BaseResolutionDpi,
                VerticalPasses=mode.VerticalPasses,Density=mode.Density,InkType=mode.DotSize,BitDepth=mode.BitDepth,DropSizes=(double[])mode.DropSizes.Clone(),OrderedMatrixId=mode.OrderedMatrixId,
                NozzleCount=mode.PrinterWeaveMode.HasValue?1:mode.NozzleCount,RawNozzleSeparation=mode.PrinterWeaveMode.HasValue?1:mode.NozzleSeparation,PrinterWeaveMode=mode.PrinterWeaveMode,
                UnitScale=model.UnitScale,BaseSeparationDpi=model.BaseSeparationDpi,CommandVerticalUnits=cv,CommandHorizontalUnits=ch,
                WeaveVerticalDpi=T3100(model.CatalogPackageId) || profile=="P700RIP" || profile=="L8050Photo" || profile=="ET8550" || profile=="ET14100" ? (int?)mode.VerticalDpi:null};
        }
        public static int PageUnits(EpsonProtocolModel model,Escp2ModeParameters mode)
        {
            var profile=model.Profile??throw new ArgumentException("A family profile is required.");
            if(mode.WorkForce!=null) return mode.WorkForce.PageUnits;
            if(T3100(model.CatalogPackageId) || T7200(model.CatalogPackageId) || profile.Id=="P700RIP" || profile.Id=="B1100" || profile.Id=="ET14100" || profile.Id=="ET8550" || profile.Id=="L8050Photo" || profile.ModeDerivedUnits) return mode.PageManagementUnits;
            int divisor=profile.UnitsPayload[0],scale=profile.UnitsPayload[3]|profile.UnitsPayload[4]<<8;
            if(divisor==0 || scale==0) throw new ArgumentException("Invalid ESC (U page unit.");
            return scale/divisor;
        }
        private static Escp2ModeSetup Make(int scale,int vertical,int horizontal,int headV,int headH)
        {
            return new Escp2ModeSetup(new byte[] {checked((byte)(scale/vertical)),checked((byte)(scale/vertical)),checked((byte)(scale/horizontal)),checked((byte)(scale&255)),checked((byte)(scale>>8))},new byte[] {checked((byte)(scale&255)),checked((byte)(scale>>8)),checked((byte)headV),checked((byte)headH)});
        }
    }
}
