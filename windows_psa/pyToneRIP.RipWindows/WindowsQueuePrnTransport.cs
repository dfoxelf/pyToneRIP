// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using pyToneRIP.RipCore;
namespace pyToneRIP.RipWindows
{
    public interface IRawQueueDevice : IDisposable
    {
        void Open(string queue,string port,string deviceId);
        uint Start(string name);
        int Write(byte[] buffer,int offset,int count);
        void Finish();
        bool Abort(uint jobId);
    }
    public sealed class WindowsQueuePrnTransport : IPrnTransport
    {
        private readonly string queue,port,deviceId;
        private readonly Func<IRawQueueDevice> factory;
        private readonly Action<bool> connection;
        private readonly Action<uint,string,string> state;
        public WindowsQueuePrnTransport(string queue,string port,string deviceId,Action<bool> connection=null,Action<uint,string,string> state=null,Func<IRawQueueDevice> factory=null,string expectedDriver=null)
        {
            if (string.IsNullOrWhiteSpace(queue) || queue.StartsWith("pyToneRIP", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("A physical Windows print queue is required.", nameof(queue));
            if (expectedDriver == null)
            {
                if (string.IsNullOrWhiteSpace(port) || string.IsNullOrWhiteSpace(deviceId))
                    throw new ArgumentException("Physical USB queue, port and device identity are required.");
            }
            else if (!expectedDriver.StartsWith("Epson ", StringComparison.OrdinalIgnoreCase) || port != null || deviceId != null)
                throw new ArgumentException("An installed Epson RAW queue is required.", nameof(expectedDriver));
            this.queue=queue;this.port=port;this.deviceId=deviceId;this.connection=connection;this.state=state;
            this.factory = factory ?? (() => new RawQueueDevice(expectedDriver));
        }
        public TransmissionReceipt Send(Action<Stream> producer,CancellationToken cancel,Action<long> progress=null)
        {
            if(producer==null) throw new ArgumentNullException(nameof(producer));
            string destination="windows_queue://"+queue,name="pyToneRIP "+Guid.NewGuid().ToString("N");IRawQueueDevice device=null;uint job=0;long sent=0;bool attempted=false,aborted=false;
            try
            {
                cancel.ThrowIfCancellationRequested();
                using(var sink=new PrnSinkStream((buffer,offset,count)=>
                {
                    cancel.ThrowIfCancellationRequested();
                    if(device==null) {device=factory();device.Open(queue,port,deviceId);job=device.Start(name);state?.Invoke(job,name,"ACTIVE");Notify(true);}
                    while(count>0)
                    {
                        cancel.ThrowIfCancellationRequested();int size=Math.Min(65536,count),written=device.Write(buffer,offset,size);
                        if(written<=0 || written>size) throw new IOException("Windows RAW queue returned an invalid byte count.");
                        sent=checked(sent+written);offset+=written;count-=written;progress?.Invoke(sent);
                    }
                })) producer(sink);
                cancel.ThrowIfCancellationRequested();
                if(job==0) throw new InvalidDataException("The RIP produced no native printer data.");
                device.Finish();
                try {state?.Invoke(job,name,"SPOOLED");} catch { }
                return new TransmissionReceipt(sent,destination);
            }
            catch(Exception error)
            {
                if(job!=0) {attempted=true;try {aborted=device.Abort(job);} catch { }try {state?.Invoke(job,name,aborted ? "CANCELLED" : "ABORT_FAILED");} catch { }}
                throw new PrnTransmissionException(destination,sent,attempted,aborted,error);
            }
            finally {device?.Dispose();Notify(false);}
        }
        private void Notify(bool active) {try {connection?.Invoke(active);} catch { }}
    }
    internal sealed class RawQueueDevice : IRawQueueDevice
    {
        private static readonly string[] ExcludedPorts =
            { "pytone-rip:", "pytonerip.", "file:", "portprompt:", "nul:", "wdp", "wsd", "ipp:", "ipps:" };
        private readonly string expectedDriver;
        private IntPtr handle;
        private string selectedDeviceId;

        internal RawQueueDevice(string expectedDriver = null) { this.expectedDriver = expectedDriver; }

        private static bool IsPhysicalPort(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            foreach (var port in value.Split(','))
            {
                var name = port.Trim();
                if (name.Length == 0 || Array.Exists(ExcludedPorts,
                    prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                    return false;
            }
            return true;
        }
        public void Open(string queue,string port,string deviceId)
        {
            if(handle!=IntPtr.Zero) throw new InvalidOperationException("RAW queue already open.");
            Check(OpenPrinterW(queue,out handle,IntPtr.Zero));
            try
            {
                uint needed;GetPrinterW(handle,2,IntPtr.Zero,0,out needed);
                if(needed==0 || needed>1024*1024) throw new IOException("Invalid physical queue metadata size.");
                IntPtr buffer=Marshal.AllocHGlobal(checked((int)needed));
                try
                {
                    Check(GetPrinterW(handle,2,buffer,needed,out needed));var info=(PrinterInfo)Marshal.PtrToStructure(buffer,typeof(PrinterInfo));
                    if(expectedDriver == null && !string.Equals(info.Port,port,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Physical queue no longer uses the selected USB port.");
                    if((info.Name??"").StartsWith("pyToneRIP",StringComparison.OrdinalIgnoreCase) || string.Equals(info.Driver,"Microsoft Virtual Print Class Driver",StringComparison.OrdinalIgnoreCase) || string.Equals(info.Driver,"Microsoft IPP Class Driver",StringComparison.OrdinalIgnoreCase) || string.Equals(info.Driver,"Microsoft Print to PDF",StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("A physical RAW USB queue is required.");
                    if(!string.Equals(info.Processor,"winprint",StringComparison.OrdinalIgnoreCase) || !string.Equals(info.DataType,"RAW",StringComparison.OrdinalIgnoreCase) || !string.IsNullOrEmpty(info.Separator) || (info.Attributes&2)!=0) throw new InvalidDataException("Physical queue must spool winprint/RAW without separator pages.");
                    if (expectedDriver != null)
                    {
                        if (!string.Equals(info.Driver, expectedDriver, StringComparison.OrdinalIgnoreCase)
                            || (info.Status & 4) != 0 || !IsPhysicalPort(info.Port))
                            throw new InvalidDataException("The Epson RAW queue destination has changed.");
                        return;
                    }
                }
                finally {Marshal.FreeHGlobal(buffer);}
                uint node;if(CM_Locate_DevNodeW(out node,deviceId,0)!=0) throw new IOException("Selected USB printer is disconnected.");
                selectedDeviceId=deviceId;
            }
            catch {Dispose();throw;}
        }
        public uint Start(string name)
        {
            var info=new DocInfo {Name=name,DataType="RAW"};uint id=StartDocPrinterW(handle,1,ref info);if(id==0) throw new Win32Exception(Marshal.GetLastWin32Error());return id;
        }
        public int Write(byte[] buffer,int offset,int count)
        {
            var pin=GCHandle.Alloc(buffer,GCHandleType.Pinned);
            try {uint written;Check(WritePrinter(handle,IntPtr.Add(pin.AddrOfPinnedObject(),offset),(uint)count,out written));return checked((int)written);} finally {pin.Free();}
        }
        public void Finish()=>Check(EndDocPrinter(handle));
        public bool Abort(uint jobId)
        {
            bool result=AbortPrinter(handle);
            result=SetJobW(handle,jobId,0,IntPtr.Zero,5) || result;
            if(!result) return false;
            if(expectedDriver != null) return true;
            using(var usb=new UsbPrintPrnDevice())
            {
                usb.Open(selectedDeviceId);
                return usb.Abort(new byte[0]);
            }
        }
        public void Dispose() {if(handle!=IntPtr.Zero) {ClosePrinter(handle);handle=IntPtr.Zero;}}
        private static void Check(bool ok) {if(!ok) throw new Win32Exception(Marshal.GetLastWin32Error());}
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] private struct DocInfo {public string Name,Output,DataType;}
        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] private struct PrinterInfo
        {
            public string Server,Name,Share,Port,Driver,Comment,Location;
            public IntPtr DevMode;
            public string Separator,Processor,DataType,Parameters;
            public IntPtr Security;
            public uint Attributes,Priority,DefaultPriority,Start,Until,Status,Jobs,Ppm;
        }
        [DllImport("winspool.drv",CharSet=CharSet.Unicode,SetLastError=true)] private static extern bool OpenPrinterW(string name,out IntPtr printer,IntPtr defaults);
        [DllImport("winspool.drv",SetLastError=true)] private static extern bool ClosePrinter(IntPtr printer);
        [DllImport("winspool.drv",SetLastError=true)] private static extern bool GetPrinterW(IntPtr printer,uint level,IntPtr info,uint size,out uint needed);
        [DllImport("winspool.drv",CharSet=CharSet.Unicode,SetLastError=true)] private static extern uint StartDocPrinterW(IntPtr printer,uint level,ref DocInfo info);
        [DllImport("winspool.drv",SetLastError=true)] private static extern bool WritePrinter(IntPtr printer,IntPtr data,uint count,out uint written);
        [DllImport("winspool.drv",SetLastError=true)] private static extern bool EndDocPrinter(IntPtr printer);
        [DllImport("winspool.drv",SetLastError=true)] private static extern bool AbortPrinter(IntPtr printer);
        [DllImport("winspool.drv",SetLastError=true)] private static extern bool SetJobW(IntPtr printer,uint job,uint level,IntPtr info,uint command);
        [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)] private static extern uint CM_Locate_DevNodeW(out uint node,string instance,uint flags);
    }
}
