// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
namespace pyToneRIP.RipCore
{
    public sealed class NativeValidationResult
    {
        public long BytesRead {get;internal set;}
        public int Jobs {get;internal set;}
        public long RasterRecords {get;internal set;}
    }
    // Independent bounded protocol reader for the strict offline gate. It
    // consumes compressed rows, not a decoded page or an in-memory PRN file.
    public static class NativeStreamValidator
    {
        public static NativeValidationResult Validate(Stream input,int bitDepth,int maxNozzles,IEnumerable<int> selectors,CancellationToken cancel)
        {
            if(input==null || !input.CanRead || (bitDepth!=1 && bitDepth!=2) || maxNozzles<=0 || selectors==null) throw new ArgumentException("Invalid native validation contract.");
            var allowed=new HashSet<int>(selectors);if(allowed.Count==0) throw new ArgumentException("Native validation requires physical selectors.");
            var reader=new Reader(input,cancel);var result=new NativeValidationResult();bool open=false,remote=false,ready=false;
            int value;
            while((value=reader.Next())>=0)
            {
                if(remote)
                {
                    if(value==27)
                    {
                        if(reader.Required()!=0 || reader.Required()!=0 || reader.Required()!=0) throw new InvalidDataException("Invalid REMOTE1 exit.");remote=false;continue;
                    }
                    int second=reader.Required();if(value<65 || value>90 || second<65 || second>90) throw new InvalidDataException("Invalid REMOTE1 record name.");
                    int length=reader.U16();byte[] payload=reader.Bytes(length);string name=new string(new[] {(char)value,(char)second});
                    if(name=="JS") {if(!ready || open || payload.Length<2 || payload[0]!=0 || payload[payload.Length-1]!=0) throw new InvalidDataException("Invalid native job start.");open=true;ready=false;result.Jobs++;}
                    if(name=="JE") {if(!open || payload.Length!=1 || payload[0]!=0) throw new InvalidDataException("Invalid native job end.");open=false;}
                    continue;
                }
                if(value==0)
                {
                    if(open) throw new InvalidDataException("Packet-mode prefix occurred inside a native job.");
                    byte[] ejl=Escp2Commands.EjlExit();for(int i=1;i<ejl.Length;i++) if(reader.Required()!=ejl[i]) throw new InvalidDataException("Invalid EJL packet-mode exit.");ready=true;continue;
                }
                if(value==10 || value==12 || value==13) {if(!open) throw new InvalidDataException("Paper control occurred outside a native job.");continue;}
                if(value!=27) throw new InvalidDataException("Unexpected data outside an ESC/P2 raster record.");
                int command=reader.Required();if(command==64) continue;
                if(command==85) {int direction=reader.Required();if(!open || direction>1) throw new InvalidDataException("Invalid print direction.");continue;}
                if(command==40)
                {
                    int id=reader.Required(),length=reader.U16();byte[] payload=reader.Bytes(length);
                    if(id=='R')
                    {
                        if(!payload.SequenceEqual(new byte[] {0,82,69,77,79,84,69,49})) throw new InvalidDataException("Invalid REMOTE1 entry.");remote=true;continue;
                    }
                    if(!open) throw new InvalidDataException("Page setup occurred outside a native job.");
                    int expected;
                    switch(id)
                    {
                        case 'G':case 's':expected=1;break;case 'K':case 'e':expected=2;break;
                        case 'D':case 'v':case 'V':case '$':case 'C':expected=4;break;
                        case 'c':case 'S':expected=8;break;case 'U':expected=5;break;
                        case 'm':if(length!=1 && length!=4) throw new InvalidDataException("Invalid print-method dialect.");expected=length;break;
                        case 'i':if(length!=1 && length!=3) throw new InvalidDataException("Invalid firmware weave dialect.");expected=length;break;
                        default:throw new InvalidDataException("Unknown native extended command.");
                    }
                    if(length!=expected) throw new InvalidDataException("Native command payload length differs from its contract.");
                    if(id=='U' && (payload[0]==0 || payload[1]==0 || payload[2]==0 || (payload[3]|payload[4]<<8)==0)) throw new InvalidDataException("Invalid native coordinate grid.");
                    continue;
                }
                if(command!=105 || !open) throw new InvalidDataException("Unknown ESC/P2 command or raster outside a job.");
                int selector=reader.Required(),compression=reader.Required(),bits=reader.Required(),rowBytes=reader.U16(),rows=reader.U16();
                if(!allowed.Contains(selector) || bits!=bitDepth || rowBytes<=0 || rowBytes%bits!=0 || rows<=0 || rows>maxNozzles) throw new InvalidDataException("Native raster selector, bit depth or dimensions differ from the selected printer mode.");
                if(compression==0) reader.Skip(checked((long)rowBytes*rows));
                else if(compression==1)
                {
                    for(int y=0;y<rows;y++)
                    {
                        int decoded=0;
                        while(decoded<rowBytes)
                        {
                            int code=reader.Required(),count;
                            if(code<=127) {count=code+1;reader.Skip(count);}
                            else if(code>=129) {count=257-code;reader.Required();}
                            else continue;
                            decoded+=count;if(decoded>rowBytes) throw new InvalidDataException("PackBits run crosses a raster-row boundary.");
                        }
                    }
                }
                else throw new InvalidDataException("Unsupported native raster compression.");
                if(reader.Required()!=13) throw new InvalidDataException("Native raster record has no terminating CR.");result.RasterRecords++;
            }
            if(remote || open || ready || result.Jobs==0) throw new InvalidDataException("Native job is incomplete.");
            result.BytesRead=reader.Count;return result;
        }
        private sealed class Reader
        {
            private readonly Stream input;private readonly CancellationToken cancel;private readonly byte[] skip=new byte[8192];
            internal long Count {get;private set;}
            internal Reader(Stream input,CancellationToken cancel) {this.input=input;this.cancel=cancel;}
            internal int Next() {if((Count&255)==0) cancel.ThrowIfCancellationRequested();int value=input.ReadByte();if(value>=0) Count++;return value;}
            internal int Required() {int value=Next();if(value<0) throw new EndOfStreamException("Truncated native stream.");return value;}
            internal int U16() {int low=Required();return low|Required()<<8;}
            internal byte[] Bytes(int count) {var bytes=new byte[count];for(int i=0;i<count;i++) bytes[i]=(byte)Required();return bytes;}
            internal void Skip(long count)
            {
                while(count>0) {cancel.ThrowIfCancellationRequested();int n=input.Read(skip,0,(int)Math.Min(count,skip.Length));if(n<=0) throw new EndOfStreamException("Truncated native raster payload.");count-=n;Count+=n;}
            }
        }
    }
}
