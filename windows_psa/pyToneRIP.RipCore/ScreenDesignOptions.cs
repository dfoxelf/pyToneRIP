// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
namespace pyToneRIP.RipCore
{
    public sealed class ScreenChannelOptions
    {
        public string Ink {get;set;}
        public double? Lpi {get;set;}
        public double? Angle {get;set;}
        public double PhaseU {get;set;}
        public double PhaseV {get;set;}
        public bool Primary {get;set;}
    }
    public sealed class ScreenDesignOptions
    {
        public string AngleSet {get;set;}="legacy";
        public string Center {get;set;}="auto";
        public string DotShape {get;set;}="auto";
        public string DropMode {get;set;}="variable";
        public int ToneLevels {get;set;}=4096;
        public double AngleAccuracy {get;set;}=.1;
        public double FrequencyAccuracy {get;set;}=.5;
        public double FrequencyDeviation {get;set;}=7;
        public double MinimumDotPixels {get;set;}
        public int PhaseSteps {get;set;}=4;
        public string LatticeSet {get;set;}="design";
        public string LatticeBasis {get;set;}="square";
        public int LatticeBasis11 {get;set;}=1;
        public int LatticeBasis12 {get;set;}
        public int LatticeBasis21 {get;set;}
        public int LatticeBasis22 {get;set;}=1;
        public double LatticeCutoff {get;set;}=50;
        public double LatticeMinimumLpi {get;set;}
        public double LatticeInterscreen {get;set;}=1.5;
        public double LatticeIntrascreen {get;set;}=1.2;
        public double LatticeAngleDeviation {get;set;}=10;
        public bool LatticeRequireRegular {get;set;}
        public ScreenChannelOptions[] Channels {get;set;}=new ScreenChannelOptions[0];
        public void Validate()
        {
            Choice(AngleSet,"legacy","set_1","set_2","custom");Choice(Center,"auto","dot_centered","clear_centered");
            Choice(DotShape,"auto","euclidean_round","simple_round");Choice(DropMode,"variable","fixed_max");
            Choice(LatticeSet,"design","octagon_6","square_7","diamond_6");Choice(LatticeBasis,"square","rectangular","parallelogram","custom_basis");
            if(LatticeBasis=="custom_basis" && (double)LatticeBasis11*LatticeBasis22-(double)LatticeBasis12*LatticeBasis21<=0)
                throw new ArgumentException("The custom spatial basis must have a positive determinant.");
            Range(LatticeCutoff,1,600,"Lattice visible-frequency cutoff");Range(LatticeMinimumLpi,0,600,"Lattice minimum ruling");
            Range(LatticeInterscreen,1,600,"Maximum interscreen ratio");Range(LatticeIntrascreen,1,600,"Maximum intrascreen ratio");
            Range(LatticeAngleDeviation,0,89,"Maximum deviation from an orthogonal cell");
            if(ToneLevels<256 || ToneLevels>65536)throw new ArgumentException("Screen tone levels must be between 256 and 65536.");
            if(PhaseSteps<2 || PhaseSteps>256)throw new ArgumentException("Automatic phase grid must be between 2 and 256 steps per axis.");
            Range(AngleAccuracy,1e-6,10,"Screen angle tolerance");Range(FrequencyAccuracy,1e-6,20,"Screen frequency matching tolerance");
            Range(FrequencyDeviation,.000001,25,"Screen frequency deviation");Range(MinimumDotPixels,0,16,"Minimum hybrid dot diameter");
            if(Channels==null || Channels.Any(c=>c==null || string.IsNullOrWhiteSpace(c.Ink)) || Channels.Select(c=>c.Ink).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=Channels.Length)
                throw new ArgumentException("Screen channel entries must have unique ink names.");
            foreach(var c in Channels)
            {
                if(c.Lpi.HasValue)Range(c.Lpi.Value,10,600,"Channel screen ruling");
                if(c.Angle.HasValue)Range(c.Angle.Value,0,180,"Channel screen angle");
                Range(c.PhaseU,0,1,"Channel horizontal phase");Range(c.PhaseV,0,1,"Channel vertical phase");
            }
            int primary=Channels.Count(c=>c.Primary);if(primary!=0 && primary!=3)throw new ArgumentException("Select exactly three primary screen channels, or leave all primary selections off for automatic choice.");
        }
        internal bool HasLegacyOverrides=>AngleSet!="legacy" || Center!="auto" || DotShape!="auto" || DropMode!="variable" || MinimumDotPixels!=0
            || (Channels!=null && Channels.Any(c=>c.Lpi.HasValue || c.Angle.HasValue || c.PhaseU!=0 || c.PhaseV!=0));
        internal ScreenTarget[] Resolve(string[] inks,double lpi,double baseAngle,int dpiX,int dpiY,bool legacyFamilies=false)
        {
            Validate();var result=new ScreenTarget[inks.Length];var used=new List<double>();
            for(int i=0;i<inks.Length;i++)
            {
                string ink=inks[i].ToUpperInvariant();int role=ink=="C" || (legacyFamilies && ink=="LC")?0:ink=="M" || ink=="VM" || (legacyFamilies && (ink=="LM" || ink=="VLM"))?1:ink=="Y"?2:ink=="K" || ink=="PK" || ink=="MK" || legacyFamilies?3:-1;
                double angle=role<0?double.NaN:new[]{15.0,75,0,45}[role];
                if(role>=0 && AngleSet=="set_1")angle=new[]{7.5,67.5,22.5,37.5}[role];
                if(role>=0 && AngleSet=="set_2")angle=new[]{22.5,82.5,7.5,52.5}[role];
                result[i]=new ScreenTarget {Ink=inks[i],Lpi=lpi,Angle=angle};if(!double.IsNaN(angle))used.Add(angle);
            }
            for(int i=0;i<result.Length;i++)
            {
                var t=result[i];
                if(double.IsNaN(t.Angle))
                {
                    // Bisect the largest unused angular interval for extra inks.
                    if(used.Count==0)t.Angle=45;
                    else
                    {
                        var sorted=used.OrderBy(v=>v).ToArray();double gap=-1,chosen=0;
                        for(int j=0;j<sorted.Length;j++){double next=j+1<sorted.Length?sorted[j+1]:sorted[0]+90;if(next-sorted[j]>gap){gap=next-sorted[j];chosen=(sorted[j]+next)/2;}}
                        t.Angle=chosen%90;
                    }
                    used.Add(t.Angle);
                }
                t.Angle=Mod90(t.Angle+baseAngle-45);
                var c=Channels.FirstOrDefault(v=>string.Equals(v.Ink,t.Ink,StringComparison.OrdinalIgnoreCase));
                if(c!=null){t.Lpi=c.Lpi??t.Lpi;t.Angle=c.Angle.HasValue?Mod90(c.Angle.Value):t.Angle;t.PhaseU=c.PhaseU%1;t.PhaseV=c.PhaseV%1;}
                if(t.Lpi>Math.Min(dpiX,dpiY)/4.0)throw new ArgumentException("Screen ruling for "+t.Ink+" exceeds the addressable raster DPI.");
            }
            return result;
        }
        internal static double Mod90(double value)=>(value%90+90)%90;
        private static void Choice(string value,params string[] choices){if(!choices.Contains(value))throw new ArgumentException("Unknown screen design option: "+value);}
        private static void Range(double v,double min,double max,string name){if(double.IsNaN(v) || double.IsInfinity(v) || v<min || v>max)throw new ArgumentException(name+" is outside its supported range.");}
    }
    internal sealed class ScreenTarget
    {
        internal string Ink;
        internal double Lpi,Angle,PhaseU,PhaseV;
    }
}
