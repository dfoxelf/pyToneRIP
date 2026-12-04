// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Threading;

namespace pyToneRIP.RipCore
{
    /// <summary>Round clustered AM screening on a physical, rotated lattice.
    /// Nested drop transitions grow the cluster with variable-drop edges.
    /// Q32 coordinates make row/chunk boundaries independent of rounding.</summary>
    public sealed class AmRosetteDither
    {
        private const double Turn=4294967296.0;
        private const int Side=256;
        private static readonly Lazy<ushort[]> curve=new Lazy<ushort[]>(BuildRoundCurve);
        private static readonly Lazy<ushort[]> simpleCurve=new Lazy<ushort[]>(()=>BuildRoundCurve(true));
        private static readonly Lazy<ThresholdMatrix> noise=new Lazy<ThresholdMatrix>(()=>new ThresholdMatrixResources().Load("blue:matrix-1x1"));
        private readonly uint ux,uy,vx,vy,centerU,centerV;
        private readonly long signedUx,signedUy,signedVx,signedVy,signedCenterU,signedCenterV;
        private readonly int minimumArea;
        private readonly ThresholdMatrix hybridNoise;
        private readonly int xOffset,yOffset;
        private readonly DropModel drops;
        private readonly CoordinatedRosetteScreens coordinated;
        private readonly int coordinatedChannel;
        private readonly ClusteredVacScreen clusteredVac;
        private readonly bool simpleRound;
        private readonly ClusteredDropControl advancedTone;
        internal AmRosetteDither(DropModel drops,ScreenTarget target,ScreenDesignOptions options,int dpiX,int dpiY,int xOffset,int yOffset,bool hybrid)
            :this(drops,"K",dpiX,dpiY,target.Lpi,target.Angle,xOffset,yOffset,hybrid)
        {
            simpleRound=options.DotShape=="simple_round";
            double phase=options.Center=="dot_centered"?.5:0;
            signedCenterU+=SignedPhase(target.PhaseU+phase);signedCenterV+=SignedPhase(target.PhaseV+phase);
            unchecked{centerU=(uint)signedCenterU;centerV=(uint)signedCenterV;}
            if(hybrid && options.MinimumDotPixels>0)
            {
                double area=Math.PI*Math.Pow(options.MinimumDotPixels*target.Lpi/Math.Min(dpiX,dpiY),2)/4;
                if(area>=.5)throw new ArgumentException("The requested minimum hybrid dot exceeds half a screen cell. Reduce its diameter or the ruling.");
                minimumArea=Math.Max(1,(int)Math.Round(65535*area));
            }
            advancedTone=new ClusteredDropControl(drops,options.DropMode=="fixed_max"?0:Math.Min(.5,target.Lpi/Math.Sqrt((double)dpiX*dpiY)));
        }
        internal AmRosetteDither(DropModel drops,ClusteredVacScreen set,int dpiX,int dpiY,double nominalLpi,int xOffset,int yOffset)
        {
            if(drops==null || set==null)throw new ArgumentException("Invalid prepared CV&C screen.");
            this.drops=drops;this.xOffset=xOffset;this.yOffset=yOffset;
            clusteredVac=set;FrequencyLpi=set.Basis.Frequency;AngleDegrees=set.Basis.Angle;
        }
        internal AmRosetteDither(DropModel drops,CoordinatedRosetteScreens set,int channel,int dpiX,int dpiY,double nominalLpi,int xOffset,int yOffset)
            :this(drops,set,channel,xOffset,yOffset) { }
        internal AmRosetteDither(DropModel drops,CoordinatedRosetteScreens set,int channel,int xOffset,int yOffset)
        {
            if(drops==null || set==null || channel<0 || channel>=set.Screens.Length)throw new ArgumentException("Invalid prepared screen.");
            // This path uses the prepared finite lattice, not the analytic AM
            // quantizer, its Q32 coordinates or its four-sample constraint.
            this.drops=drops;this.xOffset=xOffset;this.yOffset=yOffset;
            coordinated=set;coordinatedChannel=channel;FrequencyLpi=set.Screens[channel].Frequency;AngleDegrees=set.Screens[channel].Angle;
        }
        // Inspection view: share immutable prepared tables; change only the coordinate origin.
        internal AmRosetteDither(AmRosetteDither source,int originX,int originY)
        {
            xOffset=originX;yOffset=originY;
            ux=source.ux;
            uy=source.uy;
            vx=source.vx;
            vy=source.vy;
            centerU=source.centerU;
            centerV=source.centerV;
            signedUx=source.signedUx;
            signedUy=source.signedUy;
            signedVx=source.signedVx;
            signedVy=source.signedVy;
            signedCenterU=source.signedCenterU;
            signedCenterV=source.signedCenterV;
            minimumArea=source.minimumArea;
            hybridNoise=source.hybridNoise;
            drops=source.drops;
            coordinated=source.coordinated;
            coordinatedChannel=source.coordinatedChannel;
            clusteredVac=source.clusteredVac;
            simpleRound=source.simpleRound;
            advancedTone=source.advancedTone;
            offsets=source.offsets;
            controls=source.controls;
            FrequencyLpi=source.FrequencyLpi;
            AngleDegrees=source.AngleDegrees;
        }
        private readonly int[] offsets,controls;
        public double FrequencyLpi {get;}
        public double AngleDegrees {get;}
        public double MinimumElementArea=>minimumArea/65535.0;
        public AmRosetteDither(DropModel drops,string ink,int dpiX,int dpiY,double frequencyLpi=150,double baseAngle=45,int xOffset=0,int yOffset=0,bool hybrid=false)
        {
            if(drops==null || string.IsNullOrWhiteSpace(ink)) throw new ArgumentException("AM screen requires drops and an ink.");
            if(dpiX<=0 || dpiY<=0 || double.IsNaN(frequencyLpi) || double.IsInfinity(frequencyLpi)
                || frequencyLpi<10 || frequencyLpi>600 || frequencyLpi>Math.Min(dpiX,dpiY)/4.0)
                throw new ArgumentException("AM line frequency must be 10-600 LPI and allow at least four raster samples per cell in both axes.");
            if(double.IsNaN(baseAngle) || double.IsInfinity(baseAngle) || baseAngle<0 || baseAngle>90)
                throw new ArgumentException("AM base angle must be between 0 and 90 degrees.");
            this.drops=drops;this.xOffset=xOffset;this.yOffset=yOffset;FrequencyLpi=frequencyLpi;
            switch(ink.ToUpperInvariant())
            {
                case "C":case "LC":baseAngle-=30;break;
                case "M":case "LM":case "VM":case "VLM":baseAngle+=30;break;
                case "Y":baseAngle-=45;break;
                // Black/light gray and additional inks share the base lattice.
            }
            AngleDegrees=(baseAngle%90+90)%90;
            double radians=AngleDegrees*Math.PI/180,c=Math.Cos(radians)*frequencyLpi,s=Math.Sin(radians)*frequencyLpi;
            signedUx=SignedPhase(c/dpiX);signedUy=SignedPhase(s/dpiY);signedVx=SignedPhase(-s/dpiX);signedVy=SignedPhase(c/dpiY);
            signedCenterU=SignedPhase(.5*(c/dpiX+s/dpiY));signedCenterV=SignedPhase(.5*(-s/dpiX+c/dpiY));
            unchecked {ux=(uint)signedUx;uy=(uint)signedUy;vx=(uint)signedVx;vy=(uint)signedVy;centerU=(uint)signedCenterU;centerV=(uint)signedCenterV;}
            if(hybrid)
            {
                hybridNoise=noise.Value;
                // An addressable starting core: roughly two coarse-axis raster
                // steps across. This is not a measured paper/ink stability limit.
                minimumArea=Math.Max(1,(int)Math.Round(65535*Math.Min(.20,Math.PI*Math.Pow(frequencyLpi/Math.Min(dpiX,dpiY),2))));
            }
            BuildToneControl(drops,frequencyLpi/Math.Sqrt((double)dpiX*dpiY),out offsets,out controls);
        }
        private static long SignedPhase(double turns)=>(long)Math.Round(turns*Turn,MidpointRounding.ToEven);

        public ushort ThresholdAt(int x,int y)
        {
            if(clusteredVac!=null)return clusteredVac.Thresholds[clusteredVac.Index(x,y)];
            if(coordinated!=null)return coordinated.Screens[coordinatedChannel].Thresholds[coordinated.Index(x,y)];
            unchecked
            {
                uint u=(uint)x*ux+(uint)y*uy+centerU,v=(uint)x*vx+(uint)y*vy+centerV;
                int threshold=RoundThreshold(u,v);
                if(hybridNoise!=null)
                {
                    long fullU=checked((long)x*signedUx+(long)y*signedUy+signedCenterU),fullV=checked((long)x*signedVx+(long)y*signedVy+signedCenterV);
                    threshold=HybridThreshold(threshold,(int)(fullU>>32),(int)(fullV>>32));
                }
                return (ushort)threshold;
            }
        }
        public byte[][] ProcessRow(ushort[] codes,ushort[] lut,int canvasWidth,int x,int y,CancellationToken cancellation=default(CancellationToken))
        {
            if(codes==null || lut==null || (lut.Length!=256 && lut.Length!=65536) || canvasWidth<=0 || canvasWidth%8!=0 || x<0 || y<0 || x>canvasWidth-codes.Length)
                throw new ArgumentException("Invalid AM raster row.");
            int globalX=checked(x+xOffset),globalY=checked(y+yOffset);
            if(clusteredVac!=null)return clusteredVac.ProcessRow(drops,codes,lut,canvasWidth,x,globalX,globalY,cancellation);
            if(coordinated!=null)return coordinated.ProcessRow(coordinatedChannel,drops,codes,lut,canvasWidth,x,y,globalX,globalY,cancellation);
            var output=new byte[drops.BitDepth][];for(int b=0;b<output.Length;b++) output[b]=new byte[canvasWidth/8];
            uint u,v;unchecked {u=(uint)globalX*ux+(uint)globalY*uy+centerU;v=(uint)globalX*vx+(uint)globalY*vy+centerV;}
            ushort[] thresholds=simpleRound?simpleCurve.Value:curve.Value;
            long fullU=0,fullV=0;
            if(hybridNoise!=null) {fullU=checked((long)globalX*signedUx+(long)globalY*signedUy+signedCenterU);fullV=checked((long)globalX*signedVx+(long)globalY*signedVy+signedCenterV);}
            for(int column=0;column<codes.Length;column++)
            {
                if((column&2047)==0) cancellation.ThrowIfCancellationRequested();
                if(codes[column]>=lut.Length) throw new ArgumentException("AM source exceeds LUT precision.");
                int threshold=simpleRound?thresholds[SimpleScoreIndex(Math.Abs(u/2147483648.0-1),Math.Abs(v/2147483648.0-1))]:PixelThreshold(thresholds,u,v);
                if(hybridNoise!=null) threshold=HybridThreshold(threshold,(int)(fullU>>32),(int)(fullV>>32));
                int code=CodeAtThreshold(lut[codes[column]],threshold);
                for(int b=0;b<output.Length;b++) if((code&(1<<b))!=0) output[b][(x+column)>>3]|=(byte)(0x80>>((x+column)&7));
                unchecked {u+=ux;v+=vx;}
                if(hybridNoise!=null) {fullU+=signedUx;fullV+=signedVx;}
            }
            return output;
        }
        private int HybridThreshold(int threshold,int cellX,int cellY)
        {
            if(threshold>=minimumArea && threshold<=65535-minimumArea) return threshold;
            int activation=hybridNoise[cellX&127,cellY&127];
            int level=activation*minimumArea/65535;
            // Keep the AM spot between these limits. At either extreme the
            // whole minimum core/hole has one cell-dependent activation level.
            return threshold<minimumArea?level:65535-minimumArea+level;
        }
        internal int CodeAtThreshold(int value,int threshold)
        {
            if(clusteredVac!=null)return drops.OrderedCode(value,threshold);
            if(coordinated!=null)return coordinated.Screens[coordinatedChannel].Tone.Code(value,threshold);
            if(advancedTone!=null)return advancedTone.Code(value,threshold);
            int control=controls[value];
            for(int level=offsets.Length-1;level>=0;level--)
                if(control>=threshold+offsets[level]) return drops.Codes[level+1];
            return 0;
        }
        private static void BuildToneControl(DropModel drops,double edgeWidth,out int[] offsets,out int[] controls)
        {
            int levels=drops.Values.Length-1;double maximum=drops.Values[levels];
            offsets=new int[levels];var weights=new double[levels];var points=new int[levels*2];
            for(int level=0;level<levels;level++)
            {
                // All levels share one round spot function. Only their nested
                // edge thresholds differ; high coverage does not reset the dot.
                offsets[level]=(int)Math.Round(((drops.Values[level]+drops.Values[level+1])/(2*maximum)-.5)*65535*Math.Min(.5,edgeWidth));
                weights[level]=(drops.Values[level+1]-drops.Values[level])/maximum;
                points[2*level]=offsets[level];points[2*level+1]=65535+offsets[level];
            }
            Array.Sort(points);var cdf=new double[points.Length];
            for(int p=0;p<points.Length;p++)
                for(int level=0;level<levels;level++) cdf[p]+=weights[level]*Math.Max(0,Math.Min(1,(points[p]-offsets[level])/65535.0));
            controls=new int[65536];controls[0]=points[0]-1;controls[65535]=points[points.Length-1];
            int segment=0;
            for(int value=1;value<65535;value++)
            {
                double target=value/65535.0;
                while(segment<points.Length-2 && (cdf[segment+1]<target || cdf[segment+1]<=cdf[segment])) segment++;
                controls[value]=(int)Math.Round(points[segment]+(target-cdf[segment])/(cdf[segment+1]-cdf[segment])*(points[segment+1]-points[segment]));
            }
        }
        private static int ScoreIndex(double a,double b)
        {
            // The round spot changes branches on this diagonal. Its two
            // one-sided scores are opposites; use their midpoint for samples
            // exactly on the boundary, avoiding a systematic diagonal bias.
            if(a+b==1) return 32768;
            double score=a+b<=1?1-a*a-b*b:(1-a)*(1-a)+(1-b)*(1-b)-1;
            return Math.Max(0,Math.Min(65535,(int)Math.Round((1-score)*32767.5)));
        }
        private static ushort PixelThreshold(ushort[] thresholds,uint u,uint v) =>
            thresholds[ScoreIndex(Math.Abs(u/2147483648.0-1),Math.Abs(v/2147483648.0-1))];
        private ushort RoundThreshold(uint u,uint v)=>simpleRound
            ?simpleCurve.Value[SimpleScoreIndex(Math.Abs(u/2147483648.0-1),Math.Abs(v/2147483648.0-1))]:PixelThreshold(curve.Value,u,v);
        private static int SimpleScoreIndex(double a,double b)=>Math.Max(0,Math.Min(65535,(int)Math.Round((a*a+b*b)*32767.5)));

        private static ushort[] BuildRoundCurve()=>BuildRoundCurve(false);
        private static ushort[] BuildRoundCurve(bool simple)
        {
            // Equalize the area of the analytic spot function, rather than
            // snapping physical pixel centers to a 2D texture grid.
            var histogram=new int[65536];
            for(int y=0;y<Side;y++) for(int x=0;x<Side;x++)
            {
                double a=Math.Abs((x+.5)*2/Side-1),b=Math.Abs((y+.5)*2/Side-1);
                histogram[simple?SimpleScoreIndex(a,b):ScoreIndex(a,b)]++;
            }
            var result=new ushort[65536];int previous=0;
            for(int i=0;i<result.Length;i++)
            {
                result[i]=(ushort)Math.Min(65535,previous+histogram[i]/2);
                previous+=histogram[i];
            }
            return result;
        }
    }
}
