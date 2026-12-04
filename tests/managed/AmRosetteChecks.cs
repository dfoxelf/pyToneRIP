// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading;
namespace pyToneRIP.RipCore.Checks
{
    internal static class AmRosetteChecks
    {
        internal static int Run()
        {
            Require(RasterPipeline.ParseAlgorithm("Fast (coherent tiles)")==HalftoneKind.Fast
                && RasterPipeline.ParseAlgorithm("Very Fast (coherent tiles)")==HalftoneKind.VeryFast,"Retired configuration does not select the classic algorithm.");
            var drops=new DropModel(new[] {.18,.44,1.0},2);
            foreach(var pair in new[] {Tuple.Create("K",45.0),Tuple.Create("C",15.0),Tuple.Create("LC",15.0),Tuple.Create("M",75.0),Tuple.Create("LM",75.0),Tuple.Create("VM",75.0),Tuple.Create("Y",0.0),Tuple.Create("LLK",45.0)})
                Require(new AmRosetteDither(drops,pair.Item1,1440,1440).AngleDegrees==pair.Item2,"Incorrect rosette angle family.");
            foreach(var model in new[] {new DropModel(new[] {1.0},1),drops})
            {
                var screen=new AmRosetteDither(model,"K",1440,1440);
                var seen=new bool[model.Codes.Length];
                for(int tone=0;tone<=64;tone++)
                {
                    int value=tone*65535/64;double sum=0;
                    for(int t=0;t<65536;t++) {int index=Array.IndexOf(model.Codes,screen.CodeAtThreshold(value,t));Require(index>=0,"AM emitted an unavailable drop.");sum+=model.Values[index];seen[index]=true;}
                    double expected=value/65535.0,actual=sum/65536/model.Values[model.Values.Length-1];
                    Require(Math.Abs(actual-expected)<.00004,"Variable-drop AM changed nominal average coverage.");
                }
                Require(seen.All(value=>value),"AM never used a configured drop level.");
            }
            var round=new AmRosetteDither(drops,"K",1024,512,16,0);
            int width=Enumerable.Range(0,64).Count(x=>round.ThresholdAt(x,15)<16384);
            int height=Enumerable.Range(0,32).Count(y=>round.ThresholdAt(31,y)<16384);
            Require(width>0 && height>0 && Math.Abs(width/1024.0-height/512.0)<=1/512.0,"AM circle became an ellipse with non-square raster pixels.");
            var square=new AmRosetteDither(drops,"K",1024,1024,16,0);
            for(int y=0;y<64;y++) for(int x=0;x<64;x++) Require(square.ThresholdAt(x,y)==square.ThresholdAt(63-x,y)
                && square.ThresholdAt(x,y)==square.ThresholdAt(y,x),"Round spot symmetry changed.");
            foreach(bool hybrid in new[] {false,true}) foreach(int bits in new[] {8,16})
            {
                var screen=new AmRosetteDither(drops,"M",1440,720,90,45,-171,-139,hybrid);
                var lut=Enumerable.Range(0,1<<bits).Select(i=>(ushort)((long)i*65535/((1<<bits)-1))).ToArray();
                var codes=Enumerable.Range(0,330).Select(i=>(ushort)((i*7919+13)%lut.Length)).ToArray();
                var whole=screen.ProcessRow(codes,lut,512,91,173);var a=screen.ProcessRow(codes.Take(137).ToArray(),lut,512,91,173);var b=screen.ProcessRow(codes.Skip(137).ToArray(),lut,512,228,173);
                for(int plane=0;plane<whole.Length;plane++) for(int p=0;p<whole[plane].Length;p++) Require(whole[plane][p]==(a[plane][p]|b[plane][p]),"AM screen depends on row chunking.");
                Require(screen.ProcessRow(new ushort[330],lut,512,91,173).All(plane=>plane.All(v=>v==0)),"AM white emitted dots.");
                var black=screen.ProcessRow(Enumerable.Repeat((ushort)(lut.Length-1),330).ToArray(),lut,512,91,173);
                for(int x=91;x<421;x++) foreach(var plane in black) Require((plane[x>>3]&(0x80>>(x&7)))!=0,"AM solid black has a hole.");
                var source=new FlatRows {BitsPerSample=bits};
                var pipeline=new RasterPipeline(source,new[] {"K","C","M","Y"},new[] {lut,lut,lut,lut},new[] {3,1,0,2},4,drops,hybrid?HalftoneKind.HybridRosette:HalftoneKind.AmRosette,null,512,
                    rasterDpiX:1440,rasterDpiY:720,rosetteLpi:90);
                Require(pipeline.ReadRows().Count()==source.Height,"AM pipeline lost source rows.");
                var cancel=new CancellationTokenSource();cancel.Cancel();
                try {screen.ProcessRow(codes,lut,512,91,173,cancel.Token);throw new Exception("AM ignored cancellation.");} catch(OperationCanceledException) {}
            }
            var identity=Enumerable.Range(0,65536).Select(i=>(ushort)i).ToArray();bool subByte=false;
            var precise=new AmRosetteDither(new DropModel(new[] {1.0},1),"K",1440,1440);
            for(int x=0;x<128 && !subByte;x++)
            {
                int t=precise.ThresholdAt(x,37);if(t<=0 || t%257==0) continue;
                var low=precise.ProcessRow(new[] {(ushort)(t-1)},identity,512,x,37);
                var high=precise.ProcessRow(new[] {(ushort)t},identity,512,x,37);
                subByte=low[0][x>>3]!=high[0][x>>3];
            }
            Require(subByte,"AM 16-bit input was reduced to 8-bit thresholds.");
            try {new AmRosetteDither(drops,"K",360,180,150);throw new Exception("AM accepted an undersampled screen.");} catch(ArgumentException) {}
            Require(RasterPipeline.ParseAlgorithm("AM Rosette")==HalftoneKind.AmRosette
                && RasterPipeline.ParseAlgorithm("Hybrid AM/FM")==HalftoneKind.HybridRosette,"AM/hybrid algorithm IDs are disconnected.");
            CheckHybrid(drops);
            Console.WriteLine("AM rosette PASS: variable-drop coverage, physical circles, angle families, 8/16-bit streaming and sub-byte tones.");
            return 8;
        }
        private static void CheckHybrid(DropModel drops)
        {
            var classical=new AmRosetteDither(drops,"K",512,512,32,0);
            var hybrid=new AmRosetteDither(drops,"K",512,512,32,0,hybrid:true);
            int limit=(int)Math.Round(hybrid.MinimumElementArea*65535),core=-1,hole=-1;
            for(int y=0;y<16;y++) for(int x=0;x<16;x++)
            {
                int original=classical.ThresholdAt(x,y),changed=hybrid.ThresholdAt(x,y);
                if(original<limit) {if(core<0) core=changed;Require(core==changed,"Minimum hybrid dot was fragmented.");}
                else if(original>65535-limit) {if(hole<0) hole=changed;Require(hole==changed,"Minimum hybrid hole was fragmented.");}
                else Require(original==changed,"Hybrid modified the AM midtone spot.");
            }
            Require(core>=0 && hole>=0,"Hybrid minimum elements are not addressable.");
            Require(Enumerable.Range(0,128).Select(x=>hybrid.ThresholdAt(x*16+7,7)).Distinct().Count()>8,"Hybrid did not vary minimum-dot activation across cells.");
            var lut=Enumerable.Range(0,65536).Select(i=>(ushort)i).ToArray();
            foreach(int value in new[] {655,3277,16384,32768,49152,62258,64880})
            {
                var codes=Enumerable.Repeat((ushort)value,512).ToArray();double sum=0;
                for(int y=0;y<512;y++)
                {
                    var row=hybrid.ProcessRow(codes,lut,512,0,y);
                    for(int x=0;x<512;x++)
                    {
                        int code=0;for(int b=0;b<row.Length;b++) if((row[b][x>>3]&(0x80>>(x&7)))!=0) code|=1<<b;
                        sum+=drops.Values[Array.IndexOf(drops.Codes,code)];
                    }
                }
                double actual=sum/512/512/65535,target=value/65535.0;
                Console.WriteLine("Hybrid sampled coverage {0:F4} -> {1:F4}",target,actual);
                Require(Math.Abs(actual-target)<.02,"Hybrid introduced excessive sampled tone bias.");
            }
        }
        private sealed class FlatRows : IGrayRows
        {
            public int Width=>512;public int Height=>270;public int BitsPerSample {get;set;}
            public void ReadRow(int y,ushort[] output,CancellationToken cancellation)
            {cancellation.ThrowIfCancellationRequested();for(int x=0;x<Width;x++) output[x]=(ushort)(((1<<BitsPerSample)-1)*3/4);}
        }
        private static void Require(bool valid,string message) {if(!valid) throw new Exception(message);}
    }
}
