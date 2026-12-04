// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace pyToneRIP.RipCore
{
    // Relative-priority heuristic, not inferred Lab or ink concentration.
    // LUT index 0 is the white end and the final index the black end.
    // Squared, peak-normalized contributions suppress weak long tails without
    // imposing an ink-name ordering or cutting off the curves themselves.
    internal sealed class QuadRangePriority
    {
        private ushort[][] source;
        private double[][] weights;
        internal double Weight(int channel,int code)=>weights==null?1:weights[channel][code];
        internal void Prepare(ushort[][] curves)
        {
            bool same=source!=null&&source.Length==curves.Length;
            if(same)for(int c=0;c<curves.Length;c++)if(!ReferenceEquals(source[c],curves[c])){same=false;break;}
            if(same)return;
            source=(ushort[][])curves.Clone();weights=null;
            int count=curves.Length,length=curves[0].Length,active=0;
            var peaks=new double[count];var centres=new double[count];var confidence=new double[count];
            double mean=0,minimum=1,maximum=0;
            for(int c=0;c<count;c++)
            {
                if(curves[c].Length!=length)throw new ArgumentException("Curve precisions differ.");
                for(int i=0;i<length;i++)peaks[c]=Math.Max(peaks[c],curves[c][i]);
                if(peaks[c]==0)continue;
                double mass=0,first=0,second=0;
                for(int i=0;i<length;i++)
                {
                    double v=curves[c][i]/peaks[c],w=v*v,t=i/(double)(length-1);
                    mass+=w;first+=w*t;second+=w*t*t;
                }
                centres[c]=first/mass;
                double variance=Math.Max(0,second/mass-centres[c]*centres[c]);
                confidence[c]=Math.Max(0,1-4*variance);
                mean+=centres[c];minimum=Math.Min(minimum,centres[c]);maximum=Math.Max(maximum,centres[c]);active++;
            }
            // One active channel or indistinguishable ranges need no ranking.
            if(active<2||maximum-minimum<=1.0/255)return;
            mean/=active;double extent=Math.Max(maximum-mean,mean-minimum);
            double certainty=Math.Min(1,(maximum-minimum)/.25);
            weights=new double[count][];for(int c=0;c<count;c++)weights[c]=new double[length];
            for(int i=0;i<length;i++)
            {
                double averageFit=0;
                for(int c=0;c<count;c++)if(peaks[c]>0){double v=curves[c][i]/peaks[c];averageFit+=v*v;}
                averageFit/=active;
                for(int c=0;c<count;c++)
                {
                    if(peaks[c]==0){weights[c][i]=1;continue;}
                    double v=curves[c][i]/peaks[c],fit=v*v,rank=(centres[c]-mean)/extent;
                    // Bounded soft optical-importance and core-range preference.
                    // These weights never scale LUT values, selected drop volumes
                    // or the independently diffused per-channel residuals.
                    weights[c][i]=1+certainty*confidence[c]*(.25*rank+.2*(fit-averageFit));
                }
            }
        }
    }
}
