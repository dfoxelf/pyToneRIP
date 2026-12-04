// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;

namespace pyToneRIP.RipCore
{
    /// <summary>Illustrative inspection colors, independent of screening and printing.</summary>
    public static class ScreenDisplayPalette
    {
        public static byte[][] Create(double[] drops,byte[][] colors,bool[] visible,bool monochrome,double[] strengths)
        {
            if(drops==null||colors==null||visible==null||strengths==null||colors.Length!=visible.Length||colors.Length!=strengths.Length)throw new ArgumentException("Invalid inspection colors.");
            var result=new byte[colors.Length][];
            for(int c=0;c<colors.Length;c++)
            {
                if(colors[c]==null||colors[c].Length!=3||double.IsNaN(strengths[c])||double.IsInfinity(strengths[c])||strengths[c]<0||strengths[c]>100)throw new ArgumentException("Relative ink strength must be 0–100%.");
                result[c]=new byte[(drops.Length+1)*3];
                for(int code=0;code<=drops.Length;code++)for(int rgb=0;rgb<3;rgb++)
                {
                    double amount=code==0||!visible[c]?0:drops[code-1];
                    double absorption=monochrome?255*strengths[c]/100.0:255-colors[c][rgb];
                    result[c][code*3+rgb]=(byte)Math.Round(255-amount*absorption);
                }
            }
            return result;
        }
    }
}
