// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using pyToneRIP.Models;
using pyToneRIP.RipCore;
using pyToneRIP.RipWindows;
namespace pyToneRIP.QueueHelper
{
    // Runs on the claiming desktop worker. All image and COM adapters stay on
    // this thread; only the bounded USB sender owns a separate native handle.
    internal static class ManagedJobRunner
    {
        internal static RipRenderResult Run(string recordPath,string expectedJobId,CancellationToken cancel,Func<ConnectionSelection,IPrnTransport> transportFactory=null)
        {
            string folder=Path.GetDirectoryName(Path.GetFullPath(recordPath));
            cancel.ThrowIfCancellationRequested();WriteProgress(folder,expectedJobId,32,"RUNTIME_START","Managed RIP started",false);
            var record=ReadObject(recordPath);
            Require(Text(record,"schema")=="pytone-rip.job-record" && Number(record,"version")==1 && Text(record,"job_id")==expectedJobId,"Unsupported job record identity/schema.");
            var artifacts=Object(record,"artifacts");var metadata=Object(record,"metadata");
            Require(artifacts.Keys.All(k=>new[] {"pdl","configuration","print_ticket","adapter_tiff"}.Contains(k,StringComparer.Ordinal)),"Unknown job artifact.");
            int copies=metadata.ContainsKey("copies")?Number(metadata,"copies"):1;Require(copies>=1 && copies<=99,"Copies must be in 1..99.");
            string pdl=Artifact(folder,Object(artifacts,"pdl"),cancel),configuration=Artifact(folder,Object(artifacts,"configuration"),cancel),ticket=Artifact(folder,Object(artifacts,"print_ticket"),cancel);
            string adapter=artifacts.ContainsKey("adapter_tiff")?Artifact(folder,Object(artifacts,"adapter_tiff"),cancel):null;
            PyToneRipConfiguration config;
            using(var input=File.OpenRead(configuration)) config=(PyToneRipConfiguration)new DataContractJsonSerializer(typeof(PyToneRipConfiguration),new DataContractJsonSerializerSettings {UseSimpleDictionaryFormat=true}).ReadObject(input);
            Require(config!=null,"RIP configuration is empty.");
            Require(config.Schema=="pytone-rip.rip-configuration" && config.Version==1,"Unsupported RIP job configuration schema/version: "+config.Schema+" / "+config.Version+".");
            var missing=new List<string>();
            if(config.Printer==null) missing.Add("printer");if(config.Adjustments==null) missing.Add("adjustments");if(config.Channels==null) missing.Add("channels");if(config.Layout==null) missing.Add("layout");if(config.Profiles==null) missing.Add("profiles");
            Require(missing.Count==0,"RIP job configuration is missing sections: "+string.Join(", ",missing)+".");
            Require(config.DeliveryMode==null || config.DeliveryMode=="online" || config.DeliveryMode=="strict_offline","Unknown delivery mode.");
            var snapshots=(config.Profiles.Curves??new List<string>()).Select(QuadSnapshot.Read).ToArray();
            var settings=Settings(config,snapshots);
            if(adapter!=null || settings.ProcessingBits==16) {settings.Layout.Orientation=LayoutOrientation.Auto;settings.Layout.WindowsPage=!config.Layout.ApplyRipLayout;}
            settings.ScreenPreparationProgress=message=>WriteProgress(folder,expectedJobId,40,"RIP_PREPARE",message,false);
            var renderer=new ManagedRipRenderer(settings);cancel.ThrowIfCancellationRequested();
            WriteJson(Path.Combine(folder,"render-manifest.json"),new {schema="pytone-rip.managed-render-manifest",version=1,job_id=expectedJobId,processing_bits=settings.ProcessingBits,model=settings.Printer.Id,mode=settings.ModeId,media=settings.MediaId,page=settings.PageId,input_source=settings.FeedId,density_factor=renderer.DensityFactor,dither=settings.Dither,curves=snapshots.Select(s=>new {path=s.Path,sha256=s.Sha256,size_bytes=s.SizeBytes}).ToArray()});
            byte[] ticketBytes=File.ReadAllBytes(ticket);string collation=TicketFeatures.Parse(ticketBytes).Option("DocumentCollate","Uncollated");Require(collation=="Collated" || collation=="Uncollated","Unsupported document collation.");bool collated=collation=="Collated";
            string offline=Path.Combine(folder,"output.prn"),cache=Path.Combine(folder,"managed-copy-cache");
            var captured=new List<string>();var pageSizes=new List<long>();long generated=0;
            var clock=Stopwatch.StartNew();var progressClock=Stopwatch.StartNew();
            var ditherName = settings.Dither == "Hybrid EvenTone" ? "EvenTone Hybrid" : settings.Dither;
            WriteProgress(folder, expectedJobId, 40, "RIP_PREPARE", "Preparing managed page processing; Dither: " + ditherName, false);
            try
            {
                using(var document=new JobDocument(adapter??pdl,ticketBytes,settings.ProcessingBits,adapter!=null,cancel))
                {
                    Action<Stream> produce=output=>
                    {
                        for(int i=0;i<document.Count;i++)
                        {
                            cancel.ThrowIfCancellationRequested();var source=document.Open(i);
                            var page=renderer.PreparePage(source.Gray,source.Rgb,source.DpiX,source.DpiY,cancel);
                            if(i==0 && renderer.ScreeningDetails!=null) WriteProgress(folder,expectedJobId,40,"RIP_PREPARE","Screen design ready; "+renderer.ScreeningDetails,false);
                            long pageBytes=0;string capture=copies>1?Path.Combine(cache,"page-"+i+".prn.gz"):null;
                            if(capture!=null) {Directory.CreateDirectory(cache);captured.Add(capture);}
                            var space=capture==null?null:new ReplaySpaceBudget(capture);
                            using(var file=capture==null?null:new FileStream(capture,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                            using(var zip=file==null?null:new GZipStream(file,CompressionLevel.Fastest,true))
                            using(var sink=new PrnSinkStream((buffer,offset,count)=>
                            {
                                cancel.ThrowIfCancellationRequested();
                                if(zip!=null) {space.Reserve(count);zip.Write(buffer,offset,count);}
                                output.Write(buffer,offset,count);pageBytes=checked(pageBytes+count);
                            })) page.WriteTo(sink,cancel);
                            pageSizes.Add(pageBytes);generated=checked(generated+pageBytes);
                            if(!collated) for(int copy=1;copy<copies;copy++) {Replay(capture,output,true,cancel,pageBytes);generated=checked(generated+pageBytes);}
                        }
                        if(collated) for(int copy=1;copy<copies;copy++) for(int i=0;i<captured.Count;i++) {Replay(captured[i],output,true,cancel,pageSizes[i]);generated=checked(generated+pageSizes[i]);}
                    };
                    Action<long> progress=bytes=>
                    {
                        if(progressClock.ElapsedMilliseconds<250) return;progressClock.Restart();
                        WriteProgress(folder,expectedJobId,60,"RIP_STREAMING","Rendered and delivered "+bytes+" / … PRN bytes",false);
                    };
                    IPrnTransport transport=transportFactory!=null?transportFactory(config.Connection):Transport(config.Connection,settings,folder,expectedJobId);
                    TransmissionReceipt receipt;
                    if(config.DeliveryMode=="online") receipt=transport.Send(produce,cancel,progress);
                    else
                    {
                        var space=new ReplaySpaceBudget(offline);
                        using(var file=new FileStream(offline+".partial",FileMode.CreateNew,FileAccess.Write,FileShare.None))
                        using(var sink=new PrnSinkStream((buffer,offset,count)=> {space.Reserve(count);file.Write(buffer,offset,count);})) produce(sink);
                        using(var file=File.OpenRead(offline+".partial")) NativeStreamValidator.Validate(file,renderer.Mode.BitDepth,renderer.MaximumRasterNozzles,renderer.PhysicalPaths.SelectMany(p=>p.Selectors),cancel);
                        File.Move(offline+".partial",offline);
                        receipt=transport.Send(output=>Replay(offline,output,false,cancel,generated),cancel,progress);
                    }
                    Require(receipt.BytesSent==generated,"Transport did not accept the complete native job.");
                    var result=new RipRenderResult {Schema="pytone-rip.render-result",Version=1,JobId=expectedJobId,Status="SENT",TransportAttempted=true};
                    // Completion of transport is definitive. A late cancel or
                    // observational UI write cannot retroactively unsend bytes.
                    try
                    {
                        WriteJson(Path.Combine(folder,"render-result.json"),new {schema=result.Schema,version=1,job_id=expectedJobId,status="SENT",transport_attempted=true,validation="PASS",page_count=document.Count,copies,collated,copies_in_prn=copies,transport=new {destination=receipt.Destination,bytes_sent=receipt.BytesSent,copies}});
                        WriteTransportResult(folder,expectedJobId,"SENT",receipt.Destination,receipt.BytesSent,generated,clock.Elapsed.TotalSeconds,null,false,false);
                        WriteProgress(folder,expectedJobId,100,"SENT","Rendered and "+(receipt.Destination.StartsWith("windows_queue://",StringComparison.Ordinal)?"spooled ":"sent ")+receipt.BytesSent+" PRN bytes",true);
                    }
                    catch(IOException) { }
                    catch(UnauthorizedAccessException) { }
                    return result;
                }
            }
            catch(PrnTransmissionException error)
            {
                bool canceled=error.InnerException is OperationCanceledException || cancel.IsCancellationRequested;
                try {WriteTransportResult(folder,expectedJobId,canceled?"CANCELLED":"FAILED",error.Destination,error.BytesSent,generated,clock.Elapsed.TotalSeconds,error.Message,error.AbortAttempted,error.AbortSucceeded);} catch(IOException) { }
                if(canceled) throw new OperationCanceledException("Windows print job was canceled.",error,cancel);throw;
            }
            finally
            {
                foreach(string path in captured) {try {File.Delete(path);} catch(IOException) { }catch(UnauthorizedAccessException) { }}
                try {if(Directory.Exists(cache) && !Directory.EnumerateFileSystemEntries(cache).Any()) Directory.Delete(cache);} catch(IOException) { }catch(UnauthorizedAccessException) { }
            }
        }
        private static ScreenDesignOptions ScreenDesign(ScreeningSelection value)
        {
            if(value==null)return null;
            return new ScreenDesignOptions {AngleSet=value.AngleSet,Center=value.Center,DotShape=value.DotShape,DropMode=value.DropMode,ToneLevels=value.ToneLevels,
                AngleAccuracy=value.AngleAccuracy,FrequencyAccuracy=value.FrequencyAccuracy,FrequencyDeviation=value.FrequencyDeviation,MinimumDotPixels=value.MinimumDotPixels,PhaseSteps=value.PhaseSteps,
                LatticeSet=value.LatticeSet,LatticeBasis=value.LatticeBasis,LatticeCutoff=value.LatticeCutoff,LatticeMinimumLpi=value.LatticeMinimumLpi,
                LatticeBasis11=value.LatticeBasis11,LatticeBasis12=value.LatticeBasis12,LatticeBasis21=value.LatticeBasis21,LatticeBasis22=value.LatticeBasis22,
                LatticeInterscreen=value.LatticeInterscreen,LatticeIntrascreen=value.LatticeIntrascreen,LatticeAngleDeviation=value.LatticeAngleDeviation,LatticeRequireRegular=value.LatticeRequireRegular,
                Channels=(value.Channels??new List<ScreeningChannelSelection>()).Select(c=>new ScreenChannelOptions {Ink=c.Ink,Lpi=c.Lpi,Angle=c.Angle,PhaseU=c.PhaseU,PhaseV=c.PhaseV,Primary=c.Primary}).ToArray()};
        }
        internal static RipJobSettings Settings(PyToneRipConfiguration config,QuadSnapshot[] curves)
        {
            var layout=config.Layout;LayoutOrientation orientation;
            if(!Enum.TryParse(layout.Orientation,true,out orientation)) throw new InvalidDataException("Unknown layout orientation.");
            ResampleFilter resampling;if(!Enum.TryParse(layout.Resampling,true,out resampling)) throw new InvalidDataException("Unknown resampling filter.");
            Require(new[] {"fit","native","scale","dimensions","windows_page"}.Contains(layout.Sizing,StringComparer.Ordinal),"Unknown sizing mode.");
            Require(layout.Placement=="center" || layout.Placement=="offset","Unknown placement mode.");
            var request=new ImageSizeRequest {Orientation=orientation,Resampling=resampling,Center=layout.Placement=="center",Xmm=layout.Placement=="offset"?layout.XMm:null,Ymm=layout.Placement=="offset"?layout.YMm:null,WidthMm=layout.Sizing=="dimensions"?layout.WidthMm:null,HeightMm=layout.Sizing=="dimensions"?layout.HeightMm:null,ScalePercent=layout.Sizing=="scale"?layout.ScalePercent:null,Fit=layout.Sizing=="fit",NativeSize=layout.Sizing=="native",WindowsPage=layout.Sizing=="windows_page"};
            Require(layout.Sizing!="scale" || layout.ScalePercent.HasValue,"Scale sizing requires a percentage.");
            Require(layout.Sizing!="dimensions" || layout.WidthMm.HasValue || layout.HeightMm.HasValue,"Dimension sizing requires width or height.");
            Require(config.Printer.Direction=="bidirectional" || config.Printer.Direction=="unidirectional" || config.Printer.Direction=="auto","Unknown print direction.");
            return new RipJobSettings {Printer=new ManagedPrinterCatalog().Get(config.Printer.Model),ModeId=config.Printer.Mode,MediaId=config.Printer.Media,PageId=config.Printer.Page,FeedId=config.Printer.InputSource,InkConfiguration=config.Printer.InkConfiguration,DeviceSettings=config.Printer.DeviceSettings??new Dictionary<string,string>(),Profiles=curves.Select(p=>p.Profile).ToArray(),Blend=config.Profiles.Blend?.ToArray(),Highlights=config.Profiles.Highlights?.ToArray(),Midtones=config.Profiles.Midtones?.ToArray(),Shadows=config.Profiles.Shadows?.ToArray(),SplitTone=config.Profiles.SplitTone,Gamma=config.Adjustments.Gamma,InkLimit=config.Adjustments.InkLimit,Dither=config.Adjustments.Dither,RosetteLpi=config.Adjustments.RosetteLpi,RosetteAngle=config.Adjustments.RosetteAngle,ScreenDesign=ScreenDesign(config.Adjustments.RosetteDesign),ProcessingBits=config.Adjustments.ProcessingBits,LogicalInks=config.Channels.LogicalInks?.ToArray(),Routing=config.Channels.Routing,Unidirectional=config.Printer.Direction=="unidirectional",AllowUnsupportedPpd=config.Printer.AllowUnsupportedPpdCombinations,Layout=request,Calibration=config.Calibration?.Enabled??false,CalibrationMode=config.Calibration?.Mode??"rgb_selectors",CalibrationInkLimit=config.Calibration?.InkLimit??100};
        }
        private static IPrnTransport Transport(ConnectionSelection connection,RipJobSettings settings,string folder,string jobId)
        {
            Require(connection!=null,"A printer connection is required.");
            var activityGate=new object();Timer heartbeat=null;
            Action<bool> writeActivity=active=> {try {WriteJson(Path.Combine(folder,"transport-activity.json"),new {schema="pytone-rip.transport-activity",version=1,job_id=jobId,kind=connection.Kind,host=connection.Host,port=connection.Port,printer_queue=connection.PhysicalQueueName,active,updated_utc=DateTimeOffset.UtcNow.ToString("O")});} catch(IOException) { }catch(UnauthorizedAccessException) { }};
            Action<bool> activity=active=>
            {
                lock(activityGate)
                {
                    heartbeat?.Dispose();heartbeat=null;writeActivity(active);
                    if(active) heartbeat=new Timer(_=> {lock(activityGate) {if(heartbeat!=null) writeActivity(true);}},null,30000,30000);
                }
            };
            if(connection.Kind=="network") return new RawTcpPrnTransport(connection.Host,connection.Port,connectionState:activity);
            if (connection.Kind == "windows_queue")
            {
                return new WindowsQueuePrnTransport(connection.PhysicalQueueName, null, null, activity,
                    (id, name, state) => WriteJson(Path.Combine(folder, "physical-print-job.json"), new
                    {
                        schema = "pytone-rip.physical-print-job", version = 1,
                        queue_name = connection.PhysicalQueueName, job_id = id,
                        document_name = name, state, driver_name = connection.PhysicalQueueDriver,
                    }), expectedDriver: connection.PhysicalQueueDriver);
            }
            Require(connection.Kind=="usb","Unknown connection kind.");
            if(connection.UsbTransportMode=="windows_queue" || connection.UsbTransportMode==null && !string.IsNullOrWhiteSpace(connection.PhysicalQueueName))
                return new WindowsQueuePrnTransport(connection.PhysicalQueueName,connection.UsbPort,connection.UsbDeviceId,activity,(id,name,state)=>WriteJson(Path.Combine(folder,"physical-print-job.json"),new {schema="pytone-rip.physical-print-job",version=1,queue_name=connection.PhysicalQueueName,job_id=id,document_name=name,state,device_id=connection.UsbDeviceId,port_name=connection.UsbPort}));
            Require(connection.UsbTransportMode==null || connection.UsbTransportMode=="usbprint","Unknown USB transport mode.");
            return new BufferedUsbPrnTransport(connection.UsbDeviceId,NativeJobFrames.UsbAbort(settings.Printer.Id,settings.FeedId),connection:activity,statistics:stats=>
            {
                try {WriteJson(Path.Combine(folder,"usb-streaming.json"),new {schema="pytone-rip.usb-streaming",version=1,queue_capacity_bytes=8*1024*1024,prefill_target_bytes=1024*1024,block_bytes=65536,produced_bytes=stats.ProducedBytes,bytes_sent=stats.SentBytes,queue_peak_bytes=stats.PeakBufferedBytes,native_write_calls=stats.WriteCalls,native_cancel_requests=stats.CancelRequests});} catch(IOException) { }catch(UnauthorizedAccessException) { }
            });
        }
        private static string Artifact(string folder,Dictionary<string,object> descriptor,CancellationToken cancel)
        {
            string name=Text(descriptor,"file");Require(name==Path.GetFileName(name) && !Path.IsPathRooted(name) && name!="." && name!=".." && name.IndexOfAny(new[] {'/','\\',':'})<0,"Job artifact must be a basename.");
            string path=Path.Combine(folder,name);long size=Convert.ToInt64(descriptor["size_bytes"],CultureInfo.InvariantCulture);string hash=Text(descriptor,"sha256");
            using(var input=File.OpenRead(path)) using(var sha=SHA256.Create())
            {
                Require(input.Length==size,"Job artifact size changed: "+name);byte[] buffer=new byte[65536];int count;
                while((count=input.Read(buffer,0,buffer.Length))!=0) {cancel.ThrowIfCancellationRequested();sha.TransformBlock(buffer,0,count,buffer,0);}
                sha.TransformFinalBlock(new byte[0],0,0);Require(string.Equals(BitConverter.ToString(sha.Hash).Replace("-",""),hash,StringComparison.OrdinalIgnoreCase),"Job artifact checksum changed: "+name);
            }
            return path;
        }
        private static void Replay(string path,Stream output,bool compressed,CancellationToken cancel,long expected)
        {
            long total=0;var buffer=new byte[65536];
            using(var file=File.OpenRead(path)) using(var source=compressed?(Stream)new GZipStream(file,CompressionMode.Decompress):file)
            {int count;while((count=source.Read(buffer,0,buffer.Length))!=0) {cancel.ThrowIfCancellationRequested();output.Write(buffer,0,count);total=checked(total+count);}}
            Require(total==expected,"Captured native copy changed during replay.");
        }
        private sealed class ReplaySpaceBudget
        {
            private const int Interval=1024*1024;
            private readonly DriveInfo drive;
            private long remaining;
            internal ReplaySpaceBudget(string path) {drive=new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path)));}
            internal void Reserve(int count)
            {
                // Native frames include many tiny commands. Query the drive
                // per MiB, rather than issuing a system call for every command.
                if(remaining<count)
                {
                    if(drive.AvailableFreeSpace<64L*1024*1024+Math.Max(Interval,count)) throw new IOException("Insufficient space for native copy replay (64 MiB reserve).");
                    remaining=Math.Max(Interval,count);
                }
                remaining-=count;
            }
        }
        internal static Dictionary<string,object> ReadObject(string path)=>new JavaScriptSerializer {MaxJsonLength=16*1024*1024}.Deserialize<Dictionary<string,object>>(File.ReadAllText(path,Encoding.UTF8));
        internal static string Text(Dictionary<string,object> value,string key) {object item;Require(value.TryGetValue(key,out item) && item is string && !string.IsNullOrWhiteSpace((string)item),"Missing text field: "+key);return (string)item;}
        internal static int Number(Dictionary<string,object> value,string key) {object item;Require(value.TryGetValue(key,out item) && item is int,"Missing integer field: "+key);return (int)item;}
        internal static Dictionary<string,object> Object(Dictionary<string,object> value,string key) {object item;Require(value.TryGetValue(key,out item) && item is Dictionary<string,object>,"Missing object field: "+key);return (Dictionary<string,object>)item;}
        internal static void Require(bool valid,string message) {if(!valid) throw new InvalidDataException(message);}
        internal static void WriteJson(string path,object value)
        {
            string temporary=path+".tmp";File.WriteAllText(temporary,new JavaScriptSerializer().Serialize(value)+"\n",new UTF8Encoding(false));
            for(int i=0;;i++) try {if(File.Exists(path)) File.Replace(temporary,path,null);else File.Move(temporary,path);return;} catch(IOException) {if(i>=5) throw;Thread.Sleep(40*(i+1));}
        }
        private static void WriteTransportResult(string folder,string jobId,string status,string destination,long bytes,long total,double seconds,string error,bool abortAttempted,bool abortSucceeded)=>WriteJson(Path.Combine(folder,"transport-result.json"),new {schema="pytone-rip.transport-result",version=1,job_id=jobId,status,destination,bytes_sent=bytes,total_bytes=total,duration_seconds=seconds,completed_utc=DateTimeOffset.UtcNow.ToString("O"),error,abort_attempted=abortAttempted,abort_succeeded=abortSucceeded,delivery_state=destination.StartsWith("windows_queue://",StringComparison.Ordinal) && status=="SENT"?"SPOOLED":status});
        private static void WriteProgress(string folder,string jobId,int percent,string stage,string message,bool terminal)
        {
            string now=DateTimeOffset.UtcNow.ToString("O");
            try {File.AppendAllText(Path.Combine(folder,"progress-history.log"),now+" | "+percent+"% | "+stage+" | "+message+Environment.NewLine,Encoding.UTF8);} catch(IOException) { }
            WriteJson(Path.Combine(folder,"progress.json"),new {schema="pytone-rip.job-progress",version=1,job_id=jobId,status=terminal?stage:"RUNNING",stage,percent,message,updated_utc=now,terminal});
        }
        private sealed class PageSource {internal IGrayRows Gray;internal IRgbRows Rgb;internal double DpiX,DpiY;}
        private sealed class JobDocument : IDisposable
        {
            private readonly TiffGrayDocument tiff;private readonly XpsJobDocument xps;private readonly int bits;private readonly bool adapter;
            internal int Count=>tiff!=null?tiff.PageCount:xps.Pages.Count;
            internal JobDocument(string path,byte[] ticket,int bits,bool adapter,CancellationToken cancel)
            {
                this.bits=bits;this.adapter=adapter;
                if(!adapter && bits==16 && !new[] {".tif",".tiff"}.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase)) xps=new XpsJobDocument(path,ticket,cancel);
                else tiff=new TiffGrayDocument(path);
            }
            internal PageSource Open(int index)
            {
                if(tiff!=null) {var page=tiff.OpenPage(index,bits,adapter || bits==16);return new PageSource {Gray=page,Rgb=page,DpiX=page.DpiX,DpiY=page.DpiY};}
                var source=xps.OpenPage(index);var plan=xps.Pages[index];return new PageSource {Gray=source,Rgb=(IRgbRows)source,DpiX=plan.DpiX,DpiY=plan.DpiY};
            }
            public void Dispose() {tiff?.Dispose();xps?.Dispose();}
        }
    }
}
