// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using pyToneRIP.RipCore;

namespace pyToneRIP.RipWindows
{
    public sealed class UsbBufferPolicy
    {
        public int CapacityBytes {get;}
        public int PrefillBytes {get;}
        public int BlockBytes {get;}
        public TimeSpan Coalesce {get;}
        public TimeSpan WriteTimeout {get;}
        public UsbBufferPolicy(int capacityBytes=8*1024*1024,int prefillBytes=1024*1024,int blockBytes=65536,TimeSpan? coalesce=null,TimeSpan? writeTimeout=null)
        {
            if(blockBytes<1 || blockBytes>65536 || capacityBytes<blockBytes || prefillBytes<0 || prefillBytes>capacityBytes || (coalesce.HasValue && coalesce.Value<=TimeSpan.Zero) || (writeTimeout.HasValue && writeTimeout.Value<=TimeSpan.Zero)) throw new ArgumentException("Invalid USB buffer policy.");
            CapacityBytes=capacityBytes;PrefillBytes=prefillBytes;BlockBytes=blockBytes;Coalesce=coalesce??TimeSpan.FromMilliseconds(20);WriteTimeout=writeTimeout??TimeSpan.FromMinutes(5);
        }
    }
    public interface IUsbPrnDevice : IDisposable
    {
        void Open(string deviceId);
        int Write(byte[] buffer,int offset,int count);
        bool Abort(byte[] payload);
        void CancelWrite(uint issuingThread);
    }
    public sealed class UsbTransmissionStatistics
    {
        public long ProducedBytes {get;internal set;}
        public long SentBytes {get;internal set;}
        public int PeakBufferedBytes {get;internal set;}
        public int WriteCalls {get;internal set;}
        public int CancelRequests {get;internal set;}
    }
    public sealed class BufferedUsbPrnTransport : IPrnTransport
    {
        private readonly string deviceId;
        private readonly Func<IUsbPrnDevice> factory;
        private readonly UsbBufferPolicy policy;
        private readonly byte[] abort;
        private readonly Action<bool> connection;
        private readonly Action<UsbTransmissionStatistics> statistics;
        public BufferedUsbPrnTransport(string deviceId,byte[] abortPayload,Func<IUsbPrnDevice> factory=null,UsbBufferPolicy policy=null,Action<bool> connection=null,Action<UsbTransmissionStatistics> statistics=null,bool exclusiveUsb=false)
        {
            if(string.IsNullOrWhiteSpace(deviceId) || !deviceId.StartsWith("USBPRINT\\",StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("USBPRINT device instance is required.");
            this.deviceId=deviceId;abort=(byte[])(abortPayload??throw new ArgumentNullException(nameof(abortPayload))).Clone();this.factory=factory??(()=>new UsbPrintPrnDevice(exclusiveUsb));this.policy=policy??new UsbBufferPolicy();this.connection=connection;this.statistics=statistics;
        }
        public TransmissionReceipt Send(Action<Stream> producer,CancellationToken cancel,Action<long> progress=null)
        {
            if(producer==null) throw new ArgumentNullException(nameof(producer));
            return new Session(this,cancel,progress).Run(producer);
        }
        private sealed class Session
        {
            private readonly BufferedUsbPrnTransport owner;
            private readonly CancellationToken cancel;
            private readonly Action<long> progress;
            private readonly object gate=new object();
            private readonly Queue<byte[]> blocks=new Queue<byte[]>();
            private readonly UsbTransmissionStatistics stats=new UsbTransmissionStatistics();
            private readonly Stopwatch clock=Stopwatch.StartNew();
            private byte[] pending;
            private int pendingCount,buffered;
            private double pendingSince,operationSince=-1,cleanupSince=-1;
            private bool done,finished,abortAttempted,abortSucceeded;
            private Exception failure;
            private IUsbPrnDevice device;
            private uint senderId;
            private long reported;
            internal Session(BufferedUsbPrnTransport owner,CancellationToken cancel,Action<long> progress)
            {this.owner=owner;this.cancel=cancel;this.progress=progress;pending=new byte[owner.policy.BlockBytes];}
            internal TransmissionReceipt Run(Action<Stream> producer)
            {
                cancel.ThrowIfCancellationRequested();
                var sender=new Thread(Send) {IsBackground=true,Name="RIP USB sender"};
                var monitor=new Thread(MonitorIo) {IsBackground=true,Name="RIP USB cancellation"};
                sender.Start();monitor.Start();
                try
                {
                    using(var sink=new PrnSinkStream(Enqueue)) producer(sink);
                    lock(gate) {done=true;Monitor.PulseAll(gate);}
                }
                catch(Exception error) {Fail(error);}
                while(!sender.Join(50))
                {
                    try {Report();} catch(Exception error) {Fail(error);}
                }
                lock(gate) {finished=true;Monitor.PulseAll(gate);}
                monitor.Join();
                // Delivery is definitive even if a final observational callback
                // fails. Returning an error here can cause a duplicate print.
                try {Report();} catch(Exception error) {lock(gate) if(!Delivered) Fail(error);}
                try {owner.statistics?.Invoke(stats);} catch(Exception) { }
                if(failure!=null) throw new PrnTransmissionException("usbprint://"+owner.deviceId,stats.SentBytes,abortAttempted,abortSucceeded,failure);
                if(stats.SentBytes==0) throw new PrnTransmissionException("usbprint://"+owner.deviceId,0,false,false,new InvalidDataException("PRN producer emitted no data."));
                return new TransmissionReceipt(stats.SentBytes,"usbprint://"+owner.deviceId);
            }
            private bool Delivered => failure==null && done && stats.ProducedBytes>0 && stats.SentBytes==stats.ProducedBytes;
            private void Fail(Exception error)
            {
                lock(gate) {if(failure==null) failure=error;blocks.Clear();pendingCount=buffered=0;Monitor.PulseAll(gate);}
            }
            private void Report()
            {
                long sent;lock(gate) sent=stats.SentBytes;
                if(sent==reported) return;
                reported=sent;
                try {progress?.Invoke(sent);}
                catch(Exception) {lock(gate) {if(!Delivered) throw;}}
            }
            private void Enqueue(byte[] input,int offset,int count)
            {
                while(count>0)
                {
                    cancel.ThrowIfCancellationRequested();Report();
                    lock(gate)
                    {
                        if(failure!=null) throw failure;
                        if(buffered==owner.policy.CapacityBytes) {Monitor.Wait(gate,50);continue;}
                        int n=Math.Min(count,Math.Min(owner.policy.CapacityBytes-buffered,pending.Length-pendingCount));
                        if(pendingCount==0) pendingSince=clock.Elapsed.TotalMilliseconds;
                        Buffer.BlockCopy(input,offset,pending,pendingCount,n);offset+=n;count-=n;pendingCount+=n;buffered+=n;stats.ProducedBytes+=n;
                        stats.PeakBufferedBytes=Math.Max(stats.PeakBufferedBytes,buffered);
                        if(pendingCount==pending.Length) {blocks.Enqueue(pending);pending=new byte[owner.policy.BlockBytes];pendingCount=0;}
                        Monitor.PulseAll(gate);
                    }
                }
            }
            private byte[] Take()
            {
                lock(gate)
                {
                    while(failure==null)
                    {
                        byte[] block;
                        if(blocks.Count>0) block=blocks.Dequeue();
                        else if(pendingCount>0)
                        {
                            if(!done && clock.Elapsed.TotalMilliseconds-pendingSince<owner.policy.Coalesce.TotalMilliseconds) {Monitor.Wait(gate,10);continue;}
                            block=new byte[pendingCount];Buffer.BlockCopy(pending,0,block,0,pendingCount);pendingCount=0;
                        }
                        else if(done) return null;
                        else {Monitor.Wait(gate,50);continue;}
                        buffered-=block.Length;Monitor.PulseAll(gate);return block;
                    }
                    return null;
                }
            }
            private void Send()
            {
                bool opened=false;
                try
                {
                    lock(gate)
                    {
                        while(failure==null && !done && (buffered==0 || buffered<owner.policy.PrefillBytes)) Monitor.Wait(gate,50);
                        if(failure!=null || buffered==0) return;
                        device=owner.factory();senderId=GetCurrentThreadId();operationSince=clock.Elapsed.TotalMilliseconds;
                    }
                    try {device.Open(owner.deviceId);opened=true;} finally {lock(gate) operationSince=-1;}
                    Connection(true);
                    byte[] block;
                    while((block=Take())!=null)
                    {
                        int offset=0;
                        while(offset<block.Length)
                        {
                            lock(gate) {if(failure!=null) return;operationSince=clock.Elapsed.TotalMilliseconds;stats.WriteCalls++;}
                            try
                            {
                                int n=device.Write(block,offset,block.Length-offset);
                                if(n<=0 || n>block.Length-offset) throw new IOException("WriteFile returned an invalid byte count.");
                                lock(gate) stats.SentBytes+=n;
                                offset+=n;
                            }
                            finally {lock(gate) operationSince=-1;}
                        }
                    }
                }
                catch(Exception error) {Fail(error);}
                finally
                {
                    if(opened)
                    {
                        lock(gate) {if(failure!=null && stats.WriteCalls>0) {abortAttempted=true;cleanupSince=clock.Elapsed.TotalMilliseconds;}}
                        if(abortAttempted)
                        {
                            try {abortSucceeded=device.Abort(owner.abort);} catch(Exception) { }
                            finally {lock(gate) cleanupSince=-1;}
                        }
                    }
                    try {device?.Dispose();} catch(Exception) { }
                    if(opened) Connection(false);
                    lock(gate) {finished=true;Monitor.PulseAll(gate);}
                }
            }
            private void MonitorIo()
            {
                lock(gate)
                {
                    while(!finished)
                    {
                        if(!Delivered)
                        {
                            if(cancel.IsCancellationRequested) Fail(new OperationCanceledException(cancel));
                            if(operationSince>=0 && clock.Elapsed.TotalMilliseconds-operationSince>=owner.policy.WriteTimeout.TotalMilliseconds) Fail(new TimeoutException("USB printer stopped accepting PRN data."));
                        }
                        if(senderId!=0 && device!=null && (failure!=null && operationSince>=0 || cleanupSince>=0 && clock.Elapsed.TotalMilliseconds-cleanupSince>=5000))
                        {
                            try {device.CancelWrite(senderId);stats.CancelRequests++;} catch(Exception) { }
                        }
                        Monitor.Wait(gate,50);
                    }
                }
            }
            private void Connection(bool active) {try {owner.connection?.Invoke(active);} catch(Exception) { }}
            [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        }
    }
}
