// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
namespace pyToneRIP.Screening
{
    // Shared by settings UI and managed RIP. Necessary continuous-geometry
    // bounds; passing them does not establish finite-grid feasibility.
    internal static class LatticeScreenConstraints
    {
        internal static double MinimumUpperLpi(string preset,double cutoff,int activeChannels=1)
        {
            if(double.IsNaN(cutoff) || double.IsInfinity(cutoff) || cutoff<=0 || activeChannels<0)throw new ArgumentException("Invalid published screen bound.");
            int[] squared;
            switch(preset)
            {
                case "design":return 0;
                case "octagon_6":squared=new[]{10,10,9,8,5,5};break;
                case "square_7":squared=new[]{5,5,4,8,10,10,13};break;
                case "diamond_6":squared=new[]{5,5,8,4,10,10};break;
                default:throw new ArgumentException("Unknown published screen set.");
            }
            if(activeChannels>squared.Length)throw new ArgumentException("Too many active channels for this published screen set.");
            int maximum=0;for(int i=0;i<activeChannels;i++)maximum=Math.Max(maximum,squared[i]);
            return cutoff*Math.Sqrt(maximum);
        }
    }
}
