// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace pyToneRIP.RipCore
{
    // Independent, explicitly specified screen designers. No proprietary engine
    // is embedded and no bit-identical commercial implementation is claimed.
    internal sealed partial class CoordinatedRosetteScreens
    {
        internal bool ClosedTriplet {get;private set;}
        internal static bool IsPrecision(HalftoneKind kind)=>kind==HalftoneKind.RationalSupercell || kind==HalftoneKind.PrecisionRosette
            || kind==HalftoneKind.AdaptivePrecision || kind==HalftoneKind.BalancedRosette;
        private sealed class Choice
        {
            internal int U,V;
            internal double Frequency,Delta,Cost;
        }
        internal static CoordinatedRosetteScreens BuildPrecision(string[] inks,ushort[][] luts,DropModel drops,int dx,int dy,double lpi,double angle,
            HalftoneKind kind,ScreenDesignOptions settings,CancellationToken cancel,Action<string> progress=null,Action<double[],int,double[],int,int,int> fieldAdd=null)
        {
            if(!IsPrecision(kind))throw new ArgumentException("Unknown precision screen designer.");
            if(inks==null || inks.Length==0 || luts==null || luts.Length!=inks.Length || drops==null || dx<=0 || dy<=0
                || luts.Any(l=>l==null || (l.Length!=256 && l.Length!=65536)) || double.IsNaN(lpi) || double.IsInfinity(lpi) || lpi<10 || lpi>600
                || lpi>Math.Min(dx,dy)/4.0 || double.IsNaN(angle) || double.IsInfinity(angle) || angle<0 || angle>90)
                throw new ArgumentException("Invalid precision screen input.");
            settings=settings??new ScreenDesignOptions();var targets=settings.Resolve(inks,lpi,angle,dx,dy);
            var active=Enumerable.Range(0,inks.Length).Where(i=>luts[i].Any(v=>v!=0)).ToArray();
            int[] primary=Primary(inks,active,settings);bool close=kind!=HalftoneKind.RationalSupercell && primary.Length==3;
            if(close)
            {
                double[] auto=settings.AngleSet=="set_1"?new[]{7.5,37.5,67.5}:settings.AngleSet=="set_2"?new[]{22.5,52.5,82.5}:new[]{15.0,45,75};
                for(int i=0;i<3;i++)if(!settings.Channels.Any(c=>string.Equals(c.Ink,inks[primary[i]],StringComparison.OrdinalIgnoreCase) && c.Angle.HasValue))
                    targets[primary[i]].Angle=ScreenDesignOptions.Mod90(auto[i]+angle-45);
                var occupied=primary.Select(i=>targets[i].Angle).ToList();
                foreach(int i in active.Where(c=>!primary.Contains(c)))
                {
                    bool manual=settings.Channels.Any(c=>string.Equals(c.Ink,inks[i],StringComparison.OrdinalIgnoreCase) && c.Angle.HasValue);
                    if(!manual && occupied.Any(a=>AngleDifference(a,targets[i].Angle)<1e-9))
                    {
                        var sorted=occupied.OrderBy(a=>a).ToArray();double gap=-1,chosen=0;
                        for(int p=0;p<sorted.Length;p++){double next=p+1<sorted.Length?sorted[p+1]:sorted[0]+90;if(next-sorted[p]>gap){gap=next-sorted[p];chosen=(sorted[p]+next)/2;}}
                        targets[i].Angle=ScreenDesignOptions.Mod90(chosen);
                    }
                    occupied.Add(targets[i].Angle);
                }
                close=ClosurePossible(primary,targets,settings);
                if(!close && kind==HalftoneKind.PrecisionRosette)throw new ArgumentException("The main-channel angles and rulings cannot form a closed rosette within these tolerances. Use Rational Supercell AM or widen tolerances.");
            }
            int gcd=Gcd(dx,dy),ax=dx/gcd,ay=dy/gcd;
            int side=Math.Max(1,(int)Math.Ceiling(Math.Sqrt(settings.ToneLevels/(double)ax/ay)));
            Choice[] selected=null;int width=0,height=0;var clock=Stopwatch.StartNew();
            for(;;side=checked(side+1))
            {
                cancel.ThrowIfCancellationRequested();width=checked(side*ax);height=checked(side*ay);
                if((long)width*height>int.MaxValue)throw new ArgumentException("The requested screen tolerances require a threshold domain larger than the managed array limit.");
                double unit=(double)gcd/side;
                var candidates=active.Select(i=>Candidates(targets[i],unit,Math.Min(dx,dy)/4.0,settings,cancel)).ToArray();
                if(candidates.Length==0)selected=new Choice[0];
                else if(candidates.All(c=>c.Count>0))selected=close?SelectClosed(candidates,active,primary,targets,unit,Math.Min(dx,dy)/4.0,settings,cancel):SelectMatched(candidates,settings.FrequencyAccuracy,cancel);
                if(selected!=null)break;
                if(clock.ElapsedMilliseconds>1000){progress?.Invoke("Searching screen angles and matched frequencies; "+width+" x "+height+" positions");clock.Restart();}
            }
            var result=new CoordinatedRosetteScreens(width,0,height,0,dx,dy,inks.Length) {ClosedTriplet=close};
            bool adaptive=kind==HalftoneKind.AdaptivePrecision || kind==HalftoneKind.BalancedRosette;
            double centre=settings.Center=="clear_centered" || (settings.Center=="auto" && kind==HalftoneKind.BalancedRosette)?.5:0;
            var progressGate=new object();var percentages=new int[active.Length];
            Action<int> build=n=>
            {
                Action<string> adaptiveProgress=progress==null?(Action<string>)null:message=>
                {
                    const string prefix="Adaptive round growth: ";int percent;
                    if(!message.StartsWith(prefix,StringComparison.Ordinal) || !int.TryParse(message.Substring(prefix.Length).TrimEnd('%'),out percent))return;
                    lock(progressGate)
                    {
                        percentages[n]=percent;
                        progress("Adaptive round growth: "+percentages.Sum()/Math.Max(1,active.Length)+"%");
                    }
                };
                cancel.ThrowIfCancellationRequested();int channel=active[n];var choice=selected[n];var target=targets[channel];
                double unit=(double)gcd/side;
                var screen=new Screen {A=choice.U,B=choice.V,C=-choice.V,D=choice.U,Ax=choice.U*unit,Ay=choice.V*unit,Bx=-choice.V*unit,By=choice.U*unit,
                    Frequency=choice.Frequency,Angle=ScreenDesignOptions.Mod90(Math.Atan2(choice.V,choice.U)*180/Math.PI),
                    PhaseU=target.PhaseU+centre,PhaseV=target.PhaseV+centre,DotShape=settings.DotShape=="simple_round"?"simple_round":"euclidean_round"};
                screen.Thresholds=adaptive?result.BuildAdaptiveMask(screen,dx,dy,cancel,adaptiveProgress,fieldAdd):result.BuildMask(screen,dx,dy,cancel);
                screen.Tone=new ClusteredDropControl(drops,settings.DropMode=="fixed_max"?0:Math.Min(.5,choice.Frequency/Math.Sqrt((double)dx*dy)));
                result.Screens[channel]=screen;
                lock(progressGate)
                {
                    percentages[n]=100;
                    if(adaptive)progress?.Invoke("Adaptive round growth: "+percentages.Sum()/Math.Max(1,active.Length)+"%");
                    progress?.Invoke("Precision screen "+(n+1)+" / "+active.Length+": "+choice.Frequency.ToString("F3",System.Globalization.CultureInfo.InvariantCulture)+" LPI");
                }
            };
            for(int n=0;n<active.Length;n++)build(n);
            for(int i=0;i<inks.Length;i++)if(result.Screens[i]==null)result.Screens[i]=new Screen {Thresholds=new ushort[result.Count],Tone=new ClusteredDropControl(drops,0)};
            if(kind==HalftoneKind.BalancedRosette)result.BalancePhases(active,primary,targets,luts,drops,dx,dy,settings.PhaseSteps,cancel,progress);
            return result;
        }
        private static List<Choice> Candidates(ScreenTarget target,double unit,double ceiling,ScreenDesignOptions settings,CancellationToken cancel)
        {
            double radius=target.Lpi/unit,theta=target.Angle*Math.PI/180,deviation=settings.FrequencyDeviation/100;
            double reach=radius*(deviation+(1+deviation)*settings.AngleAccuracy*Math.PI/180)+1;
            int loU=(int)Math.Floor(radius*Math.Cos(theta)-reach),hiU=(int)Math.Ceiling(radius*Math.Cos(theta)+reach);
            int loV=(int)Math.Floor(radius*Math.Sin(theta)-reach),hiV=(int)Math.Ceiling(radius*Math.Sin(theta)+reach);
            var result=new List<Choice>();
            for(int u=loU;u<=hiU;u++)
            {
                cancel.ThrowIfCancellationRequested();
                for(int v=loV;v<=hiV;v++){var choice=Candidate(u,v,target,unit,ceiling,settings);if(choice!=null)result.Add(choice);}
            }
            return result.OrderBy(c=>c.Cost).ThenBy(c=>c.U).ThenBy(c=>c.V).ToList();
        }
        private static Choice Candidate(int u,int v,ScreenTarget target,double unit,double ceiling,ScreenDesignOptions settings)
        {
            double frequency=unit*Math.Sqrt((double)u*u+(double)v*v);if(frequency==0 || frequency>ceiling+1e-10)return null;
            double error=AngleDifference(Math.Atan2(v,u)*180/Math.PI,target.Angle),delta=frequency-target.Lpi;
            if(error>settings.AngleAccuracy+1e-10 || Math.Abs(delta)/target.Lpi>settings.FrequencyDeviation/100+1e-12)return null;
            return new Choice {U=u,V=v,Frequency=frequency,Delta=delta,Cost=Math.Pow(error/settings.AngleAccuracy,2)+Math.Pow(delta/(target.Lpi*settings.FrequencyDeviation/100),2)};
        }
        private static Choice[] SelectMatched(List<Choice>[] candidates,double accuracy,CancellationToken cancel)
        {
            var anchors=candidates.SelectMany(c=>c).Select(c=>c.Delta).Distinct().OrderBy(v=>v);Choice[] best=null;double bestCost=double.PositiveInfinity;
            foreach(double anchor in anchors)
            {
                cancel.ThrowIfCancellationRequested();var selected=new Choice[candidates.Length];double cost=0;
                for(int i=0;i<candidates.Length;i++)
                {
                    selected[i]=candidates[i].Where(c=>c.Delta>=anchor-1e-10 && c.Delta<=anchor+accuracy+1e-10).OrderBy(c=>c.Cost).FirstOrDefault();
                    if(selected[i]==null){cost=double.PositiveInfinity;break;}cost+=selected[i].Cost;
                }
                if(cost<bestCost){best=selected;bestCost=cost;}
            }
            return best;
        }
        private static Choice[] SelectClosed(List<Choice>[] candidates,int[] active,int[] primary,ScreenTarget[] targets,double unit,double ceiling,ScreenDesignOptions settings,CancellationToken cancel)
        {
            int a=Array.IndexOf(active,primary[0]),b=Array.IndexOf(active,primary[1]),c=Array.IndexOf(active,primary[2]);
            Choice[] best=null;double bestCost=double.PositiveInfinity;
            foreach(var ca in candidates[a])foreach(var cb0 in candidates[b])for(int rotation=0;rotation<4;rotation++)
            {
                cancel.ThrowIfCancellationRequested();int bu=cb0.U,bv=cb0.V;
                for(int turn=0;turn<rotation;turn++){int swap=bu;bu=-bv;bv=swap;}
                var cb=Candidate(bu,bv,targets[primary[1]],unit,ceiling,settings);var cc=Candidate(ca.U+bu,ca.V+bv,targets[primary[2]],unit,ceiling,settings);
                if(cb==null || cc==null)continue;
                double min=Math.Min(ca.Delta,Math.Min(cb.Delta,cc.Delta)),max=Math.Max(ca.Delta,Math.Max(cb.Delta,cc.Delta));
                if(max-min>settings.FrequencyAccuracy+1e-10)continue;
                var trial=(List<Choice>[])candidates.Clone();trial[a]=new List<Choice>{ca};trial[b]=new List<Choice>{cb};trial[c]=new List<Choice>{cc};
                var selected=SelectMatched(trial,settings.FrequencyAccuracy,cancel);if(selected==null)continue;
                double cost=selected.Sum(v=>v.Cost);if(cost<bestCost){bestCost=cost;best=selected;}
            }
            return best;
        }
        private static bool ClosurePossible(int[] primary,ScreenTarget[] targets,ScreenDesignOptions settings)
        {
            var t=primary.Select(i=>targets[i]).ToArray();double best=double.PositiveInfinity;
            for(int b=0;b<4;b++)for(int c=0;c<4;c++)
            {
                double aa=t[0].Angle*Math.PI/180,bb=(t[1].Angle+90*b)*Math.PI/180,cc=(t[2].Angle+90*c)*Math.PI/180;
                double rx=t[0].Lpi*Math.Cos(aa)+t[1].Lpi*Math.Cos(bb)-t[2].Lpi*Math.Cos(cc),ry=t[0].Lpi*Math.Sin(aa)+t[1].Lpi*Math.Sin(bb)-t[2].Lpi*Math.Sin(cc);
                double ux=Math.Cos(aa)+Math.Cos(bb)-Math.Cos(cc),uy=Math.Sin(aa)+Math.Sin(bb)-Math.Sin(cc),norm=ux*ux+uy*uy;
                double limit=t.Max(v=>v.Lpi)*settings.FrequencyDeviation/100+settings.FrequencyAccuracy;
                double shift=norm==0?0:Math.Max(-limit,Math.Min(limit,-(rx*ux+ry*uy)/norm));
                best=Math.Min(best,Math.Sqrt(Math.Pow(rx+shift*ux,2)+Math.Pow(ry+shift*uy,2)));
            }
            double bound=t.Sum(v=>v.Lpi*(1+settings.FrequencyDeviation/100)*settings.AngleAccuracy*Math.PI/180)+3*settings.FrequencyAccuracy;
            return best<=bound+1e-9;
        }
        private static int[] Primary(string[] inks,int[] active,ScreenDesignOptions settings)
        {
            var requested=settings.Channels.Where(c=>c.Primary).Select(c=>Array.FindIndex(inks,v=>string.Equals(v,c.Ink,StringComparison.OrdinalIgnoreCase))).ToArray();
            if(requested.Length>0)
            {
                if(requested.Length!=3 || requested.Any(i=>!active.Contains(i)))throw new ArgumentException("The three primary screens must refer to active, nonzero QUAD channels.");
                return requested;
            }
            if(active.Length<3)return active;
            var chosen=new[]{-1,-1,-1};string[][] roles={new[]{"C"},new[]{"K","PK","MK"},new[]{"M","VM"}};
            for(int i=0;i<3;i++)chosen[i]=active.Where(c=>roles[i].Contains(inks[c].ToUpperInvariant())).DefaultIfEmpty(-1).First();
            for(int i=0;i<3;i++)if(chosen[i]<0)chosen[i]=active.First(c=>!chosen.Contains(c));return chosen;
        }
        private static double AngleDifference(double a,double b){double d=Math.Abs(a-b)%90;return Math.Min(d,90-d);}
    }
}
