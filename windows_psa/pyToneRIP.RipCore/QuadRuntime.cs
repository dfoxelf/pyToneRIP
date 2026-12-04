// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace pyToneRIP.RipCore
{
    /// <summary>Independent 8-bit and continuous 16-bit calibration composition.</summary>
    public sealed class QuadRuntime
    {
        private readonly QuadProfile[] profiles;
        private readonly int[][] weights;
        private readonly bool split;
        private readonly int gamma, inkLimit;
        private readonly double density;

        public QuadRuntime(QuadProfile[] profiles, int[] highlights, int[] midtones, int[] shadows,
                           bool splitTone, int gamma, int inkLimit, double density)
        {
            if (profiles == null || profiles.Length < 1 || profiles.Length > 3 || profiles.Any(p => p == null)) throw new ArgumentException("One to three profiles are required.", nameof(profiles));
            if (gamma < -15 || gamma > 15) throw new ArgumentOutOfRangeException(nameof(gamma));
            if (inkLimit < -50 || inkLimit > 50) throw new ArgumentOutOfRangeException(nameof(inkLimit));
            if (double.IsNaN(density) || double.IsInfinity(density) || density < 0) throw new ArgumentOutOfRangeException(nameof(density));
            var names = new HashSet<string>(profiles[0].InkNames, StringComparer.Ordinal);
            if (profiles.Any(p => !names.SetEquals(p.InkNames))) throw new ArgumentException("Profiles use different logical inks.");
            weights = new[] { highlights, midtones, shadows }.Select(w =>
            {
                if (w == null || w.Length != profiles.Length || w.Any(x => x < 0 || x > 100) || w.Sum() != 100) throw new ArgumentException("Profile weights must sum to 100.");
                return (int[])w.Clone();
            }).ToArray();
            this.profiles = (QuadProfile[])profiles.Clone();
            split = splitTone;
            this.gamma = gamma;
            this.inkLimit = inkLimit;
            this.density = density;
        }

        public ushort[] Compile8(string ink)
        {
            var result = new ushort[256];
            double exponent = Math.Log(.5 + gamma / 100.0) / Math.Log(.5);
            for (int code = 0; code < result.Length; code++)
            {
                int adjusted = gamma == 0 || code == 0 || code == 255 ? code : (int)Math.Floor(255 * Math.Pow(code / 255.0, exponent) + .5);
                long weighted = 0;
                int denominator = !split ? 1 : code <= 128 ? 128 : 127;
                for (int p = 0; p < profiles.Length; p++)
                {
                    int weight = !split ? weights[0][p] : code <= 128
                        ? weights[0][p] * (128 - code) + weights[1][p] * code
                        : weights[1][p] * (255 - code) + weights[2][p] * (code - 128);
                    weighted += (long)profiles[p].Sample(ink, adjusted) * weight;
                }
                long value = (weighted + 100L * denominator / 2) / (100L * denominator);
                if (inkLimit != 0) value = Math.Min(65535, (value * (100 + inkLimit) + 50) / 100);
                result[code] = Quantize(value * density);
            }
            return result;
        }

        public ushort[] Compile16(string ink)
        {
            return CompileContinuous(profiles, weights, split, gamma, inkLimit, density, ink);
        }

        public static ushort[] CompileRaw16(int gamma, int inkLimit, double density)
        {
            if (gamma < -15 || gamma > 15 || inkLimit < -50 || inkLimit > 50 || double.IsNaN(density) || double.IsInfinity(density) || density < 0) throw new ArgumentOutOfRangeException();
            return CompileContinuous(null, new[] { new[] { 100 }, new[] { 100 }, new[] { 100 } }, false, gamma, inkLimit, density, null);
        }

        public static ushort[] CompileRaw8(int gamma,int inkLimit,double density)
        {
            if(gamma < -15 || gamma > 15 || inkLimit < -50 || inkLimit > 50 || double.IsNaN(density) || double.IsInfinity(density) || density<0) throw new ArgumentOutOfRangeException();
            var result=new ushort[256];double exponent=Math.Log(.5+gamma/100.0)/Math.Log(.5);
            for(int code=0;code<256;code++)
            {
                int adjusted=gamma==0 || code==0 || code==255?code:(int)Math.Floor(255*Math.Pow(code/255.0,exponent)+.5);
                long value=adjusted*257L;
                if(inkLimit!=0) value=Math.Min(65535,(value*(100+inkLimit)+50)/100);
                result[code]=Quantize(value*density);
            }
            return result;
        }

        private static ushort[] CompileContinuous(QuadProfile[] profiles, int[][] weights, bool split, int gamma, int inkLimit, double density, string ink)
        {
            var result = new ushort[65536];
            double exponent = Math.Log(.5 + gamma / 100.0) / Math.Log(.5);
            double midpoint = 128.0 / 255.0;
            for (int code = 0; code < result.Length; code++)
            {
                double tone = code / 65535.0;
                double adjusted = gamma == 0 ? tone : Math.Pow(tone, exponent);
                double position = adjusted * 255.0;
                int index = Math.Min(254, (int)position);
                double fraction = position - index;
                double amount = 0;
                for (int p = 0; p < (profiles == null ? 1 : profiles.Length); p++)
                {
                    double value = profiles == null ? adjusted * 65535.0
                        : profiles[p].Sample(ink, index) * (1.0 - fraction) + profiles[p].Sample(ink, index + 1) * fraction;
                    double weight;
                    if (!split) weight = weights[0][p];
                    else if (tone <= midpoint)
                    {
                        double f = tone / midpoint;
                        weight = weights[0][p] * (1.0 - f) + weights[1][p] * f;
                    }
                    else
                    {
                        double f = (tone - midpoint) / (1.0 - midpoint);
                        weight = weights[1][p] * (1.0 - f) + weights[2][p] * f;
                    }
                    amount += value * weight / 100.0;
                }
                amount *= 1.0 + inkLimit / 100.0;
                amount = Math.Min(65535.0, amount);
                result[code] = Quantize(amount * density);
            }
            return result;
        }

        private static ushort Quantize(double value) => (ushort)Math.Floor(Math.Max(0, Math.Min(65535, value)) + .5);
    }
}
