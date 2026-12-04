// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using pyToneRIP.Models;
using System.Threading;
using System.Web.Script.Serialization;
using pyToneRIP.RipCore;
using pyToneRIP.RipWindows;
namespace pyToneRIP.QueueHelper
{
    internal static class ManagedMaintenance
    {
        internal static void Run(string localState,string json)
        {
            var request=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(json);
            string action=ManagedJobRunner.Text(request,"action");var model=new ManagedPrinterCatalog().Get(ManagedJobRunner.Text(request,"model"));
            ManagedJobRunner.Require((model.Protocol.BackendFamily??"").StartsWith("epson_escp2_",StringComparison.Ordinal),"This model has no implemented maintenance commands.");
            byte[] data;
            if(action=="test_page") data=TestPage(request,model);
            else data=NativeJobFrames.Maintenance(action);
            string folder=Path.Combine(localState,"maintenance");Directory.CreateDirectory(folder);
            if(action=="test_page") File.WriteAllBytes(Path.Combine(folder,"last-maintenance-test-page.prn"),data);
            using(var cancel=new CancellationTokenSource(TimeSpan.FromMinutes(10)))
            {
                var transport=CreateTransport(request);
                var receipt=transport.Send(stream=>stream.Write(data,0,data.Length),cancel.Token);
                ManagedJobRunner.Require(receipt.BytesSent==data.LongLength,"Incomplete maintenance transmission.");
            }
        }
        internal static IPrnTransport CreateTransport(Dictionary<string,object> request)
        {
            var kind=request.ContainsKey("connection_kind")?ManagedJobRunner.Text(request,"connection_kind"):"network";
            var exclusive = request.TryGetValue("exclusive_usb", out var option) && option is bool enabled && enabled;
            ManagedJobRunner.Require(!request.ContainsKey("exclusive_usb") || option is bool,
                "Exclusive USB must be a Boolean.");
            ManagedJobRunner.Require(!exclusive || (kind == "usb" && ManagedJobRunner.Text(request, "action") == "nozzle_check"),
                "Exclusive USB is only supported for a USB nozzle check.");
            if (kind == "usb")
                return new BufferedUsbPrnTransport(ManagedJobRunner.Text(request, "usb_device_id"), new byte[0],
                    exclusiveUsb: exclusive);
            if (kind == "windows_queue")
                return new WindowsQueuePrnTransport(ManagedJobRunner.Text(request, "printer_queue"),
                    null, null, expectedDriver: ManagedJobRunner.Text(request, "printer_queue_driver"));
            ManagedJobRunner.Require(kind=="network","Unknown maintenance connection kind.");
            return new RawTcpPrnTransport(ManagedJobRunner.Text(request,"host"),ManagedJobRunner.Number(request,"port"));
        }
        internal static byte[] TestPage(Dictionary<string,object> request,ManagedPrinterDefinition model)
        {
            PyToneRipConfiguration config;
            using(var input=new MemoryStream(Encoding.UTF8.GetBytes(ManagedJobRunner.Text(request,"configuration_json"))))
                config=(PyToneRipConfiguration)new DataContractJsonSerializer(typeof(PyToneRipConfiguration),new DataContractJsonSerializerSettings {UseSimpleDictionaryFormat=true}).ReadObject(input);
            ManagedJobRunner.Require(config!=null && config.Version==1 && (config.Schema=="pytone-rip.configuration" || config.Schema=="pytone-rip.rip-configuration"),"Invalid tonal test configuration.");
            ManagedJobRunner.Require(config.Printer!=null && config.Profiles!=null && config.Adjustments!=null && config.Channels!=null && config.Layout!=null,"Incomplete tonal test configuration.");
            ManagedJobRunner.Require(config.Printer.Model==model.Id,"The tonal test printer differs from the maintenance target.");
            var curves=config.Profiles.Curves??new List<string>();
            ManagedJobRunner.Require(curves.Count>=1 && curves.Count<=3 && curves.All(p=>!string.IsNullOrWhiteSpace(p)),"Select one to three curve profiles before printing the tonal test page.");
            var settings=ManagedJobRunner.Settings(config,curves.Select(QuadSnapshot.Read).ToArray());
            settings.PageId="A4";settings.ProcessingBits=16;settings.Calibration=false;
            settings.Layout=new ImageSizeRequest {NativeSize=true,Orientation=LayoutOrientation.Portrait,Center=true};
            var renderer=new ManagedRipRenderer(settings);
            var source=new TonalTestPage(model.DisplayName);
            var page=renderer.PreparePage(source,null,360,360,CancellationToken.None);
            using(var output=new MemoryStream())
            {
                page.WriteTo(output,CancellationToken.None,"PYTONERIP-TONAL-TEST");
                output.Position=0;
                NativeStreamValidator.Validate(output,renderer.Mode.BitDepth,renderer.Mode.PrinterWeaveMode.HasValue?1:renderer.Mode.NozzleCount,renderer.PhysicalPaths.SelectMany(p=>p.Selectors),CancellationToken.None);
                return output.ToArray();
            }
        }
        
    }
}
