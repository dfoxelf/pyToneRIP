// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Linq;
using System.Threading;

namespace pyToneRIP.RipCore
{
    /// <summary>Restartable native-pixel inspection of the production pipeline. No printer transport.</summary>
    public sealed partial class ScreenInspection
    {
        private readonly string[] inks;
        private readonly ushort[][] luts;
        private readonly DropModel drops;
        private readonly HalftoneKind kind;
        private readonly int dx,dy;
        private readonly double lpi,angle;
        private readonly ScreenDesignOptions options;
        private readonly object gate=new object();
        private CoordinatedRosetteScreens coordinated;
        private ClusteredVacScreen vac;
        public int Bits {get;}
        public ScreenInspection(string algorithm,string[] inks,ushort[][] luts,double[] dropSizes,int dropBits,
            int dpiX,int dpiY,double lpi,double angle,ScreenDesignOptions options)
        {
            kind=RasterPipeline.ParseAlgorithm(algorithm);
            if((int)kind<13)throw new ArgumentException("The screen editor accepts rosette algorithms only.");
            if(inks==null || luts==null || inks.Length==0 || inks.Length!=luts.Length || luts.Any(v=>v==null))throw new ArgumentException("Invalid channel LUTs.");
            Bits=luts[0].Length==65536?16:8;
            if(luts.Any(v=>v.Length!=(1<<Bits)))throw new ArgumentException("Inconsistent LUT precision.");
            this.inks=(string[])inks.Clone();this.luts=luts.Select(v=>(ushort[])v.Clone()).ToArray();
            drops=new DropModel(dropSizes,dropBits);dx=dpiX;dy=dpiY;this.lpi=lpi;this.angle=angle;
            // The editor owns this snapshot and never mutates it after construction.
            this.options=options??new ScreenDesignOptions();this.options.Validate();
        }
        /// <summary>Returns real packed drop codes unpacked as [channel][row*width+x]. Sources use ordinary gray polarity.</summary>
        public byte[][] Render(IGrayRows source,IGrayRows[] perChannel,int offsetX,int offsetY,CancellationToken cancel)
        {
            if(source==null || source.BitsPerSample!=Bits || source.Width>8192 || source.Height>8192 || (long)source.Width*source.Height>16777216)
                throw new ArgumentException("Invalid inspection raster or precision.");
            lock(gate)
            {
                cancel.ThrowIfCancellationRequested();int width=(source.Width+7)&~7;
                var pipeline=new RasterPipeline(source,inks,luts,Enumerable.Range(0,inks.Length).ToArray(),inks.Length,drops,kind,null,width,
                    xOffset:offsetX,yOffset:offsetY,channelSources:perChannel,rasterDpiX:dx,rasterDpiY:dy,rosetteLpi:lpi,rosetteAngle:angle)
                    {ScreenDesign=options,CoordinatedScreens=coordinated,ClusteredVac=vac};
                var result=inks.Select(_=>new byte[source.Width*source.Height]).ToArray();int y=0;
                foreach(var row in pipeline.ReadRows(cancel))
                {
                    for(int c=0;c<inks.Length;c++)for(int x=0;x<source.Width;x++)
                    {
                        int code=0;for(int b=0;b<drops.BitDepth;b++)if((row.Planes[c][b][x>>3]&(0x80>>(x&7)))!=0)code|=1<<b;
                        result[c][y*source.Width+x]=(byte)code;
                    }
                    y++;
                }
                coordinated=pipeline.CoordinatedScreens;vac=pipeline.ClusteredVac;return result;
            }
        }
        public string[] Describe()
        {
            lock(gate)
            {
                if(coordinated!=null)return coordinated.Screens.Select((s,i)=>s==null?inks[i]+": inactive":string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "{0}: {1:0.###} LPI / {2:0.###}°; {3} × {4} px",inks[i],s.Frequency,s.Angle,coordinated.Width,coordinated.Height)).ToArray();
                return new[]{kind==HalftoneKind.AmClusteredVac?"CV&C: "+lpi+" LPI / "+angle+"°":"Analytic screens: requested angles and ruling; native raster sampling."};
            }
        }
    }
}
