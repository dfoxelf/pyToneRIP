// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
namespace pyToneRIP.RipCore
{
    public sealed class ThresholdMatrixResources
    {
        private readonly Func<string,Stream> open;
        private readonly Dictionary<string,ThresholdMatrix> cache=new Dictionary<string,ThresholdMatrix>(StringComparer.Ordinal);
        public ThresholdMatrixResources(Func<string,Stream> openResource=null)
        {
            open=openResource??(name=>typeof(ThresholdMatrixResources).Assembly.GetManifestResourceStream("pyToneRIP.RipCore.Data."+name)??throw new FileNotFoundException("Dither resource is missing.",name));
        }
        public ThresholdMatrix Select(HalftoneKind algorithm,string modeMatrix)
        {
            if(algorithm==HalftoneKind.Fast || algorithm==HalftoneKind.VeryFast) return Load("fast");
            if(algorithm>=HalftoneKind.Ostromoukhov) return null;
            return Load((algorithm==HalftoneKind.BlueNoise?"blue:":"ordered:")+modeMatrix);
        }
        internal ThresholdMatrix SelectHybridEvenTone(int dpiX,int dpiY)
        {
            if(dpiX<=0 || dpiY<=0) throw new ArgumentOutOfRangeException(nameof(dpiX));
            int aspect=Math.Max(dpiX,dpiY)/Math.Min(dpiX,dpiY);
            aspect=aspect>=3?4:aspect;
            var threshold=Load("ordered:matrix-"+aspect+"x1");
            return dpiY/dpiX>1 ? threshold.Transpose() : threshold;
        }
        public ThresholdMatrix Load(string id)
        {
            lock(cache)
            {
                ThresholdMatrix result;if(cache.TryGetValue(id,out result)) return result;
                if(id=="fast") result=ThresholdMatrix.Fast();
                else if(id=="ordered:matrix-1x2") result=Load("ordered:matrix-2x1").Transpose();
                else if(id=="blue:matrix-1x2") result=Load("blue:matrix-2x1").Transpose();
                else if(id=="ordered:matrix-2x1")
                {
                    var values=new List<ushort>(65693);
                    for(int i=0;i<28;i++) using(var stream=open("matrix_2x1_"+i.ToString("00",CultureInfo.InvariantCulture)+".txt")) using(var reader=new StreamReader(stream,Encoding.ASCII)) Parse(reader.ReadToEnd(),values);
                    result=Ordered(367,179,values,"1dc9749afefba8fc55075f4b6254035cfc718bdc275f47b4da2b165cb9316219");
                }
                else if(id=="ordered:matrix-1x1" || id=="ordered:matrix-4x1")
                {
                    bool square=id.EndsWith("1x1",StringComparison.Ordinal);var document=new XmlDocument {XmlResolver=null};
                    using(var stream=open(square?"matrix-1x1.xml":"matrix-4x1.xml")) using(var reader=XmlReader.Create(stream,new XmlReaderSettings {DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=2*1024*1024})) document.Load(reader);
                    var ns=new XmlNamespaceManager(document.NameTable);ns.AddNamespace("g","http://gimp-print.sourceforge.net/xsd/gp.xsd-1.0");
                    var sequence=document.SelectSingleNode("/g:gutenprint/g:dither-matrix/g:array/g:sequence",ns)??throw new InvalidDataException("Dither matrix sequence is missing.");
                    var values=new List<ushort>();Parse(sequence.InnerText,values);
                    result=Ordered(square?257:509,square?257:131,values,square?"f0e4eae669c1b1b47eb4877445395db5f37ad29cba3abc568e4e9863767c4326":"e5586d5b9676c0c4179d09c1b26f2b868a1e395c840593c4d296994eef738afe");
                }
                else if(id.StartsWith("blue:",StringComparison.Ordinal))
                {
                    string name,hash;int w,h;
                    switch(id)
                    {
                        case "blue:matrix-1x1":name="blue-noise-vac-128.u16le";w=h=128;hash="b0f507a80f97147ede3d9b975800af1502843461069dcd9eb9bc1155de5df77f";break;
                        case "blue:matrix-2x1":name="blue-noise-vac-2x1-182x91.u16le";w=182;h=91;hash="0efa18e5b55dbe6a36dec127ac7ffcb5275647fb7384e36971a81add8dd64413";break;
                        case "blue:matrix-4x1":name="blue-noise-vac-4x1-256x64.u16le";w=256;h=64;hash="0637637b7006751caacc0602ca5316300438c41563c15dc64575f22d2944450a";break;
                        default:throw new ArgumentException("Unknown Blue Noise aspect matrix: "+id);
                    }
                    byte[] bytes=new byte[checked(w*h*2)];
                    using(var stream=open(name))
                    {
                        int offset=0,n;while(offset<bytes.Length && (n=stream.Read(bytes,offset,bytes.Length-offset))>0) offset+=n;
                        if(offset!=bytes.Length || stream.ReadByte()!=-1) throw new InvalidDataException("Blue Noise resource size mismatch.");
                    }
                    result=ThresholdMatrix.FromRanks(w,h,bytes,hash);
                }
                else throw new ArgumentException("Unknown dither matrix: "+id);
                cache.Add(id,result);return result;
            }
        }
        private static void Parse(string text,List<ushort> values)
        {
            foreach(string token in text.Split((char[])null,StringSplitOptions.RemoveEmptyEntries)) values.Add(ushort.Parse(token,NumberStyles.None,CultureInfo.InvariantCulture));
        }
        private static ThresholdMatrix Ordered(int width,int height,List<ushort> values,string expected)
        {
            if(values.Count!=width*height) throw new InvalidDataException("Ordered matrix sample count mismatch.");
            byte[] bytes=new byte[values.Count*2];for(int i=0;i<values.Count;i++) {bytes[2*i]=(byte)values[i];bytes[2*i+1]=(byte)(values[i]>>8);}
            using(var sha=SHA256.Create()) if(!string.Equals(BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-",""),expected,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Ordered matrix source hash mismatch.");
            return new ThresholdMatrix(width,height,values.ToArray());
        }
    }
}
