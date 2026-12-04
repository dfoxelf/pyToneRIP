// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Threading;

namespace pyToneRIP.RipCore
{
    public sealed class TransmissionReceipt
    {
        public long BytesSent {get;}
        public string Destination {get;}
        public TransmissionReceipt(long bytesSent,string destination) {BytesSent=bytesSent;Destination=destination;}
    }
    public sealed class PrnTransmissionException : IOException
    {
        public long BytesSent {get;}
        public string Destination {get;}
        public bool AbortAttempted {get;}
        public bool AbortSucceeded {get;}
        public PrnTransmissionException(string destination,long sent,bool attempted,bool succeeded,Exception inner)
            :base("PRN transmission failed after "+sent+" bytes: "+inner.Message,inner)
        {Destination=destination;BytesSent=sent;AbortAttempted=attempted;AbortSucceeded=succeeded;}
    }
    public interface IPrnTransport
    {
        TransmissionReceipt Send(Action<Stream> producer,CancellationToken cancel,Action<long> progress=null);
    }

    // Write-only stream with no lifetime ownership of its sink. Producers may
    // reuse buffers immediately after Write returns; no buffer is retained.
    public sealed class PrnSinkStream : Stream
    {
        private readonly Action<byte[],int,int> write;
        private long position;
        private bool closed;
        public PrnSinkStream(Action<byte[],int,int> write) {this.write=write??throw new ArgumentNullException(nameof(write));}
        public override bool CanRead=>false;
        public override bool CanWrite=>!closed;
        public override bool CanSeek=>false;
        public override long Length=>position;
        public override long Position {get=>position;set=>throw new NotSupportedException();}
        public override void Write(byte[] buffer,int offset,int count)
        {
            if(closed) throw new ObjectDisposedException(nameof(PrnSinkStream));
            if(buffer==null || offset<0 || count<0 || offset>buffer.Length-count) throw new ArgumentException("Invalid PRN buffer.");
            if(count==0) return;
            write(buffer,offset,count);position=checked(position+count);
        }
        public override void Flush() {if(closed) throw new ObjectDisposedException(nameof(PrnSinkStream));}
        protected override void Dispose(bool disposing) {closed=true;base.Dispose(disposing);}
        public override int Read(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
    }

    public sealed class RawTcpPrnTransport : IPrnTransport
    {
        private readonly string host;
        private readonly int port;
        private readonly TimeSpan timeout;
        private readonly Action<bool> connectionState;
        private readonly Action<string> cancelPrint;
        public RawTcpPrnTransport(string host,int port=9100,TimeSpan? timeout=null,Action<bool> connectionState=null,Action<string> cancelPrint=null)
        {
            if(string.IsNullOrWhiteSpace(host) || port<1 || port>65535 || (timeout.HasValue && timeout.Value<=TimeSpan.Zero)) throw new ArgumentException("Invalid RAW TCP endpoint.");
            this.host=host;this.port=port;this.timeout=timeout??TimeSpan.FromMinutes(5);this.connectionState=connectionState;this.cancelPrint=cancelPrint??(address=>pyToneRIP.Cancellation.EpsonNetworkCancellation.Cancel(address));
        }
        public TransmissionReceipt Send(Action<Stream> producer,CancellationToken cancel,Action<long> progress=null)
        {
            if(producer==null) throw new ArgumentNullException(nameof(producer));
            string destination="raw_tcp://"+host+":"+port;
            Socket socket=null;long sent=0;bool attempted=false,succeeded=false;
            try
            {
                cancel.ThrowIfCancellationRequested();
                using(var sink=new PrnSinkStream((buffer,offset,count)=>
                {
                    cancel.ThrowIfCancellationRequested();
                    if(socket==null) {socket=Connect(cancel);ReportConnection(true);}
                    var stalled=Stopwatch.StartNew();
                    while(count>0)
                    {
                        cancel.ThrowIfCancellationRequested();
                        try
                        {
                            int written=socket.Send(buffer,offset,count,SocketFlags.None);
                            if(written<=0) throw new IOException("Printer closed the RAW TCP connection.");
                            offset+=written;count-=written;sent+=written;stalled.Restart();
                        }
                        catch(SocketException error) when(error.SocketErrorCode==SocketError.WouldBlock || error.SocketErrorCode==SocketError.TimedOut || error.SocketErrorCode==SocketError.IOPending)
                        {
                            if(stalled.Elapsed>=timeout) throw new TimeoutException("Printer stopped accepting PRN data.",error);
                            socket.Poll(50000,SelectMode.SelectWrite);
                        }
                    }
                    progress?.Invoke(sent);
                })) producer(sink);
                if(socket==null || sent==0) throw new InvalidDataException("PRN producer emitted no data.");
                socket.Shutdown(SocketShutdown.Send);
                return new TransmissionReceipt(sent,destination);
            }
            catch(Exception error)
            {
                if(socket!=null && sent>0)
                {
                    attempted=true;
                    try
                    {
                        cancelPrint(host);
                        succeeded=true;
                    }
                    catch(SocketException) { }
                    catch(IOException) { }
                }
                throw new PrnTransmissionException(destination,sent,attempted,succeeded,error);
            }
            finally {if(socket!=null) {socket.Dispose();ReportConnection(false);}}
        }
        private Socket Connect(CancellationToken cancel)
        {
            var socket=new Socket(SocketType.Stream,ProtocolType.Tcp);
            try
            {
                var pending=socket.BeginConnect(host,port,null,null);
                using(var ready=pending.AsyncWaitHandle)
                {
                    var elapsed=Stopwatch.StartNew();
                    while(!ready.WaitOne(50)) {cancel.ThrowIfCancellationRequested();if(elapsed.Elapsed>=timeout) throw new TimeoutException("RAW TCP connection timed out.");}
                }
                socket.EndConnect(pending);cancel.ThrowIfCancellationRequested();socket.Blocking=false;
                return socket;
            }
            catch {socket.Dispose();throw;}
        }
        private void ReportConnection(bool active) {try {connectionState?.Invoke(active);} catch(Exception) { /* Observational status must not interrupt a job. */ }}
    }
}
