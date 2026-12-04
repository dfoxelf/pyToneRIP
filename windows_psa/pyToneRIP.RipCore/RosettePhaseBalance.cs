// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
namespace pyToneRIP.RipCore
{
    internal sealed partial class CoordinatedRosetteScreens
    {
        private struct PhaseMove {internal int X,Y;}
        private struct PairEvent {internal int X,Y;internal double Weight;}
        // This objective is nominal multi-ink overlap integrated over the complete
        // provided QUAD input grid. It is not a measured optical or HVS model.
        // Weighted dominance sweeps evaluate all curve samples exactly without
        // constructing a 65536 x 65536 table or sampling a few gray patches.
        private void BalancePhases(int[] active,int[] primary,ScreenTarget[] targets,ushort[][] luts,DropModel drops,int dx,int dy,int phaseSteps,CancellationToken cancel,Action<string> progress)
        {
            var unlocked=active.Where(c=>!primary.Contains(c) && targets[c].PhaseU==0 && targets[c].PhaseV==0).ToArray();
            if(unlocked.Length==0)return;
            var totalX=new int[Screens.Length];var totalY=new int[Screens.Length];var visited=new HashSet<string>();
            for(;;)
            {
                cancel.ThrowIfCancellationRequested();string state=string.Join(";",active.Select(c=>totalX[c]+","+totalY[c]));
                if(!visited.Add(state))break;bool changed=false;
                foreach(int channel in unlocked)
                {
                    cancel.ThrowIfCancellationRequested();var moves=PhaseMoves(Screens[channel],dx,dy,phaseSteps);var costs=new double[moves.Length];
                    foreach(int other in active)if(other!=channel)
                    {
                        progress?.Invoke("Balancing screen phases: "+targets[channel].Ink+" / "+targets[other].Ink);
                        PairCosts(Screens[channel],Screens[other],luts[channel],luts[other],drops,moves,costs,cancel);
                    }
                    int best=0;for(int i=1;i<costs.Length;i++)if(costs[i]<costs[best]-1e-10*Math.Max(1,Count))best=i;
                    if(best==0)continue;
                    var selected=moves[best];var screen=Screens[channel];var shifted=new ushort[Count];
                    for(int y=0;y<Height;y++)
                    {
                        cancel.ThrowIfCancellationRequested();
                        for(int x=0;x<Width;x++)shifted[y*Width+x]=screen.Thresholds[Index(x+selected.X,y+selected.Y)];
                    }
                    screen.Thresholds=shifted;screen.PhaseU=Fraction(screen.PhaseU+screen.Ax*selected.X/dx+screen.Ay*selected.Y/dy);
                    screen.PhaseV=Fraction(screen.PhaseV+screen.Bx*selected.X/dx+screen.By*selected.Y/dy);
                    totalX[channel]=(int)Mod((long)totalX[channel]+selected.X,Width);totalY[channel]=(int)Mod((long)totalY[channel]+selected.Y,Height);changed=true;
                }
                if(!changed)break;
            }
        }
        private PhaseMove[] PhaseMoves(Screen screen,int dx,int dy,int steps)
        {
            var result=new List<PhaseMove> {new PhaseMove()};var keys=new HashSet<long> {0};double det=screen.Ax*screen.By-screen.Ay*screen.Bx;
            for(int u=0;u<steps;u++)for(int v=0;v<steps;v++)
            {
                int x=(int)Math.Round((screen.By*u/(double)steps-screen.Ay*v/(double)steps)/det*dx);
                int y=(int)Math.Round((-screen.Bx*u/(double)steps+screen.Ax*v/(double)steps)/det*dy);
                int xx=(int)Mod(x,Width),yy=(int)Mod(y,Height);long key=(long)yy*Width+xx;
                if(keys.Add(key))result.Add(new PhaseMove {X=xx,Y=yy});
            }
            return result.ToArray();
        }
        private void PairCosts(Screen a,Screen b,ushort[] lutA,ushort[] lutB,DropModel drops,PhaseMove[] moves,double[] costs,CancellationToken cancel)
        {
            int samples=Math.Max(lutA.Length,lutB.Length),levels=drops.Values.Length-1;
            const int eventBatch=262144; // Memory partition only; every event is evaluated.
            var events=new List<PairEvent>(Math.Min(eventBatch,checked(samples*Math.Min(levels*levels,4))));
            for(int sample=0;sample<samples;sample++)
            {
                if((sample&1023)==0)cancel.ThrowIfCancellationRequested();
                int va=lutA[(int)((long)sample*(lutA.Length-1)/(samples-1))],vb=lutB[(int)((long)sample*(lutB.Length-1)/(samples-1))];
                for(int i=1;i<=levels;i++)for(int j=1;j<=levels;j++)
                {
                    int x=a.Tone.Cut(va,i),y=b.Tone.Cut(vb,j);if(x==0 || y==0)continue;
                    double weight=(drops.Values[i]-drops.Values[i-1])/(double)65535*(drops.Values[j]-drops.Values[j-1])/65535/samples;
                    events.Add(new PairEvent {X=x,Y=y,Weight=weight});
                    if(events.Count==eventBatch){EvaluateEvents(events,a.Thresholds,b.Thresholds,moves,costs,cancel);events.Clear();}
                }
            }
            if(events.Count>0)EvaluateEvents(events,a.Thresholds,b.Thresholds,moves,costs,cancel);
        }
        private void EvaluateEvents(List<PairEvent> source,ushort[] a,ushort[] b,PhaseMove[] moves,double[] costs,CancellationToken cancel)
        {
            var events=source.ToArray();Array.Sort(events,(p,q)=>q.X.CompareTo(p.X));
            // Shifted A thresholds have the same histogram. Sweep the events
            // once for several moves, retaining each move's original descending
            // (A,B) accumulation order. Memory batching never drops a move.
            int batchSize=Math.Max(1,(int)Math.Min(moves.Length,16L*1024*1024/(4L*Count)));
            var queries=new uint[batchSize][];for(int i=0;i<batchSize;i++)queries[i]=new uint[Count];
            var scratch=Count>=16384?new uint[Count]:null;var bins=scratch==null?null:new int[65536];
            var tree=new double[65537];var positions=new int[batchSize];var localCosts=new double[batchSize];
            for(int from=0;from<moves.Length;from+=batchSize)
            {
                cancel.ThrowIfCancellationRequested();int size=Math.Min(batchSize,moves.Length-from);
                for(int m=0;m<size;m++)
                {
                    FillPhaseQueries(a,b,moves[from+m],queries[m],cancel);
                    SortPhaseQueries(queries[m],scratch,bins,cancel);positions[m]=Count-1;localCosts[m]=0;
                }
                Array.Clear(tree,0,tree.Length);int next=0,q=Count-1;
                while(q>=0)
                {
                    cancel.ThrowIfCancellationRequested();int threshold=(int)(queries[0][q]>>16);
                    while(next<events.Length && events[next].X>threshold)
                    {
                        if((next&4095)==0)cancel.ThrowIfCancellationRequested();
                        var e=events[next++];for(int i=65537-e.Y;i<tree.Length;i+=i&-i)tree[i]+=e.Weight;
                    }
                    for(int m=0;m<size;m++)
                    {
                        int position=positions[m];var values=queries[m];double cost=localCosts[m];
                        while(position>=0 && (values[position]>>16)==threshold)
                        {
                            if((position&4095)==0)cancel.ThrowIfCancellationRequested();
                            for(int i=65536-(int)(values[position]&65535);i>0;i-=i&-i)cost+=tree[i];
                            position--;
                        }
                        localCosts[m]=cost;positions[m]=position;
                    }
                    q=positions[0];
                }
                for(int m=0;m<size;m++)costs[from+m]+=localCosts[m];
            }
        }
        private void FillPhaseQueries(ushort[] a,ushort[] b,PhaseMove move,uint[] queries,CancellationToken cancel)
        {
            for(int y=0;y<Height;y++)
            {
                if((y&127)==0)cancel.ThrowIfCancellationRequested();
                if(Shift!=0)
                {
                    for(int x=0;x<Width;x++){int p=y*Width+x;queries[p]=((uint)a[Index(x+move.X,y+move.Y)]<<16)|b[p];}
                    continue;
                }
                int sourceY=(int)Mod((long)y+move.Y,Height),sourceX=(int)Mod(move.X,Width),row=sourceY*Width,destination=y*Width,split=Width-sourceX;
                for(int x=0;x<split;x++)queries[destination+x]=((uint)a[row+sourceX+x]<<16)|b[destination+x];
                for(int x=split;x<Width;x++)queries[destination+x]=((uint)a[row+x-split]<<16)|b[destination+x];
            }
        }
        private static void SortPhaseQueries(uint[] values,uint[] scratch,int[] bins,CancellationToken cancel)
        {
            if(scratch==null){Array.Sort(values);return;}
            for(int shift=0;shift<32;shift+=16)
            {
                cancel.ThrowIfCancellationRequested();Array.Clear(bins,0,bins.Length);
                foreach(uint value in values)bins[(value>>shift)&65535]++;
                int sum=0;for(int i=0;i<bins.Length;i++){int count=bins[i];bins[i]=sum;sum+=count;}
                foreach(uint value in values)scratch[bins[(value>>shift)&65535]++]=value;
                var swap=values;values=scratch;scratch=swap;
            }
        }
        // Directly testable scalar objective; no hidden phase or level sampling.
        internal double IntegratedOverlap(int a,int b,ushort[] lutA,ushort[] lutB,DropModel drops,CancellationToken cancel)
        {var costs=new double[1];PairCosts(Screens[a],Screens[b],lutA,lutB,drops,new[]{new PhaseMove()},costs,cancel);return costs[0];}
        private static double Fraction(double value)=>value-Math.Floor(value);
    }
}
