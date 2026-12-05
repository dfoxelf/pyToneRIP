// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
namespace pyToneRIP.RipCore
{
    public static class Escp2PageWriter
    {
        // page has already been normalized for the selected physical feed.
        // paths carry effective offsets on this mode's printed raster grid.
        // A failure never emits the normal page/job trailer.
        public static int Write(Stream output,EpsonProtocolModel model,PrintMode mode,PrintMedia media,PrintablePage page,PrintFeed feed,
            IEnumerable<PhysicalRow> rows,PhysicalPath[] paths,int width,int height,int horizontalOffset=0,int verticalOffset=0,
            bool unidirectional=false,string label="EPSONRIP",IDictionary<string,string> selected=null,string inkConfiguration=null,CancellationToken cancel=default(CancellationToken))
        {
            if(output==null || !output.CanWrite || model==null || mode==null || media==null || page==null || feed==null || rows==null || paths==null || paths.Length==0 || width<=0 || width%8!=0 || height<=0) throw new ArgumentException("Invalid native page pipeline.");
            var n=Escp2ModeCompiler.Compile(mode,model);bool imported=model.Profile!=null && model.BackendFamily!="epson_escp2_model96";
            bool blackOnly=mode.NativeRaster?.IsBlackOnly(paths)==true;
            if(blackOnly) n.NozzleCount=mode.NativeRaster.BlackOnlyNozzleCount.Value;
            bool legacy=!imported && mode.Id=="360x180sw" && media.Id=="PLAIN_NORMAL" && feed.Id=="LowerFront" && horizontalOffset==0 && verticalOffset==0;
            int first,pageHeight,left,initial=0;bool absolute=false,clip=false;NativePageGeometry geometry;NativeJobFrames frames;
            if(imported)
            {
                var origin=EpsonPagePolicy.Origin(model,page,n,feed);first=checked(origin.Top+verticalOffset);initial=EpsonPagePolicy.InitialFeedRows(model,n,page,feed);
                if(Escp2ModeCompiler.NativeEdgePackages.Contains(model.CatalogPackageId??"")) {first=checked(first+initial);initial=0;}
                pageHeight=EpsonPagePolicy.WeavePageHeight(model,page,n,feed);left=checked(origin.Left+Floor((long)horizontalOffset*n.HorizontalUnits,mode.HorizontalDpi));
                geometry=EpsonPagePolicy.Geometry(model,page,n,feed);absolute=EpsonPagePolicy.UsesAbsoluteEdges(model,n);clip=model.CatalogPackageId=="pf--Epson_EcoTank_ET14100" && page.Borderless;
                if(clip) rows=ClipBleed(rows,paths,origin.Top,verticalOffset,width,n.BitDepth,cancel);
                frames=NativeJobFrames.Create(model,mode,media,page,feed,geometry,unidirectional,label,selected,inkConfiguration,blackOnly);
            }
            else
            {
                first=checked(n.PrintedVerticalDpi+verticalOffset);pageHeight=checked(n.PrintedVerticalDpi+Round((page.HeightPoints+10)*n.PrintedVerticalDpi/72));left=Floor((long)horizontalOffset*n.HorizontalUnits,n.PrintedHorizontalDpi);
                geometry=NativePageGeometry.Calculate(page,new PageGeometryOptions {PageUnits=legacy?180:n.PageManagementUnits});
                frames=NativeJobFrames.CreateModel96(model,mode,media,page,feed,geometry,legacy,unidirectional,label,selected);
            }
            bool deferPageSetup=mode.NativeRaster!=null && mode.Id==WorkForceRaster.PhotoFineMode;
            cancel.ThrowIfCancellationRequested();
            if(!deferPageSetup) Escp2Commands.Write(output,frames.Prefix);
            int passes;
            if(legacy) passes=WriteLegacy360(output,rows,paths,width,height,cancel);
            else
            {
                var weave=new WeaveGeometry {Width=width,Height=height,BitDepth=n.BitDepth,HorizontalPasses=n.HorizontalPasses,VerticalPasses=n.VerticalPasses,VerticalOversample=n.VerticalOversample,
                    Nozzles=n.NozzleCount,NozzlePitchRows=n.EffectiveNozzleSeparation,FirstLine=first,PageHeightRows=pageHeight,InitialFeedRows=initial,VerticalUnits=n.VerticalUnits,PrintedVerticalDpi=n.PrintedVerticalDpi,
                    PhysicalHorizontalDpi=n.PhysicalHorizontalDpi,PrintedHorizontalDpi=n.PrintedHorizontalDpi,LeftUnits=left,AbsolutePageEdges=absolute,ClipNegativeRows=clip,
                    BeforeFirstPass=deferPageSetup?(Action)(()=>Escp2Commands.Write(output,frames.Prefix)):null};
                passes=mode.NativeRaster==null ? StreamingWeave.Write(output,rows,paths,weave,cancel)
                    : mode.NativeRaster.Write(output,rows,paths,weave,blackOnly,cancel);
            }
            cancel.ThrowIfCancellationRequested();
            if(passes==0)
            {
                if(deferPageSetup) Escp2Commands.Write(output,frames.Prefix);
                output.WriteByte(10);
            }
            Escp2Commands.Write(output,frames.Trailer);return passes;
        }
        private static IEnumerable<PhysicalRow> ClipBleed(IEnumerable<PhysicalRow> rows,PhysicalPath[] paths,int top,int offset,int width,int bits,CancellationToken cancel)
        {
            int y=0;
            foreach(var row in rows)
            {
                cancel.ThrowIfCancellationRequested();byte[][][] changed=null;
                for(int p=0;p<paths.Length;p++)
                    if((long)y<Math.Max(0L,-(long)top-offset-paths[p].HeadOffsetRows))
                    {
                        if(changed==null) changed=(byte[][][])row.Planes.Clone();changed[p]=new byte[bits][];
                        for(int b=0;b<bits;b++) changed[p][b]=new byte[width/8];
                    }
                yield return changed==null?row:new PhysicalRow(changed);y++;
            }
        }
        private static int WriteLegacy360(Stream output,IEnumerable<PhysicalRow> source,PhysicalPath[] paths,int width,int height,CancellationToken cancel)
        {
            if(paths.Any(p=>p.HeadOffsetRows!=0 || p.Selectors.Length!=1)) throw new ArgumentException("Legacy 360x180 requires the verified single-bank path geometry.");
            int[] order=Enumerable.Range(0,paths.Length).OrderBy(i=>paths[i].AllocationIndex).ToArray();
            int rowBytes=width/8,read=0,band=0,previous=-1,passes=0;
            using(var input=source.GetEnumerator())
                while(read<height)
                {
                    var rows=new List<PhysicalRow>(180);
                    for(int i=0;i<180 && read<height;i++,read++)
                    {
                        cancel.ThrowIfCancellationRequested();if(!input.MoveNext()) throw new EndOfStreamException("Native row producer ended before the declared height.");
                        var row=input.Current;
                        if(row.Planes.Length!=paths.Length || row.Planes.Any(p=>p.Length!=2 || p.Any(bits=>bits.Length!=rowBytes))) throw new InvalidDataException("Invalid legacy physical row.");
                        rows.Add(row);
                    }
                    bool emitted=false;
                    foreach(int path in order)
                    {
                        if(!rows.Any(row=>row.Planes[path].Any(plane=>plane.Any(value=>value!=0)))) continue;
                        if(!emitted) {Escp2Commands.Write(output,Escp2Commands.RelativeVertical(checked((uint)((band-previous)*180))));emitted=true;}
                        Escp2Commands.Write(output,Escp2Commands.RasterHeader(paths[path].Selectors[0],1,2,rowBytes*2,180));
                        var decoded=new byte[rowBytes*2];
                        for(int y=0;y<180;y++)
                        {
                            cancel.ThrowIfCancellationRequested();Array.Clear(decoded,0,decoded.Length);
                            if(y<rows.Count) {Array.Copy(rows[y].Planes[path][0],0,decoded,0,rowBytes);Array.Copy(rows[y].Planes[path][1],0,decoded,rowBytes,rowBytes);}
                            Escp2Commands.Write(output,PackBits.Encode(decoded));
                        }
                        output.WriteByte(13);
                    }
                    if(emitted) {previous=band;passes++;}band++;
                    if(read==height && input.MoveNext()) throw new InvalidDataException("Native row producer exceeded the declared height.");
                }
            return passes;
        }
        private static int Round(double value)=>checked((int)Math.Round(value,MidpointRounding.ToEven));
        private static int Floor(long value,int divisor) {long q=value/divisor,r=value%divisor;return checked((int)(r<0?q-1:q));}
    }
}
