// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using STATSTG = System.Runtime.InteropServices.ComTypes.STATSTG;
using System.Threading;
using pyToneRIP.RipCore;

namespace pyToneRIP.RipWindows
{
    public sealed class XpsPageInfo
    {
        public float Width {get;internal set;}
        public float Height {get;internal set;}
        public byte[] SequenceTicket {get;internal set;}
        public byte[] DocumentTicket {get;internal set;}
        public byte[] PageTicket {get;internal set;}
    }

    // The same Windows rasterizer used by the original high-precision path.
    // Its standalone class activation is tested at runtime, not guaranteed by
    // XPSDrv's filter-host documentation. Failure is explicit: no u8 fallback.
    public sealed class XpsNativeDocument : IDisposable
    {
        private readonly int thread=Thread.CurrentThread.ManagedThreadId;
        private readonly List<ComReference> pages=new List<ComReference>();
        private readonly List<byte[]> documentTickets=new List<byte[]>();
        private ComReference package,sequence,factory,rasterizer;
        private byte[] sequenceTicket;
        private bool ownsApartment,disposed;
        private int activePage=-1;
        private float activeX,activeY;
        public int PageCount {get {EnsureOpen();return pages.Count;}}

        public XpsNativeDocument(string path)
        {
            try
            {
                int hr=CoInitializeEx(IntPtr.Zero,0);
                if(hr!=unchecked((int)0x80010106)) {Check(hr);ownsApartment=true;}
                using(var objects=Activate("E974D26D-3D9B-4D47-88CC-3872F2DC3585","0A91B617-D612-4181-BF7C-BE5824E9CC8F"))
                {
                    IntPtr result;
                    Check(objects.Method<OpenPackage>(48)(objects.Pointer,Path.GetFullPath(path),true,out result));
                    package=new ComReference(result);
                }
                factory=Activate("503E79BF-1D09-4764-9D72-1EB0C65967C6","9C16CE3E-10F5-41FD-9DDC-6826669C2FF6");
                sequence=package.Get(3);
                sequenceTicket=Ticket(sequence,7);
                using(var documents=sequence.Get(6))
                {
                    uint count=Count(documents);
                    for(uint i=0;i<count;i++) using(var document=At(documents,i))
                    {
                        byte[] ticket=Ticket(document,7);
                        using(var references=document.Get(6))
                            for(uint j=0,n=Count(references);j<n;j++) {pages.Add(At(references,j));documentTickets.Add(ticket);}
                    }
                }
                if(pages.Count==0) throw new InvalidDataException("XPS package has no pages.");
            }
            catch {Dispose();throw;}
        }
        public XpsPageInfo DescribePage(int index)
        {
            EnsurePage(index);
            using(var page=pages[index].Get(4))
            {
                XpsSize size;Check(page.Method<GetSize>(7)(page.Pointer,out size));
                return new XpsPageInfo {Width=size.Width,Height=size.Height,SequenceTicket=(byte[])sequenceTicket.Clone(),DocumentTicket=(byte[])documentTickets[index].Clone(),PageTicket=Ticket(pages[index],12)};
            }
        }
        public void BeginPage(int index,float dpiX,float dpiY)
        {
            EnsurePage(index);
            if(float.IsNaN(dpiX) || float.IsNaN(dpiY) || float.IsInfinity(dpiX) || float.IsInfinity(dpiY) || dpiX<=0 || dpiY<=0) throw new ArgumentException("Invalid XPS resolution.");
            if(activePage==index && activeX==dpiX && activeY==dpiY) return;
            rasterizer?.Dispose();rasterizer=null;activePage=-1;
            using(var page=pages[index].Get(4))
            {
                IntPtr result;
                Check(factory.Method<CreateRasterizer>(3)(factory.Pointer,page.Pointer,dpiX,dpiY,0,0,3,0,out result));
                rasterizer=new ComReference(result);activePage=index;activeX=dpiX;activeY=dpiY;
            }
        }
        public void RenderRectangle(int x,int y,int width,int height,float[] rgba,CancellationToken cancel)
        {
            EnsureOpen();
            if(rasterizer==null || x<0 || y<0 || width<=0 || height<=0 || rgba==null || (long)width*height*4!=rgba.Length) throw new ArgumentException("Invalid XPS rectangle or buffer.");
            int stride=checked(width*16),bytes=checked(rgba.Length*4);
            cancel.ThrowIfCancellationRequested();
            var notification=new Notification(cancel);
            IntPtr callback=Marshal.GetComInterfaceForObject(notification,typeof(IXpsNotification));
            var pinned=GCHandle.Alloc(rgba,GCHandleType.Pinned);
            try
            {
                IntPtr result;
                int hr=rasterizer.Method<RasterizeRect>(3)(rasterizer.Pointer,x,y,width,height,callback,out result);
                using(var bitmap=new ComReference(result,true))
                {
                    cancel.ThrowIfCancellationRequested();Check(hr);
                    Guid format;Check(bitmap.Method<GetFormat>(4)(bitmap.Pointer,out format));
                    if(format!=new Guid("6FDDC324-4E03-4BFE-B185-3D77768DC91A")) throw new InvalidDataException("Windows high-precision XPS renderer returned a different pixel format.");
                    Check(bitmap.Method<CopyPixels>(7)(bitmap.Pointer,IntPtr.Zero,(uint)stride,(uint)bytes,pinned.AddrOfPinnedObject()));
                }
            }
            finally {pinned.Free();Marshal.Release(callback);GC.KeepAlive(notification);}
        }
        private static byte[] Ticket(ComReference owner,int slot)
        {
            using(var resource=owner.Get(slot,true))
            {
                if(resource.Pointer==IntPtr.Zero) return new byte[0];
                using(var stream=resource.Get(5))
                {
                    STATSTG stat;Check(stream.Method<StreamStat>(12)(stream.Pointer,out stat,1));
                    if(stat.cbSize<0 || stat.cbSize>16*1024*1024) throw new InvalidDataException("XPS PrintTicket exceeds the size limit.");
                    long position;Check(stream.Method<StreamSeek>(5)(stream.Pointer,0,0,out position));
                    byte[] data=new byte[(int)stat.cbSize];uint read;
                    Check(stream.Method<StreamRead>(3)(stream.Pointer,data,(uint)data.Length,out read));
                    if(read!=data.Length) throw new EndOfStreamException("Truncated XPS PrintTicket.");
                    return data;
                }
            }
        }
        private static uint Count(ComReference collection) {uint count;Check(collection.Method<GetCount>(3)(collection.Pointer,out count));return count;}
        private static ComReference At(ComReference collection,uint index) {IntPtr value;Check(collection.Method<GetAt>(4)(collection.Pointer,index,out value));return new ComReference(value);}
        private static ComReference Activate(string classId,string interfaceId)
        {
            Guid clsid=new Guid(classId),iid=new Guid(interfaceId);IntPtr value;
            Check(CoCreateInstance(ref clsid,IntPtr.Zero,1,ref iid,out value));return new ComReference(value);
        }
        private void EnsurePage(int index) {EnsureOpen();if(index<0 || index>=pages.Count) throw new ArgumentOutOfRangeException(nameof(index));}
        internal void EnsureOpen()
        {
            if(disposed) throw new ObjectDisposedException(nameof(XpsNativeDocument));
            if(thread!=Thread.CurrentThread.ManagedThreadId) throw new InvalidOperationException("XPS session must stay on its creating thread.");
        }
        public void Dispose()
        {
            if(disposed) return;
            EnsureOpen();disposed=true;
            rasterizer?.Dispose();foreach(var page in pages) page.Dispose();pages.Clear();factory?.Dispose();sequence?.Dispose();package?.Dispose();
            if(ownsApartment) {CoUninitialize();ownsApartment=false;}
        }
        private static void Check(int hr) {if(hr<0) Marshal.ThrowExceptionForHR(hr);}
        private sealed class ComReference : IDisposable
        {
            internal IntPtr Pointer {get;private set;}
            internal ComReference(IntPtr pointer,bool allowNull=false)
            {if(pointer==IntPtr.Zero && !allowNull) throw new InvalidDataException("Windows returned a null COM object.");Pointer=pointer;}
            internal T Method<T>(int slot) where T:class
            {
                if(Pointer==IntPtr.Zero) throw new ObjectDisposedException(nameof(ComReference));
                return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(Pointer),checked(slot*IntPtr.Size)),typeof(T));
            }
            internal ComReference Get(int slot,bool allowNull=false)
            {IntPtr value;Check(Method<GetObject>(slot)(Pointer,out value));return new ComReference(value,allowNull);}
            public void Dispose() {if(Pointer!=IntPtr.Zero) {Marshal.Release(Pointer);Pointer=IntPtr.Zero;}}
        }
        // Vtable slots and signatures checked against Windows SDK 26100:
        // xpsobjectmodel.h, xpsobjectmodel_1.h, xpsrassvc.h and wincodec.h.
        [StructLayout(LayoutKind.Sequential)] private struct XpsSize {internal float Width,Height;}
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetObject(IntPtr self,out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetCount(IntPtr self,out uint count);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetAt(IntPtr self,uint index,out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)] private delegate int OpenPackage(IntPtr self,[MarshalAs(UnmanagedType.LPWStr)] string path,[MarshalAs(UnmanagedType.Bool)] bool reuse,out IntPtr package);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetSize(IntPtr self,out XpsSize size);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CreateRasterizer(IntPtr self,IntPtr page,float x,float y,int nonText,int text,int format,int background,out IntPtr rasterizer);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int RasterizeRect(IntPtr self,int x,int y,int width,int height,IntPtr callback,out IntPtr bitmap);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetFormat(IntPtr self,out Guid format);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CopyPixels(IntPtr self,IntPtr rectangle,uint stride,uint bytes,IntPtr buffer);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int StreamStat(IntPtr self,out STATSTG stat,uint flags);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int StreamSeek(IntPtr self,long move,uint origin,out long position);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int StreamRead(IntPtr self,[Out,MarshalAs(UnmanagedType.LPArray,SizeParamIndex=2)] byte[] buffer,uint count,out uint read);
        [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved,uint flags);
        [DllImport("ole32.dll")] private static extern void CoUninitialize();
        [DllImport("ole32.dll")] private static extern int CoCreateInstance(ref Guid clsid,IntPtr outer,uint context,ref Guid iid,out IntPtr value);
        [ComVisible(true),Guid("9AB8FD0D-CB94-49C2-9CB0-97EC1D5469D2"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IXpsNotification {[PreserveSig] int Continue();}
        [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
        private sealed class Notification : IXpsNotification
        {
            private readonly CancellationToken cancel;
            internal Notification(CancellationToken cancel) {this.cancel=cancel;}
            public int Continue()=>cancel.IsCancellationRequested ? unchecked((int)0x800704C7):0;
        }
    }
}
