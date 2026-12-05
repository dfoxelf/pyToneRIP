// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace pyToneRIP.RipCore
{
    public enum HalftoneKind { Ordered, AdaptiveHybrid, Fast, VeryFast, BlueNoise, Ostromoukhov, ZhouFang, EntropyZhouFang, X2Y1, CoupledED, CoupledEDCM, AmRosette=13, HybridRosette=14, UniformRosette=15, LatticeScreenSet=16, AmClusteredVac=17, RationalSupercell=18, PrecisionRosette=19, AdaptivePrecision=20, BalancedRosette=21, Lattice2016=22, DotAwareED=23, DotAwareQuadRangeED=24, EvenTone=25, HybridEvenTone=26 }

    /// <summary>Gray rows -> QTR polarity/LUT -> dither -> explicit physical routing. Restartable and bounded by row width.</summary>
    public sealed class RasterPipeline
    {
        private readonly IGrayRows gray;
        private readonly IGrayRows[] channelSources;
        private readonly string[] inks;
        private readonly ushort[][] luts;
        private readonly int[] routes;
        private readonly int pathCount,canvasWidth,x,y,xOffset,yOffset;
        private readonly DropModel drops;
        private readonly HalftoneKind algorithm;
        private readonly ThresholdMatrix matrix;
        private readonly int dpiX,dpiY;
        private readonly double rosetteLpi,rosetteAngle;
        internal CoordinatedRosetteScreens CoordinatedScreens {get;set;}
        internal ClusteredVacScreen ClusteredVac {get;set;}
        internal ScreenDesignOptions ScreenDesign {get;set;}
        public int Width=>canvasWidth;
        public int Height=>gray.Height;
        public RasterPipeline(IGrayRows grayscale,string[] inks,ushort[][] luts,int[] logicalToPhysical,
                              int physicalPathCount,DropModel drops,HalftoneKind algorithm,ThresholdMatrix matrix,
                              int canvasWidth,int x=0,int y=0,int xOffset=0,int yOffset=0,IGrayRows[] channelSources=null,int rasterDpiX=720,int rasterDpiY=720,double rosetteLpi=150,double rosetteAngle=45)
        {
            if (grayscale==null || (grayscale.BitsPerSample!=8 && grayscale.BitsPerSample!=16) || inks==null || inks.Length==0 || inks.Any(string.IsNullOrEmpty) || inks.Distinct(StringComparer.Ordinal).Count()!=inks.Length || luts==null || luts.Length!=inks.Length || drops==null) throw new ArgumentException("Invalid raster pipeline.");
            if (logicalToPhysical==null || logicalToPhysical.Length!=inks.Length || physicalPathCount<=0 || logicalToPhysical.Any(p=>p<0 || p>=physicalPathCount) || logicalToPhysical.Distinct().Count()!=logicalToPhysical.Length) throw new ArgumentException("Logical channels must route to distinct available physical paths.");
            if (canvasWidth<=0 || canvasWidth%8!=0 || x<0 || y<0 || x>canvasWidth-grayscale.Width) throw new ArgumentException("Invalid raster placement.");
            foreach (ushort[] lut in luts) if (lut==null || lut.Length!=(1<<grayscale.BitsPerSample)) throw new ArgumentException("LUT precision differs from source precision.");
            if ((IsScreen(algorithm) || algorithm==HalftoneKind.HybridEvenTone) && matrix==null) throw new ArgumentException("Screen matrix is required.");
            dpiX=rasterDpiX;dpiY=rasterDpiY;this.rosetteLpi=rosetteLpi;this.rosetteAngle=rosetteAngle;
            if (!Enum.IsDefined(typeof(HalftoneKind),algorithm)) throw new ArgumentException("Unknown halftone algorithm.");
            gray=grayscale;this.inks=(string[])inks.Clone();this.luts=luts.Select(lut=>(ushort[])lut.Clone()).ToArray();
            routes=(int[])logicalToPhysical.Clone();pathCount=physicalPathCount;this.drops=drops;this.algorithm=algorithm;this.matrix=matrix;
            this.canvasWidth=canvasWidth;this.x=x;this.y=y;this.xOffset=xOffset;this.yOffset=yOffset;
            if(channelSources!=null && (channelSources.Length!=inks.Length || channelSources.Any(source=>source==null || source.Width!=gray.Width || source.Height!=gray.Height || source.BitsPerSample!=gray.BitsPerSample))) throw new ArgumentException("Per-channel sources must share geometry and precision.");
            this.channelSources=channelSources==null ? Enumerable.Repeat(gray,inks.Length).ToArray():(IGrayRows[])channelSources.Clone();
        }

        public IEnumerable<PhysicalRow> ReadRows(CancellationToken cancellation=default(CancellationToken))
        {
            bool shared=channelSources.All(source=>ReferenceEquals(source,channelSources[0]));
            var codes=channelSources.Select(source=>(IGrayRows)new InvertedGrayRows(source)).ToArray();
            AdaptiveDither adaptive=null;
            EvenToneDither evenTone=null;
            var screens=new ScreenDither[inks.Length];
            var rosettes=new AmRosetteDither[inks.Length];
            var variable=new VariableDither[inks.Length];
            var highpass=new GaussianHighPass[inks.Length];
            if(ScreenDesign!=null && (algorithm==HalftoneKind.AmRosette || algorithm==HalftoneKind.HybridRosette))ScreenDesign.Validate();
            if (algorithm==HalftoneKind.CoupledED || algorithm==HalftoneKind.CoupledEDCM || algorithm==HalftoneKind.DotAwareED || algorithm==HalftoneKind.DotAwareQuadRangeED)
                adaptive=new AdaptiveDither(inks,drops,gray.Width,canvasWidth,x,y,randomSeed:0x5EED1234,coupleLightInks:algorithm==HalftoneKind.CoupledED,scanYOffset:yOffset,dotAware:algorithm==HalftoneKind.DotAwareED,quadRangeAware:algorithm==HalftoneKind.DotAwareQuadRangeED);
            else if (algorithm==HalftoneKind.EvenTone || algorithm==HalftoneKind.HybridEvenTone)
                evenTone=new EvenToneDither(drops,inks.Length,gray.Width,canvasWidth,x,x+xOffset,y+yOffset,dpiX,dpiY,
                    algorithm==HalftoneKind.HybridEvenTone?matrix:null);
            else if ((algorithm==HalftoneKind.AmRosette || algorithm==HalftoneKind.HybridRosette))
            {
                var targets=ScreenDesign!=null && ScreenDesign.HasLegacyOverrides?ScreenDesign.Resolve(inks,rosetteLpi,rosetteAngle,dpiX,dpiY,true):null;
                for(int c=0;c<inks.Length;c++)rosettes[c]=targets==null
                    ?new AmRosetteDither(drops,inks[c],dpiX,dpiY,rosetteLpi,rosetteAngle,xOffset,yOffset,hybrid:algorithm==HalftoneKind.HybridRosette)
                    :new AmRosetteDither(drops,targets[c],ScreenDesign,dpiX,dpiY,xOffset,yOffset,algorithm==HalftoneKind.HybridRosette);
            }
            else if (algorithm==HalftoneKind.UniformRosette || algorithm==HalftoneKind.LatticeScreenSet)
            {
                var set=CoordinatedScreens??(CoordinatedScreens=CoordinatedRosetteScreens.Build(inks,luts,drops,dpiX,dpiY,rosetteLpi,rosetteAngle,algorithm==HalftoneKind.UniformRosette,cancellation,options:ScreenDesign));
                for(int c=0;c<inks.Length;c++)rosettes[c]=new AmRosetteDither(drops,set,c,dpiX,dpiY,rosetteLpi,xOffset,yOffset);
            }
            else if(algorithm==HalftoneKind.Lattice2016)
            {
                var set=CoordinatedScreens??(CoordinatedScreens=CoordinatedRosetteScreens.Build2016(inks,luts,drops,dpiX,dpiY,rosetteLpi,rosetteAngle,cancellation,options:ScreenDesign));
                for(int c=0;c<inks.Length;c++)rosettes[c]=new AmRosetteDither(drops,set,c,xOffset,yOffset);
            }
            else if(CoordinatedRosetteScreens.IsPrecision(algorithm))
            {
                var set=CoordinatedScreens??(CoordinatedScreens=CoordinatedRosetteScreens.BuildPrecision(inks,luts,drops,dpiX,dpiY,rosetteLpi,rosetteAngle,algorithm,ScreenDesign,cancellation));
                for(int c=0;c<inks.Length;c++)rosettes[c]=new AmRosetteDither(drops,set,c,dpiX,dpiY,rosetteLpi,xOffset,yOffset);
            }
            else if(algorithm==HalftoneKind.AmClusteredVac)
            {
                var set=ClusteredVac??(ClusteredVac=ClusteredVacScreen.Build(dpiX,dpiY,rosetteLpi,rosetteAngle,cancellation));
                for(int c=0;c<inks.Length;c++)rosettes[c]=new AmRosetteDither(drops,set,dpiX,dpiY,rosetteLpi,xOffset,yOffset);
            }
            else if (IsScreen(algorithm))
            {
                ScreenKind kind=algorithm==HalftoneKind.BlueNoise ? ScreenKind.BlueNoise : algorithm==HalftoneKind.VeryFast ? ScreenKind.VeryFast : ScreenKind.Ordered;
                for (int c=0;c<inks.Length;c++) screens[c]=new ScreenDither(matrix,drops,kind,inks[c],xOffset,yOffset);
            }
            else
            {
                VariableDitherKind kind=algorithm==HalftoneKind.Ostromoukhov ? VariableDitherKind.Ostromoukhov
                    : algorithm==HalftoneKind.ZhouFang ? VariableDitherKind.ZhouFang
                    : algorithm==HalftoneKind.EntropyZhouFang ? VariableDitherKind.EntropyZhouFang : VariableDitherKind.X2Y1;
                for (int c=0;c<inks.Length;c++)
                {
                    variable[c]=new VariableDither(kind,drops,inks[c],gray.Width,gray.Height,canvasWidth,x,y,xOffset,yOffset);
                    if (kind==VariableDitherKind.EntropyZhouFang) highpass[c]=new GaussianHighPass(codes[c],luts[c]);
                }
            }
            var current=new ushort[inks.Length][];var next=new ushort[inks.Length][];
            for(int c=0;c<inks.Length;c++)
            {
                current[c]=shared && c>0 ? current[0]:new ushort[gray.Width];next[c]=shared && c>0?next[0]:new ushort[gray.Width];
                if(!shared || c==0) codes[c].ReadRow(0,current[c],cancellation);
            }
            for (int row=0;row<gray.Height;row++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (row+1<gray.Height) for(int c=0;c<inks.Length;c++) if(!shared || c==0) codes[c].ReadRow(row+1,next[c],cancellation);
                var logical=new byte[inks.Length][][];
                if (adaptive!=null) logical=adaptive.ProcessRow(current,luts,cancellation);
                else if (evenTone!=null) logical=evenTone.ProcessRow(current,luts,cancellation);
                else
                    for (int c=0;c<inks.Length;c++)
                        logical[c]=rosettes[c]!=null ? rosettes[c].ProcessRow(current[c],luts[c],canvasWidth,x,y+row,cancellation) : screens[c]!=null ? screens[c].ProcessRow(current[c],luts[c],canvasWidth,x,y+row,cancellation)
                            : variable[c].ProcessRow(current[c],row+1<gray.Height ? next[c] : null,luts[c],highpass[c]?.ReadRow(row,cancellation),cancellation);
                var physical=new byte[pathCount][][];
                for (int c=0;c<inks.Length;c++) physical[routes[c]]=logical[c];
                for (int p=0;p<pathCount;p++)
                {
                    if (physical[p]!=null) continue;
                    physical[p]=new byte[drops.BitDepth][];
                    for (int b=0;b<drops.BitDepth;b++) physical[p][b]=new byte[canvasWidth/8];
                }
                yield return new PhysicalRow(physical);
                var swap=current;current=next;next=swap;
            }
        }
        private static bool IsScreen(HalftoneKind kind) => kind<=HalftoneKind.BlueNoise;

        public static HalftoneKind ParseAlgorithm(string name)
        {
            switch (name)
            {
                case "Ordered":return HalftoneKind.Ordered;
                case "Adaptive Hybrid":return HalftoneKind.AdaptiveHybrid;
                case "Fast":return HalftoneKind.Fast;
                case "Very Fast":return HalftoneKind.VeryFast;
                case "Fast (coherent tiles)":return HalftoneKind.Fast;
                case "Very Fast (coherent tiles)":return HalftoneKind.VeryFast;
                case "AM Rosette":return HalftoneKind.AmRosette;
                case "Hybrid AM/FM":return HalftoneKind.HybridRosette;
                case "AM Rosette / CV&C (2020)":return HalftoneKind.AmClusteredVac;
                case "Rational Supercell AM":return HalftoneKind.RationalSupercell;
                case "Precision Rosette AM":return HalftoneKind.PrecisionRosette;
                case "Adaptive Precision AM":return HalftoneKind.AdaptivePrecision;
                case "Balanced Rosette AM":return HalftoneKind.BalancedRosette;
                case "Uniform Rosette":return HalftoneKind.UniformRosette;
                case "Lattice-Based Screen Set":return HalftoneKind.LatticeScreenSet;
                case "Lattice-Based Screen Set / 2016":return HalftoneKind.Lattice2016;
                case "Blue Noise (FM)":return HalftoneKind.BlueNoise;
                case "Ostromoukhov (2001)":return HalftoneKind.Ostromoukhov;
                case "Zhou-Fang (2003)":return HalftoneKind.ZhouFang;
                case "Entropy-Constrained Zhou-Fang":return HalftoneKind.EntropyZhouFang;
                case "X2Y1":return HalftoneKind.X2Y1;
                case "Coupled ED":return HalftoneKind.CoupledED;
                case "Coupled ED (C/M)":return HalftoneKind.CoupledEDCM;
                case "Dot-aware ED":return HalftoneKind.DotAwareED;
                case "Dot-aware ED (QUAD range)":return HalftoneKind.DotAwareQuadRangeED;
                case "EvenTone":return HalftoneKind.EvenTone;
                case "Hybrid EvenTone":return HalftoneKind.HybridEvenTone;
                default:throw new ArgumentException("Unknown halftone algorithm: "+name);
            }
        }
    }
}
