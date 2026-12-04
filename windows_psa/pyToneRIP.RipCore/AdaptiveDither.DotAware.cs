// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Threading;

namespace pyToneRIP.RipCore
{
    public sealed partial class AdaptiveDither
    {
        private readonly DotAwareState dotState;
        private readonly QuadRangePriority rangePriority;
        private sealed class DotAwareState
        {
            internal long[][] Previous,Current;
            internal long[] PreviousTotal,CurrentTotal;
            internal readonly long[] Original,Adjusted,Candidate,Quantum;
            internal readonly int[] Selected,Proposed;
            internal readonly bool[] Done;
            internal readonly double[] Neighbours;
            internal DotAwareState(int count,int width)
            {
                Previous=Errors(count,width);Current=Errors(count,width);
                PreviousTotal=new long[width+2];CurrentTotal=new long[width+2];
                Original=new long[count];Adjusted=new long[count];Candidate=new long[count];Quantum=new long[count];
                Selected=new int[count];Proposed=new int[count];Done=new bool[count];Neighbours=new double[count];
            }
        }
        // Project extension of the paired adaptive ED kernel. All channels share
        // a causal occupancy field. Quantum is the existing adaptive drop volume,
        // not a measured optical-density or physical dot-gain model.
        private void ScanDotAware(Group group,ushort[][] codes,ushort[][] luts,byte[][][] output,CancellationToken cancellation)
        {
            var s=dotState;int count=channelCount;
            rangePriority?.Prepare(luts);
            int direction=serpentine&&((y+row+scanYOffset)&1)!=0?-1:1;
            Array.Clear(s.CurrentTotal,0,s.CurrentTotal.Length);
            for(int c=0;c<count;c++)Array.Clear(s.Current[c],0,s.Current[c].Length);
            long maximum=((levels[levels.Length-1]>>8)&255)*257;
            for(int column=direction<0?width-1:0;column>=0&&column<width;column+=direction)
            {
                if((column&2047)==0)cancellation.ThrowIfCancellationRequested();
                int index=column+1,behind=index-direction;
                for(int c=0;c<count;c++)
                {
                    long original=luts[c][codes[c][column]]>>1;
                    s.Original[c]=original;s.Adjusted[c]=original-group.Current[c][index];
                    long noise=0;
                    if(original!=0)
                    {
                        group.Random=unchecked(group.Random*0x343fd+0x269ec3);
                        long entry=levels[256+(original>>8)];
                        noise=((group.Random>>16)&255)*((entry>>16)&255);
                    }
                    s.Candidate[c]=s.Adjusted[c]-noise;s.Selected[c]=0;s.Proposed[c]=0;s.Quantum[c]=0;
                    s.Done[c]=original==0;
                    if(!s.Done[c]&&s.Candidate[c]>0)Select(s.Candidate[c],out s.Quantum[c],out s.Proposed[c]);
                    // Soft repulsion from other channels in the causal 3x2
                    // neighbourhood. Own-channel dots do not create this penalty.
                    s.Neighbours[c]=.125*(s.CurrentTotal[behind]-s.Current[c][behind])
                        +.125*(s.PreviousTotal[index]-s.Previous[c][index])
                        +.0625*(s.PreviousTotal[index-1]-s.Previous[c][index-1]
                            +s.PreviousTotal[index+1]-s.Previous[c][index+1]);
                }
                long occupied=0;int first=(int)((group.Random>>16)%(uint)count);
                for(int pass=0;pass<count;pass++)
                {
                    int best=-1;double priority=0;
                    for(int n=0;n<count;n++)
                    {
                        int c=(first+n)%count;if(s.Done[c]||s.Quantum[c]==0)continue;
                        // Saturated channels must remain solid. At intermediate
                        // tones, accumulated ED error can overcome the soft cost,
                        // allowing necessary overlaps rather than clipping ink.
                        double score=s.Original[c]>=maximum?double.PositiveInfinity
                            :(s.Candidate[c]-.75*occupied-s.Neighbours[c])/s.Quantum[c];
                        if(rangePriority!=null)score*=rangePriority.Weight(c,codes[c][column]);
                        if(score>priority){priority=score;best=c;}
                    }
                    if(best<0)break;
                    s.Done[best]=true;s.Selected[best]=s.Proposed[best];
                    occupied+=s.Quantum[best];s.Current[best][index]=s.Quantum[best];
                }
                s.CurrentTotal[index]=occupied;
                for(int c=0;c<count;c++)
                {
                    int code=s.Selected[c];
                    for(int b=0;b<bitDepth;b++)if((code&(1<<b))!=0)output[c][b][(x+column)>>3]|=(byte)(0x80>>((x+column)&7));
                    long residual=s.Current[c][index]-s.Adjusted[c];
                    long half=residual>>1,quarter=half>>1,sixteenth=quarter>>2;
                    long adaptive=(residual<=16383?residual:Math.Max(32767-residual,0))>>2;
                    int neighbour=column+direction;
                    if(neighbour>=0&&neighbour<width){group.Current[c][neighbour+1]+=adaptive-sixteenth+half;group.Next[c][neighbour+1]+=sixteenth;}
                    neighbour=column-direction;
                    if(neighbour>=0&&neighbour<width)group.Next[c][neighbour+1]+=quarter-sixteenth;
                    group.Next[c][index]+=residual+sixteenth-adaptive-quarter-half;
                }
            }
            var swap=s.Previous;s.Previous=s.Current;s.Current=swap;
            var total=s.PreviousTotal;s.PreviousTotal=s.CurrentTotal;s.CurrentTotal=total;
        }
    }
}
