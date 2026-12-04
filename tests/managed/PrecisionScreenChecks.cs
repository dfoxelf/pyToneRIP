// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading;
namespace pyToneRIP.RipCore.Checks
{
    internal static class PrecisionScreenChecks
    {
        internal static int Run()
        {
            var drops=new DropModel(new[]{.18,.44,1.0},2);
            var inks=new[]{"C","M","Y","K"};
            var luts=Enumerable.Range(0,4).Select(c=>Enumerable.Range(0,256).Select(v=>(ushort)(c==1?(v<128?v*2:(255-v)*2)*257/2:v*257*(4-c)/4)).ToArray()).ToArray();
            var options=FastOptions();CoordinatedRosetteScreens direct=null,adaptive=null,balanced=null;
            foreach(var kind in new[]{HalftoneKind.RationalSupercell,HalftoneKind.PrecisionRosette,HalftoneKind.AdaptivePrecision,HalftoneKind.BalancedRosette})
            {
                options.Center="clear_centered";
                var set=CoordinatedRosetteScreens.BuildPrecision(inks,luts,drops,720,720,90,45,kind,options,CancellationToken.None);
                Require(set.Count>=options.ToneLevels,"Precision screen ignored requested tonal positions.");
                var delta=set.Screens.Select(s=>s.Frequency-90).ToArray();
                Require(delta.Max()-delta.Min()<=options.FrequencyAccuracy+1e-9,"Screen frequencies are not jointly matched.");
                foreach(var screen in set.Screens)
                {
                    Require(Math.Abs(screen.Frequency/90-1)<=options.FrequencyDeviation/100+1e-9,"Screen exceeded frequency deviation.");
                    var sorted=screen.Thresholds.OrderBy(v=>v).ToArray();
                    Require(sorted.SequenceEqual(Enumerable.Range(0,set.Count).Select(i=>(ushort)(((long)i*65536+32768)/set.Count))),"Precision screen lost ink ranks.");
                    foreach(int value in new[]{0,3277,11796,16384,28835,32768,49151,65535})
                    {
                        double mean=screen.Thresholds.Average(t=>(double)drops.Values[Array.IndexOf(drops.Codes,screen.Tone.Code(value,t))]);
                        Require(Math.Abs(mean-value)<=65535.0/set.Count+2,"Precision screen changed QUAD ink beyond finite-domain accuracy.");
                    }
                }
                if(kind!=HalftoneKind.RationalSupercell)
                {
                    Require(set.ClosedTriplet && set.Screens[0].A+set.Screens[3].A==set.Screens[1].A && set.Screens[0].B+set.Screens[3].B==set.Screens[1].B,"Primary screen vectors did not close exactly.");
                }
                CheckStream(set,drops);
                if(kind==HalftoneKind.PrecisionRosette)direct=set;
                if(kind==HalftoneKind.AdaptivePrecision)adaptive=set;
                if(kind==HalftoneKind.BalancedRosette)balanced=set;
                Console.WriteLine("Precision designer PASS: "+kind+"; "+set.Count+" positions.");
            }
            Require(direct.Screens.Zip(adaptive.Screens,(a,b)=>!a.Thresholds.SequenceEqual(b.Thresholds)).Any(v=>v),"Adaptive growth was replaced by direct spot sampling.");
            for(int c=0;c<4;c++)Require(adaptive.Screens[c].Thresholds.OrderBy(t=>t).SequenceEqual(balanced.Screens[c].Thresholds.OrderBy(t=>t)),"Phase balancing changed the ink distribution.");
            double before=TotalOverlap(adaptive,luts,drops),after=TotalOverlap(balanced,luts,drops);
            Require(after<=before+1e-7,"Automatic phase choice increased its declared overlap objective.");
            double swept=balanced.IntegratedOverlap(0,1,luts[0],luts[1],drops,CancellationToken.None),brute=0;
            for(int v=0;v<256;v++)for(int p=0;p<balanced.Count;p++)
                brute+=Volume(balanced.Screens[0],luts[0][v],p,drops)*Volume(balanced.Screens[1],luts[1][v],p,drops)/256;
            Require(Math.Abs(swept-brute)<1e-7,"Exact overlap sweep differs from the independent full-ramp reference.");
            // More than one memory batch, with an analytic full 16-bit answer.
            var a16=Enumerable.Repeat((ushort)40000,65536).ToArray();var b16=Enumerable.Range(0,65536).Select(i=>(ushort)(i%2==0?65535:0)).ToArray();
            double full=balanced.IntegratedOverlap(0,1,a16,b16,drops,CancellationToken.None),expected=0;
            for(int p=0;p<balanced.Count;p++)expected+=Volume(balanced.Screens[0],40000,p,drops)*.5;
            Require(Math.Abs(full-expected)<1e-7,"Streaming event batches omitted 16-bit QUAD samples.");
            var impossible=FastOptions();impossible.AngleAccuracy=.1;impossible.FrequencyAccuracy=.5;impossible.FrequencyDeviation=7;
            impossible.Channels=new[]{new ScreenChannelOptions{Ink="K",Angle=40}};
            try{CoordinatedRosetteScreens.BuildPrecision(inks,luts,drops,720,720,90,45,HalftoneKind.PrecisionRosette,impossible,CancellationToken.None);throw new Exception("Contradictory closed-screen angles were accepted.");}catch(ArgumentException){}
            CheckLegacyOptions(drops);
            var monoInks=new[]{"K","LK","LLK","V"};var mono=FastOptions();
            mono.Channels=monoInks.Take(3).Select(s=>new ScreenChannelOptions {Ink=s,Primary=true}).ToArray();
            var physical=CoordinatedRosetteScreens.BuildPrecision(monoInks,luts,drops,1440,720,90,45,HalftoneKind.PrecisionRosette,mono,CancellationToken.None);
            Require(physical.Width==physical.Height*2 && physical.ClosedTriplet,"Monochrome primary selection or physical rectangular-DPI geometry was lost.");
            Require(physical.Screens[0].A+physical.Screens[1].A==physical.Screens[2].A && physical.Screens[0].B+physical.Screens[1].B==physical.Screens[2].B,"Explicit primary order was ignored.");
            using(var source=new CancellationTokenSource())
            {
                source.Cancel();
                try{CoordinatedRosetteScreens.BuildPrecision(inks,luts,drops,720,720,90,45,HalftoneKind.BalancedRosette,options,source.Token);throw new Exception("Screen preparation ignored cancellation.");}catch(OperationCanceledException){}
            }
            Console.WriteLine("Precision options PASS: complete-ramp phase objective, exact 16-bit event batches, legacy defaults and manual controls.");
            return 8;
        }
        private static ScreenDesignOptions FastOptions()=>new ScreenDesignOptions {ToneLevels=256,AngleAccuracy=1.1,FrequencyAccuracy=5,FrequencyDeviation=10,PhaseSteps=2};
        private static double Volume(CoordinatedRosetteScreens.Screen s,int value,int p,DropModel d)=>d.Values[Array.IndexOf(d.Codes,s.Tone.Code(value,s.Thresholds[p]))]/65535.0;
        private static double TotalOverlap(CoordinatedRosetteScreens set,ushort[][] luts,DropModel drops)
        {double sum=0;for(int a=0;a<4;a++)for(int b=a+1;b<4;b++)sum+=set.IntegratedOverlap(a,b,luts[a],luts[b],drops,CancellationToken.None);return sum;}
        private static void CheckStream(CoordinatedRosetteScreens set,DropModel drops)
        {
            var dither=new AmRosetteDither(drops,set,0,720,720,90,-17,11);var lut8=Enumerable.Range(0,256).Select(i=>(ushort)(i*257)).ToArray();
            var lut16=Enumerable.Range(0,65536).Select(i=>(ushort)i).ToArray();var row=Enumerable.Range(0,256).Select(i=>(ushort)i).ToArray();
            foreach(int y in new[]{0,set.Height-1,set.Height,set.Height+1})
            {
                var a=dither.ProcessRow(row,lut8,256,0,y);var b=dither.ProcessRow(row.Select(v=>(ushort)(v*257)).ToArray(),lut16,256,0,y);
                Require(a.Zip(b,(p,q)=>p.SequenceEqual(q)).All(v=>v),"Precision 8/16-bit rows differ.");
                for(int x=0;x<256;x++)
                {int code=set.Screens[0].Tone.Code(lut8[x],dither.ThresholdAt(x-17,y+11));for(int bit=0;bit<2;bit++)Require(((a[bit][x/8]>>(7-x%8))&1)==((code>>bit)&1),"Precision phase/row packing changed.");}
            }
        }
        private static void CheckLegacyOptions(DropModel drops)
        {
            var defaults=new ScreenDesignOptions();defaults.Validate();Require(!defaults.HasLegacyOverrides,"Default advanced settings changed the legacy path.");
            var legacy=defaults.Resolve(new[]{"K","C","LC","M","LM","Y"},90,45,720,720,true);
            Require(legacy[1].Angle==15 && legacy[2].Angle==15 && legacy[3].Angle==75 && legacy[4].Angle==75,"Legacy ink angle families changed.");
            var options=new ScreenDesignOptions {Channels=new[]{new ScreenChannelOptions {Ink="K",Angle=0,Lpi=90,PhaseU=.25,PhaseV=.5}}};
            var target=options.Resolve(new[]{"K"},90,45,720,720,true)[0];var manual=new AmRosetteDither(drops,target,options,720,720,0,0,false);
            var original=new AmRosetteDither(drops,"K",720,720,90,0);
            for(int y=0;y<32;y++)for(int x=0;x<32;x++)Require(manual.ThresholdAt(x,y)==original.ThresholdAt(x+2,y+4),"Per-channel phase controls do not match their physical period.");
            options.DropMode="fixed_max";var fixedDrop=new AmRosetteDither(drops,target,options,720,720,0,0,false);
            for(int v=0;v<65536;v+=113)for(int t=0;t<65536;t+=509)Require(fixedDrop.CodeAtThreshold(v,t)==0 || fixedDrop.CodeAtThreshold(v,t)==drops.Codes.Last(),"Fixed-drop mode selected another physical drop.");
            options.MinimumDotPixels=3;options.DropMode="variable";var hybrid=new AmRosetteDither(drops,target,options,720,720,0,0,true);
            Require(hybrid.MinimumElementArea>new AmRosetteDither(drops,"K",720,720,90,0,hybrid:true).MinimumElementArea,"Minimum hybrid dot control has no effect.");
        }
        private static void Require(bool valid,string message){if(!valid)throw new Exception(message);}
    }
}
