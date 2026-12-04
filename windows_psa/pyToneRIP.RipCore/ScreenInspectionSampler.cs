// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading;

namespace pyToneRIP.RipCore
{
    public sealed partial class ScreenInspection
    {
        private ScreenInspectionSampler sampler;
        public static double[] TargetAngles(string[] inks,double lpi,double baseAngle,int dpiX,int dpiY,ScreenDesignOptions options,bool legacyFamilies) =>
            options.Resolve(inks,lpi,baseAngle,dpiX,dpiY,legacyFamilies).Select(t=>t.Angle).ToArray();
        /// <summary>Prepare once. Camera, tone and visibility never rebuild the screens.</summary>
        public ScreenInspectionSampler Prepare(CancellationToken cancel,Action<string> progress=null,Action<double[],int,double[],int,int,int> fieldAdd=null)
        {
            lock(gate)
            {
                if(sampler!=null)return sampler;
                cancel.ThrowIfCancellationRequested();
                var screens=new AmRosetteDither[inks.Length];
                if(kind==HalftoneKind.UniformRosette||kind==HalftoneKind.LatticeScreenSet)
                    coordinated=coordinated??CoordinatedRosetteScreens.Build(inks,luts,drops,dx,dy,lpi,angle,kind==HalftoneKind.UniformRosette,cancel,progress,options);
                else if(kind==HalftoneKind.Lattice2016)
                    coordinated=coordinated??CoordinatedRosetteScreens.Build2016(inks,luts,drops,dx,dy,lpi,angle,cancel,progress,options);
                else if(CoordinatedRosetteScreens.IsPrecision(kind))
                    coordinated=coordinated??CoordinatedRosetteScreens.BuildPrecision(inks,luts,drops,dx,dy,lpi,angle,kind,options,cancel,progress,fieldAdd);
                else if(kind==HalftoneKind.AmClusteredVac)
                    vac=vac??ClusteredVacScreen.Build(dx,dy,lpi,angle,cancel,fieldAdd);
                var targets=options.HasLegacyOverrides&&(kind==HalftoneKind.AmRosette||kind==HalftoneKind.HybridRosette)?options.Resolve(inks,lpi,angle,dx,dy,true):null;
                for(int c=0;c<inks.Length;c++)
                {
                    cancel.ThrowIfCancellationRequested();
                    screens[c]=coordinated!=null
                        ?(kind==HalftoneKind.Lattice2016?new AmRosetteDither(drops,coordinated,c,0,0):new AmRosetteDither(drops,coordinated,c,dx,dy,lpi,0,0))
                        :vac!=null?new AmRosetteDither(drops,vac,dx,dy,lpi,0,0)
                        :targets!=null?new AmRosetteDither(drops,targets[c],options,dx,dy,0,0,kind==HalftoneKind.HybridRosette)
                        :new AmRosetteDither(drops,inks[c],dx,dy,lpi,angle,hybrid:kind==HalftoneKind.HybridRosette);
                }
                sampler=new ScreenInspectionSampler(screens,luts,Bits);return sampler;
            }
        }
    }
    /// <summary>Immutable, allocation-free access to the same thresholds and drop controls used in printing.</summary>
    public sealed class ScreenInspectionSampler
    {
        private readonly AmRosetteDither[] screens;
        private readonly ushort[][] luts;
        private readonly int maximum;
        private readonly bool sharedInput;
        internal ScreenInspectionSampler(AmRosetteDither[] screens,ushort[][] luts,int bits,bool sharedInput=false)
        {this.screens=screens;this.luts=luts;maximum=(1<<bits)-1;this.sharedInput=sharedInput;}
        public int Channels=>screens.Length;
        public double[] Angles=>screens.Select(s=>s.AngleDegrees).ToArray();
        public double[] Frequencies=>screens.Select(s=>s.FrequencyLpi).ToArray();
        /// <summary>Editor-only channel intensity after QUAD. Shares the prepared screens without changing them.</summary>
        public ScreenInspectionSampler WithChannelIntensity(double[] percentages)
        {
            if(percentages==null||percentages.Length!=luts.Length
                ||percentages.Any(v=>double.IsNaN(v)||double.IsInfinity(v)||v<0||v>100))
                throw new ArgumentException("Inspection channel intensity must be 0–100%.");
            if(percentages.All(v=>v==100))return this;
            var scaled=new ushort[luts.Length][];
            for(int c=0;c<luts.Length;c++)
            {
                if(percentages[c]==100){scaled[c]=luts[c];continue;}
                scaled[c]=new ushort[luts[c].Length];
                for(int i=0;i<scaled[c].Length;i++)
                    scaled[c][i]=(ushort)Math.Floor(luts[c][i]*percentages[c]/100.0+.5);
            }
            return new ScreenInspectionSampler(screens,scaled,maximum==65535?16:8,sharedInput);
        }
        /// <summary>Editor optimization for an input tone that is identical across channels.</summary>
        public ScreenInspectionSampler WithSharedInput()=>sharedInput?this:new ScreenInspectionSampler(screens,luts,maximum==65535?16:8,true);
        public byte Code(int channel,int x,int y,ushort gray)
        {
            var s=screens[channel];return (byte)s.CodeAtThreshold(luts[channel][maximum-gray],s.ThresholdAt(x,y));
        }
        public void ReadBlock(int left,int top,int width,int height,Func<int,int,int,ushort> input,byte[][] output,CancellationToken cancel)
        {
            if(sharedInput){ReadSharedBlock(left,top,width,height,input,output,cancel);return;}
            int canvas=(width+7)&~7;var codes=new ushort[width];
            for(int c=0;c<screens.Length;c++)
            {
                var screen=new AmRosetteDither(screens[c],left,top);
                for(int y=0;y<height;y++)
                {
                    cancel.ThrowIfCancellationRequested();for(int x=0;x<width;x++)codes[x]=(ushort)(maximum-input(c,left+x,top+y));
                    var planes=screen.ProcessRow(codes,luts[c],canvas,0,y,cancel);
                    for(int x=0;x<width;x++){int code=0;for(int b=0;b<planes.Length;b++)if((planes[b][x>>3]&(128>>(x&7)))!=0)code|=1<<b;output[c][y*width+x]=(byte)code;}
                }
            }
        }
        private void ReadSharedBlock(int left,int top,int width,int height,Func<int,int,int,ushort> input,byte[][] output,CancellationToken cancel)
        {
            int canvas=(width+7)&~7;var codes=new ushort[width];
            var active=new AmRosetteDither[screens.Length];
            for(int c=0;c<active.Length;c++)active[c]=new AmRosetteDither(screens[c],left,top);
            for(int y=0;y<height;y++)
            {
                cancel.ThrowIfCancellationRequested();
                for(int x=0;x<width;x++)codes[x]=(ushort)(maximum-input(0,left+x,top+y));
                for(int c=0;c<active.Length;c++)
                {
                    cancel.ThrowIfCancellationRequested();
                    var planes=active[c].ProcessRow(codes,luts[c],canvas,0,y,cancel);
                    for(int x=0;x<width;x++){int code=0;for(int b=0;b<planes.Length;b++)if((planes[b][x>>3]&(128>>(x&7)))!=0)code|=1<<b;output[c][y*width+x]=(byte)code;}
                }
            }
        }
    }
}
