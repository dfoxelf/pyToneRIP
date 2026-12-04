// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

using System.Threading;
namespace pyToneRIP.RipCore
{
    internal sealed partial class CoordinatedRosetteScreens
    {
        private ushort[] BuildAdaptiveMask(Screen screen,int dx,int dy,CancellationToken cancel,Action<string> progress,Action<double[],int,double[],int,int,int> fieldAdd)
        {
            var groups=new Dictionary<long,List<int>>();var score=new double[Count];
            long determinant=(long)screen.A*screen.D-(long)screen.B*screen.C;
            for(int y=0;y<Height;y++)
            {
                cancel.ThrowIfCancellationRequested();
                for(int x=0;x<Width;x++)
                {
                    int p=y*Width+x;
                    double u=screen.A*(x+.5)/Width+screen.B*(y+.5)/Height+screen.PhaseU;
                    double v=screen.C*(x+.5)/Width+screen.D*(y+.5)/Height+screen.PhaseV;
                    long cu=(long)Math.Floor(u+.5),cv=(long)Math.Floor(v+.5);
                    long cx=Mod(screen.D*cu-screen.B*cv,determinant),cy=Mod(-screen.C*cu+screen.A*cv,determinant),key=cx*determinant+cy;
                    List<int> cell;if(!groups.TryGetValue(key,out cell)){cell=new List<int>();groups.Add(key,cell);}cell.Add(p);
                    double a=Math.Abs(u-cu)*2,b=Math.Abs(v-cv)*2;
                    score[p]=screen.DotShape=="simple_round"?a*a+b*b:a+b<=1?a*a+b*b:2-(a-1)*(a-1)-(b-1)*(b-1);
                }
            }
            var localRank=new int[Count];var area=new int[Count];
            foreach(var cell in groups.Values)
            {
                cancel.ThrowIfCancellationRequested();cell.Sort((a,b)=>{int c=score[a].CompareTo(score[b]);return c!=0?c:a.CompareTo(b);});
                for(int i=0;i<cell.Count;i++){localRank[cell[i]]=i;area[cell[i]]=cell.Count;}
            }
            // Exact rational fractions equalise coverage of unequal pixel cells.
            var order=Enumerable.Range(0,Count).ToArray();
            Comparison<int> fractions=(a,b)=>((2L*localRank[a]+1)*area[b]).CompareTo((2L*localRank[b]+1)*area[a]);
            Array.Sort(order,(a,b)=>{int c=fractions(a,b);return c!=0?c:a.CompareTo(b);});
            var field=new double[Count];var kernel=new RoundGaussian(Width,Height,dx,dy,fieldAdd);var thresholds=new ushort[Count];var clock=Stopwatch.StartNew();
            for(int from=0;from<Count;)
            {
                cancel.ThrowIfCancellationRequested();int end=from+1;while(end<Count && fractions(order[from],order[end])==0)end++;
                var available=new RoundGrowthQueue(order,from,end,field);int rank=from;
                while(available.Count>0)
                {
                    if((rank&255)==0)cancel.ThrowIfCancellationRequested();
                    int selected=available.Take(field,cancel);thresholds[selected]=(ushort)(((long)rank*65536+32768)/Count);rank++;
                    kernel.Add(field,selected);
                    if(clock.ElapsedMilliseconds>=1000){progress?.Invoke("Adaptive round growth: "+(100L*rank/Count)+"%");clock.Restart();}
                }
                from=end;
            }
            return thresholds;
        }
        // Gaussian contributions are nonnegative. Cached keys are therefore
        // lower bounds: refresh only stale roots until the true minimum is on
        // top. Pixel index is the same deterministic tie-break as the scan.
        private sealed class RoundGrowthQueue
        {
            private readonly int[] pixels;private readonly double[] keys;
            internal int Count {get;private set;}
            internal RoundGrowthQueue(int[] order,int from,int end,double[] field)
            {
                Count=end-from;pixels=new int[Count];keys=new double[Count];
                for(int i=0;i<Count;i++){pixels[i]=order[from+i];keys[i]=field[pixels[i]];}
                for(int i=Count/2-1;i>=0;i--)Down(i);
            }
            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
            private bool Before(int a,int b)=>keys[a]<keys[b] || (keys[a]==keys[b] && pixels[a]<pixels[b]);
            private void Down(int parent)
            {
                for(;;)
                {
                    int child=parent*2+1;if(child>=Count)return;
                    if(child+1<Count && Before(child+1,child))child++;
                    if(!Before(child,parent))return;
                    int p=pixels[parent];pixels[parent]=pixels[child];pixels[child]=p;
                    double k=keys[parent];keys[parent]=keys[child];keys[child]=k;parent=child;
                }
            }
            internal int Take(double[] field,CancellationToken cancel)
            {
                int refreshed=0;
                while(keys[0]!=field[pixels[0]])
                {
                    if((refreshed++&255)==0)cancel.ThrowIfCancellationRequested();
                    keys[0]=field[pixels[0]];Down(0);
                }
                int selected=pixels[0];Count--;
                if(Count>0){pixels[0]=pixels[Count];keys[0]=keys[Count];Down(0);}
                return selected;
            }
        }
        private sealed class RoundGaussian
        {
            private sealed class Run {internal int Y,X;internal double[] Values;}
            private readonly Run[] runs;private readonly int width,height;
            private readonly Action<double[],int,double[],int,int,int> fieldAdd;
            internal RoundGaussian(int width,int height,int dx,int dy,Action<double[],int,double[],int,int,int> fieldAdd=null)
            {
                this.width=width;this.height=height;this.fieldAdd=fieldAdd;
                // Fixed physical Gaussian proxy, sigma=0.35/150 inch.
                double sx=dx*.35/150,sy=dy*.35/150,extent=Math.Sqrt(-2*Math.Log(1e-16));
                int rx=(int)Math.Ceiling(sx*extent),ry=(int)Math.Ceiling(sy*extent);var weights=new double[checked(width*height)];double sum=0;
                for(int y=-ry;y<=ry;y++)for(int x=-rx;x<=rx;x++)
                {double w=Math.Exp(-.5*(x*x/(sx*sx)+y*y/(sy*sy)));weights[(int)Mod(y,height)*width+(int)Mod(x,width)]+=w;sum+=w;}
                var result=new List<Run>();
                for(int y=0;y<height;y++)for(int x=0;x<width;)
                {
                    if(weights[y*width+x]==0){x++;continue;}int from=x;while(x<width && weights[y*width+x]!=0)x++;
                    var values=new double[x-from];for(int i=0;i<values.Length;i++)values[i]=weights[y*width+from+i]/sum;
                    result.Add(new Run {X=from,Y=y,Values=values});
                }
                runs=result.ToArray();
            }
            internal void Add(double[] field,int p)
            {
                int px=p%width,py=p/width;
                foreach(var run in runs)
                {
                    int y=py+run.Y;if(y>=height)y-=height;int x=px+run.X;if(x>=width)x-=width;int done=0;
                    while(done<run.Values.Length)
                    {
                        int n=Math.Min(width-x,run.Values.Length-done),offset=y*width+x,i=0;
                        if(fieldAdd!=null){fieldAdd(field,offset,run.Values,done,n,1);done+=n;x=0;continue;}
                        for(;i+3<n;i+=4){field[offset+i]+=run.Values[done+i];field[offset+i+1]+=run.Values[done+i+1];field[offset+i+2]+=run.Values[done+i+2];field[offset+i+3]+=run.Values[done+i+3];}
                        for(;i<n;i++)field[offset+i]+=run.Values[done+i];done+=n;x=0;
                    }
                }
            }
        }
    }
}
