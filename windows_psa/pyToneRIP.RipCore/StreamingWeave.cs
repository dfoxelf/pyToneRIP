// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace pyToneRIP.RipCore
{
    public sealed class PhysicalPath
    {
        public string Id {get;set;}
        public int[] Selectors {get;set;}
        public int HeadOffsetRows {get;set;}
        public int AllocationIndex {get;set;}
        internal int? NozzleCount {get;set;}
    }

    public sealed class WeaveGeometry
    {
        public int Width {get;set;}
        public int Height {get;set;}
        public int BitDepth {get;set;}
        public int HorizontalPasses {get;set;}
        public int VerticalPasses {get;set;}=1;
        public int VerticalOversample {get;set;}=1;
        public int Nozzles {get;set;}
        public int NozzlePitchRows {get;set;}
        public int FirstLine {get;set;}
        public int PageHeightRows {get;set;}
        public int InitialFeedRows {get;set;}
        public int VerticalUnits {get;set;}
        public int PrintedVerticalDpi {get;set;}
        public int PhysicalHorizontalDpi {get;set;}
        public int PrintedHorizontalDpi {get;set;}
        public int LeftUnits {get;set;}
        public bool AbsolutePageEdges {get;set;}
        public bool ClipNegativeRows {get;set;}
        internal bool WorkForceGeometry {get;set;}
        internal Action BeforeFirstPass {get;set;}
    }

    /// <summary>A single packed physical row, [path][bit plane][byte].</summary>
    public sealed class PhysicalRow
    {
        public byte[][][] Planes {get;}
        public PhysicalRow(byte[][][] planes) {Planes=planes ?? throw new ArgumentNullException(nameof(planes));}
    }

    public static class StreamingWeave
    {
        private struct PassKey : IComparable<PassKey>
        {
            internal int Pass,Subpass;
            public int CompareTo(PassKey other) {int result=Pass.CompareTo(other.Pass);return result==0 ? Subpass.CompareTo(other.Subpass) : result;}
        }
        private sealed class Buffer
        {
            internal WeaveAssignment Assignment;
            internal int Horizontal;
            internal readonly Dictionary<int,byte[]> Encoded=new Dictionary<int,byte[]>();
            internal bool HasInk;
            internal int MaxNozzle;
        }
        private sealed class FirmwareBlock {internal int Selector,Horizontal;internal byte[] Encoded;}

        public static int Write(Stream output,IEnumerable<PhysicalRow> rows,PhysicalPath[] paths,
                                WeaveGeometry geometry,CancellationToken cancellation=default(CancellationToken))
        {
            if (geometry==null) throw new ArgumentNullException(nameof(geometry));
            return geometry.Nozzles==1 ? WriteFirmware(output,rows,paths,geometry,cancellation)
                                      : WriteHost(output,rows,paths,geometry,cancellation);
        }

        /// <summary>Single-row transport for models whose printer firmware performs the weave.</summary>
        public static int WriteFirmware(Stream output,IEnumerable<PhysicalRow> rows,PhysicalPath[] paths,
                                        WeaveGeometry geometry,CancellationToken cancellation=default(CancellationToken))
        {
            Validate(output,rows,paths,geometry,true);
            var g=geometry;
            if (g.Nozzles!=1 || g.InitialFeedRows!=0) throw new ArgumentException("Firmware weave cannot use a host-head origin.");
            int reduced=(g.Width+g.HorizontalPasses-1)/g.HorizontalPasses;
            int rowBytes=g.BitDepth*((reduced+7)/8),subpasses=g.HorizontalPasses*g.VerticalPasses;
            int[] ordered=Enumerable.Range(0,paths.Length).OrderBy(i=>paths[i].AllocationIndex).ToArray();
            int minOffset=paths.Min(p=>p.HeadOffsetRows),rowNumber=0,last=0,emitted=0;
            long bytesPerRow=Math.Max(1,(long)paths.Length*g.BitDepth*((g.Width+7)/8));
            int bandSize=(int)Math.Max(1,Math.Min(512,32L*1024*1024/bytesPerRow));
            var pending=new SortedDictionary<PassKey,List<FirmwareBlock>>();
            Action<int> flush=threshold=>
            {
                while (pending.Count!=0)
                {
                    var item=pending.First();if (item.Key.Pass>=threshold) break;
                    pending.Remove(item.Key);
                    long advance=(long)(item.Key.Pass-last)*g.VerticalUnits/g.PrintedVerticalDpi;
                    if (advance<0 || advance>uint.MaxValue) throw new InvalidDataException("Non-monotonic firmware feed.");
                    cancellation.ThrowIfCancellationRequested();
                    Escp2Commands.Write(output,Escp2Commands.RelativeVertical((uint)advance));
                    foreach (var block in item.Value)
                    {
                        if (block.Horizontal!=0) Escp2Commands.Write(output,Escp2Commands.AbsoluteHorizontal(checked((uint)block.Horizontal)));
                        Escp2Commands.Write(output,Escp2Commands.RasterHeader(block.Selector,1,g.BitDepth,rowBytes,1));
                        Escp2Commands.Write(output,block.Encoded);output.WriteByte(13);
                    }
                    last=item.Key.Pass;emitted++;
                }
            };
            using (var source=rows.GetEnumerator())
                while (rowNumber<g.Height)
                {
                    var band=new List<PhysicalRow>();int start=rowNumber;
                    while (band.Count<bandSize && rowNumber<g.Height)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (!source.MoveNext() || source.Current.Planes.Length!=paths.Length) throw new InvalidDataException("Physical raster ended early.");
                        band.Add(source.Current);rowNumber++;
                    }
                    foreach (int path in ordered)
                        for (int index=0;index<band.Count;index++)
                        {
                            int logical=g.FirstLine+start+index+paths[path].HeadOffsetRows;
                            if (g.ClipNegativeRows && logical<0) continue;
                            byte[][] split=SplitRow(band[index].Planes[path],g.Width,g.BitDepth,g.HorizontalPasses,g.VerticalPasses);
                            for (int s=0;s<subpasses;s++)
                            {
                                if (!split[s].Any(v=>v!=0)) continue;
                                byte[] encoded=PackBits.Encode(split[s]);var key=new PassKey {Pass=logical,Subpass=s};
                                List<FirmwareBlock> blocks;if (!pending.TryGetValue(key,out blocks)) pending.Add(key,blocks=new List<FirmwareBlock>());
                                int horizontal=g.LeftUnits+(s%g.HorizontalPasses)*(g.PhysicalHorizontalDpi/g.PrintedHorizontalDpi);
                                foreach (int selector in paths[path].Selectors) blocks.Add(new FirmwareBlock {Selector=selector,Horizontal=horizontal,Encoded=encoded});
                            }
                        }
                    flush(g.FirstLine+rowNumber+minOffset);
                    if (rowNumber==g.Height && source.MoveNext()) throw new InvalidDataException("Physical raster contains extra rows.");
                }
            flush(int.MaxValue);return emitted;
        }

        /// <summary>Writes passes as soon as no future input band can add a nozzle row.</summary>
        public static int WriteHost(Stream output,IEnumerable<PhysicalRow> rows,PhysicalPath[] paths,
                                    WeaveGeometry geometry,CancellationToken cancellation=default(CancellationToken))
        {
            Validate(output,rows,paths,geometry);
            var g=geometry;
            int first=g.FirstLine,pageHeight=g.PageHeightRows,initial=g.InitialFeedRows;
            if (g.AbsolutePageEdges) {first+=initial;pageHeight+=initial+g.Nozzles*g.NozzlePitchRows;initial=0;}
            int last=checked(first+g.Height-1+paths.Max(p=>p.HeadOffsetRows));
            int[] jets=paths.Select(path=>path.NozzleCount??g.Nozzles).ToArray();
            bool mergeByPosition=jets.Any(count=>count!=g.Nozzles);
            var maps=jets.Distinct().ToDictionary(count=>count,count=>new SoftWeaveMap(
                g.NozzlePitchRows,count,g.HorizontalPasses*g.VerticalPasses*g.VerticalOversample,
                g.ClipNegativeRows ? Math.Max(0,first) : first,last,pageHeight,cancellation));
            int subpasses=g.HorizontalPasses*g.VerticalPasses;
            const int bandRows=256;
            int bands=(g.Height+bandRows-1)/bandRows;
            var suffix=new int[bands+1];suffix[bands]=int.MaxValue;
            // Geometry-only preflight gives a proven safe flush threshold, without reading source pixels.
            for (int band=0;band<bands;band++)
            {
                cancellation.ThrowIfCancellationRequested();
                int minimum=int.MaxValue;
                for (int y=band*bandRows;y<Math.Min(g.Height,(band+1)*bandRows);y++)
                    for(int path=0;path<paths.Length;path++)
                    {
                        int source=first+y+paths[path].HeadOffsetRows;
                        if (g.ClipNegativeRows && source<0) {minimum=-1;continue;}
                        for (int s=0;s<subpasses;s++)
                        {
                            var assignment=maps[jets[path]].GetRow(source,s,g.WorkForceGeometry);
                            minimum=Math.Min(minimum,mergeByPosition?assignment.LogicalStart:assignment.Pass);
                        }
                    }
                suffix[band]=minimum;
            }
            for (int band=bands-1;band>=0;band--) suffix[band]=Math.Min(suffix[band],suffix[band+1]);
            int reduced=(g.Width+g.HorizontalPasses-1)/g.HorizontalPasses;
            int packedWidth=g.BitDepth*((reduced+7)/8);
            var blank=new byte[packedWidth];byte[] blankEncoded=PackBits.Encode(blank);
            int[] ordered=Enumerable.Range(0,paths.Length).OrderBy(i=>paths[i].AllocationIndex).ToArray();
            var pending=new SortedDictionary<PassKey,Dictionary<int,Buffer>>();
            int lastPass=-initial,emitted=0;
            Action<int> flush=threshold=>
            {
                while (pending.Count!=0)
                {
                    var firstPending=pending.First();
                    if (firstPending.Key.Pass>=threshold) break;
                    pending.Remove(firstPending.Key);
                    Buffer origin=ordered.Where(i=>firstPending.Value.ContainsKey(i)).Select(i=>firstPending.Value[i]).FirstOrDefault(b=>b.HasInk);
                    if (origin==null) continue;
                    long advance=(long)(origin.Assignment.LogicalStart-lastPass)*g.VerticalUnits/g.PrintedVerticalDpi;
                    if (advance<0 || advance>uint.MaxValue) throw new InvalidDataException("Non-monotonic weave feed.");
                    cancellation.ThrowIfCancellationRequested();
                    if(emitted==0) g.BeforeFirstPass?.Invoke();
                    Escp2Commands.Write(output,Escp2Commands.RelativeVertical((uint)advance));
                    foreach (int path in ordered)
                    {
                        Buffer block;
                        if (!firstPending.Value.TryGetValue(path,out block) || !block.HasInk) continue;
                        foreach (int selector in paths[path].Selectors)
                        {
                            if (block.Horizontal!=0) Escp2Commands.Write(output,Escp2Commands.AbsoluteHorizontal(checked((uint)block.Horizontal)));
                            int rowCount=Math.Max(block.MaxNozzle+1,paths[path].NozzleCount??0);
                            Escp2Commands.Write(output,Escp2Commands.RasterHeader(selector,1,g.BitDepth,packedWidth,rowCount));
                            for (int nozzle=0;nozzle<rowCount;nozzle++)
                            {
                                byte[] encoded;
                                Escp2Commands.Write(output,block.Encoded.TryGetValue(nozzle,out encoded) ? encoded : blankEncoded);
                            }
                            output.WriteByte(13);
                        }
                    }
                    lastPass=origin.Assignment.LogicalStart;emitted++;
                }
            };
            int rowNumber=0;
            foreach (PhysicalRow row in rows)
            {
                cancellation.ThrowIfCancellationRequested();
                if (rowNumber>=g.Height || row.Planes.Length!=paths.Length) throw new InvalidDataException("Physical row count mismatch.");
                for (int path=0;path<paths.Length;path++)
                {
                    int source=first+rowNumber+paths[path].HeadOffsetRows;
                    if (g.ClipNegativeRows && source<0) continue;
                    byte[][] split=SplitRow(row.Planes[path],g.Width,g.BitDepth,g.HorizontalPasses,g.VerticalPasses);
                    for (int s=0;s<subpasses;s++)
                    {
                        WeaveAssignment assignment=maps[jets[path]].GetRow(source,s,g.WorkForceGeometry);
                        var key=new PassKey {Pass=mergeByPosition?assignment.LogicalStart:assignment.Pass,Subpass=s};
                        Dictionary<int,Buffer> pass;
                        if (!pending.TryGetValue(key,out pass)) pending.Add(key,pass=new Dictionary<int,Buffer>());
                        Buffer buffer;
                        if (!pass.TryGetValue(path,out buffer))
                        {
                            buffer=new Buffer {Assignment=assignment,Horizontal=g.LeftUnits+(s%g.HorizontalPasses)*(g.PhysicalHorizontalDpi/g.PrintedHorizontalDpi)};
                            pass.Add(path,buffer);
                        }
                        if (assignment.Nozzle<0 || assignment.Nozzle>=jets[path] || buffer.Encoded.ContainsKey(assignment.Nozzle)) throw new InvalidDataException("Invalid or duplicate nozzle assignment.");
                        bool active=false;foreach (byte value in split[s]) if (value!=0) {active=true;break;}
                        buffer.Encoded.Add(assignment.Nozzle,active ? PackBits.Encode(split[s]) : blankEncoded);
                        buffer.HasInk|=active;buffer.MaxNozzle=Math.Max(buffer.MaxNozzle,assignment.Nozzle);
                    }
                }
                rowNumber++;
                if (rowNumber%bandRows==0) flush(suffix[rowNumber/bandRows]);
            }
            if (rowNumber!=g.Height) throw new InvalidDataException("Physical raster ended early.");
            flush(int.MaxValue);
            return emitted;
        }

        public static byte[][] SplitRow(byte[][] planes,int width,int bitDepth,int horizontal,int vertical)
        {
            if (planes==null || (bitDepth!=1 && bitDepth!=2) || planes.Length!=bitDepth || width<=0 || horizontal<=0 || vertical<=0) throw new ArgumentException("Invalid physical row.");
            int sourceBytes=(width+7)/8;
            foreach (byte[] plane in planes) if (plane==null || plane.Length!=sourceBytes) throw new ArgumentException("Invalid bit-plane width.");
            int reduced=(width+horizontal-1)/horizontal;
            var result=Enumerable.Range(0,horizontal*vertical).Select(i=>new byte[bitDepth*((reduced+7)/8)]).ToArray();
            for (int h=0;h<horizontal;h++)
            {
                int active=0;
                for (int rx=0;rx<reduced;rx++)
                {
                    int sx=h+rx*horizontal;if (sx>=width) continue;
                    int mask=0x80>>(sx&7),code=0;
                    for (int b=0;b<bitDepth;b++) if ((planes[b][sx>>3]&mask)!=0) code|=1<<b;
                    if (code==0) continue;
                    int target=(active++%vertical)*horizontal+h;
                    if (bitDepth==1) result[target][rx>>3]|=(byte)(0x80>>(rx&7));
                    else result[target][rx>>2]|=(byte)(code<<(6-2*(rx&3)));
                }
            }
            return result;
        }

        private static void Validate(Stream output,IEnumerable<PhysicalRow> rows,PhysicalPath[] paths,WeaveGeometry g,bool firmware=false)
        {
            if (output==null || !output.CanWrite || rows==null || paths==null || paths.Length==0 || g==null) throw new ArgumentException("Invalid weave pipeline.");
            if (g.Width<=0 || g.Height<=0 || (g.BitDepth!=1 && g.BitDepth!=2) || g.HorizontalPasses<=0 || g.VerticalPasses<=0 || g.VerticalOversample<=0 || g.Nozzles<(firmware ? 1 : 2) || g.NozzlePitchRows<=0 || g.VerticalUnits<=0 || g.PrintedVerticalDpi<=0 || g.PhysicalHorizontalDpi<=0 || g.PrintedHorizontalDpi<=0 || g.InitialFeedRows<0 || g.LeftUnits<0) throw new ArgumentException("Invalid host-weave geometry.");
            if (!g.WorkForceGeometry && (g.HorizontalPasses&(g.HorizontalPasses-1))!=0) throw new ArgumentException("Horizontal pass count must be a power of two.");
            if (paths.Any(p=>p==null || p.Selectors==null || p.Selectors.Length==0 || p.Selectors.Any(s=>s<0 || s>255))) throw new ArgumentException("Invalid physical selectors.");
        }
    }
}
