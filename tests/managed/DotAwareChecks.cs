// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading;

namespace pyToneRIP.RipCore.Checks
{
    internal static class DotAwareChecks
    {
        private static readonly string[] Inks={"K","C","M","Y","LC","LM","LK","LLK","OR","GR","MK","R"};
        internal static int Run()
        {
            int checks=0;
            foreach(int count in new[]{4,6,8,10,12})
            {
                double demand=.6/count;
                var joint=Measure(count,8,new[]{1.0},demand,true);
                var paired=Measure(count,8,new[]{1.0},demand,false);
                if(joint.Item2>=paired.Item2)throw new Exception("Dot-aware ED did not reduce low-coverage channel overlap: "+count);
                foreach(double volume in joint.Item1)if(Math.Abs(volume-demand)>.012)throw new Exception("Dot-aware channel starvation/ink drift: "+count+" / "+volume);
                checks++;
            }
            foreach(double demand in new[]{.02,.2,.55,.9})
            {
                var result=Measure(8,16,new[]{.2,.46,1.0},demand,true);
                foreach(double volume in result.Item1)if(Math.Abs(volume-demand)>.015)throw new Exception("Variable-drop ink drift: "+demand+" / "+volume);
                checks++;
            }
            Solid(0);Solid(65535);checks+=2;
            var cancelled=new CancellationToken(true);
            try
            {
                var d=new AdaptiveDither(Inks.Take(10).ToArray(),new DropModel(new[]{1.0}),8,8,dotAware:true);
                d.ProcessRow(Enumerable.Range(0,10).Select(_=>new ushort[8]).ToArray(),Enumerable.Range(0,10).Select(_=>new ushort[256]).ToArray(),cancelled);
                throw new Exception("Dot-aware cancellation was ignored.");
            }
            catch(OperationCanceledException){checks++;}
            return checks;
        }
        private static Tuple<double[],double> Measure(int count,int bits,double[] drops,double demand,bool joint)
        {
            const int width=256,height=160,burn=16;
            var d=new AdaptiveDither(Inks.Take(count).ToArray(),new DropModel(drops),width,width,dotAware:joint);
            var codes=Enumerable.Range(0,count).Select(_=>new ushort[width]).ToArray();
            var luts=Enumerable.Range(0,count).Select(_=>Enumerable.Repeat((ushort)Math.Round(demand*65535),1<<bits).ToArray()).ToArray();
            var total=new double[count];long collisions=0;
            for(int y=0;y<height;y++)
            {
                var row=d.ProcessRow(codes,luts);if(y<burn)continue;
                for(int x=0;x<width;x++)
                {
                    int occupied=0;
                    for(int c=0;c<count;c++)
                    {
                        int code=Code(row[c],x);if(code==0)continue;
                        if(code>drops.Length)throw new Exception("Invalid drop code.");
                        total[c]+=drops[code-1];occupied++;
                    }
                    if(occupied>1)collisions++;
                }
            }
            double area=width*(height-burn);
            return Tuple.Create(total.Select(v=>v/area).ToArray(),collisions/area);
        }
        private static int Code(byte[][] planes,int x)
        {int value=0;for(int b=0;b<planes.Length;b++)if((planes[b][x>>3]&(0x80>>(x&7)))!=0)value|=1<<b;return value;}
        private static void Solid(ushort value)
        {
            var d=new AdaptiveDither(Inks,new DropModel(new[]{.2,.46,1.0}),32,32,dotAware:true);
            var rows=Inks.Select(_=>new ushort[32]).ToArray();var luts=Inks.Select(_=>Enumerable.Repeat(value,65536).ToArray()).ToArray();
            for(int y=0;y<4;y++)foreach(var channel in d.ProcessRow(rows,luts))for(int x=0;x<32;x++)
                if(Code(channel,x)!=(value==0?0:3))throw new Exception("Dot-aware ED changed a solid white/black channel.");
        }
    }
}
