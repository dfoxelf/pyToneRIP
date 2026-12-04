// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;

namespace pyToneRIP.RipCore.Checks
{
    internal static class QuadRangeChecks
    {
        internal static int Run()
        {
            int checks=0;
            var curves=Curves(3,8);var priority=new QuadRangePriority();priority.Prepare(curves);
            if(priority.Weight(2,128)<=priority.Weight(0,128))throw new Exception("Curve roles were reversed.");checks++;
            var reversed=new QuadRangePriority();reversed.Prepare(curves.Reverse().ToArray());
            for(int c=0;c<3;c++)for(int i=0;i<256;i++)if(Math.Abs(priority.Weight(c,i)-reversed.Weight(2-c,i))>1e-10)throw new Exception("Curve order affected estimated roles.");checks++;
            var flat=new QuadRangePriority();flat.Prepare(new[]{Enumerable.Repeat((ushort)2000,256).ToArray(),Enumerable.Repeat((ushort)4000,256).ToArray(),new ushort[256]});
            for(int c=0;c<3;c++)if(flat.Weight(c,128)!=1)throw new Exception("Indistinguishable/zero curves received a false rank.");checks++;
            var tails=curves.Select(a=>a.Select(v=>(ushort)Math.Max((int)v,120)).ToArray()).ToArray();
            var tailed=new QuadRangePriority();tailed.Prepare(tails);
            for(int c=0;c<3;c++)if(Math.Abs(tailed.Weight(c,128)-priority.Weight(c,128))>.01)throw new Exception("Weak tails dominated curve role.");checks++;
            foreach(int bits in new[]{8,16}){Coverage(bits);checks++;}
            return checks;
        }
        private static ushort[][] Curves(int count,int bits)
        {
            int max=(1<<bits)-1;
            return Enumerable.Range(0,count).Select(c=>Enumerable.Range(0,max+1).Select(i=>
            {
                double t=i/(double)max,centre=.18+.64*c/Math.Max(1,count-1),z=(t-centre)/.25;
                return (ushort)Math.Round(65535*.85*Math.Exp(-z*z));
            }).ToArray()).ToArray();
        }
        private static int Code(byte[][] planes,int x)
        {int value=0;for(int b=0;b<planes.Length;b++)if((planes[b][x>>3]&(0x80>>(x&7)))!=0)value|=1<<b;return value;}
        private static void Coverage(int bits)
        {
            const int width=256,height=160,burn=16,count=8;
            var inks=Enumerable.Range(0,count).Select(c=>"Ink"+c).ToArray();double[] sizes={.2,.46,1.0};
            var curves=Curves(count,bits);var untouched=curves.Select(a=>(ushort[])a.Clone()).ToArray();
            var plain=new AdaptiveDither(inks,new DropModel(sizes),width,width,dotAware:true);
            var weighted=new AdaptiveDither(inks,new DropModel(sizes),width,width,quadRangeAware:true);
            int sample=(1<<bits)/2;var input=inks.Select(_=>Enumerable.Repeat((ushort)sample,width).ToArray()).ToArray();
            var volume=new double[count];bool changed=false;
            for(int y=0;y<height;y++)
            {
                var a=plain.ProcessRow(input,curves);var b=weighted.ProcessRow(input,curves);
                for(int c=0;c<count;c++)
                {
                    for(int bit=0;bit<a[c].Length;bit++)if(!a[c][bit].SequenceEqual(b[c][bit]))changed=true;
                    if(y>=burn)for(int x=0;x<width;x++){int code=Code(b[c],x);if(code>0)volume[c]+=sizes[code-1];}
                }
            }
            if(!changed)throw new Exception("QUAD-range option had no effect on placement.");
            for(int c=0;c<count;c++)
            {
                double target=curves[c][sample]/65535.0,actual=volume[c]/(width*(height-burn));
                if(Math.Abs(actual-target)>.015)throw new Exception("QUAD-range priority changed channel demand: "+bits+" / "+c+" / "+actual+" / "+target);
                if(!curves[c].SequenceEqual(untouched[c]))throw new Exception("QUAD LUT was modified.");
            }
        }
    }
}
