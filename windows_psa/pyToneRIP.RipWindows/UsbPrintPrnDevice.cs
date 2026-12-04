// Copyright (C) 2026 Alexander Eichhorn
// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
namespace pyToneRIP.RipWindows
{
    internal sealed class UsbPrintPrnDevice : IUsbPrnDevice
    {
        private const uint DigcfPresent=2,DigcfDeviceInterface=16;
        private static readonly Guid UsbPrintInterface=new Guid("28d78fad-5a12-11d1-ae5b-0000f803a8c2");
        private static readonly IntPtr InvalidHandleValue=new IntPtr(-1);
        private SafeFileHandle handle;
        private readonly uint shareMode;

        internal UsbPrintPrnDevice(bool exclusive = false) => shareMode = exclusive ? 0u : 3u;

        public void Open(string deviceId)
        {
            if(handle!=null) throw new InvalidOperationException("USB device is already open.");
            IntPtr value=CreateFileW(FindInterfacePath(deviceId),0x40000000,shareMode,IntPtr.Zero,3,0x80,IntPtr.Zero);
            if(value==InvalidHandleValue) throw new Win32Exception(Marshal.GetLastWin32Error(),"Open USBPRINT interface failed.");
            handle=new SafeFileHandle(value,true);
        }
        public int Write(byte[] buffer,int offset,int count)
        {
            if(handle==null || handle.IsClosed) throw new ObjectDisposedException(nameof(UsbPrintPrnDevice));
            if(buffer==null || offset<0 || count<0 || offset>buffer.Length-count) throw new ArgumentException("Invalid USB buffer.");
            var pinned=GCHandle.Alloc(buffer,GCHandleType.Pinned);
            try
            {
                uint written;
                if(!WriteSynchronous(handle,IntPtr.Add(pinned.AddrOfPinnedObject(),offset),(uint)count,out written,IntPtr.Zero))
                    throw new Win32Exception(Marshal.GetLastWin32Error(),"Write USBPRINT interface failed.");
                return checked((int)written);
            }
            finally {pinned.Free();}
        }
        public bool Abort(byte[] payload)
        {
            int offset=0;
            try
            {
                while(offset<payload.Length)
                {
                    int written=Write(payload,offset,payload.Length-offset);
                    if(written<=0 || written>payload.Length-offset) throw new IOException("USB abort returned an invalid byte count.");
                    offset+=written;
                }
            }
            catch(IOException) { }
            catch(Win32Exception) { }
            uint returned;
            // USB class reset is last; no bulk writes may follow it.
            if (!DeviceIoControl(handle, 0x220040, IntPtr.Zero, 0, IntPtr.Zero, 0, out returned, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error(),"USB print cancellation failed.");
            return true;
        }
        public void CancelWrite(uint issuingThread)
        {
            using(var thread=OpenThread(1,false,issuingThread))
            {
                if(thread.IsInvalid)
                {
                    int error=Marshal.GetLastWin32Error();
                    if(error==87) return;
                    throw new Win32Exception(error,"Open USB sender thread failed.");
                }
                if(!CancelSynchronousIo(thread))
                {
                    int error=Marshal.GetLastWin32Error();
                    if(error!=1168) throw new Win32Exception(error,"Cancel USB synchronous I/O failed.");
                }
            }
        }
        public void Dispose() {handle?.Dispose();}
        [DllImport("kernel32.dll",EntryPoint="WriteFile",SetLastError=true)]
        private static extern bool WriteSynchronous(SafeFileHandle handle,IntPtr buffer,uint count,out uint written,IntPtr overlapped);
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern SafeFileHandle OpenThread(uint access,bool inherit,uint threadId);
        [DllImport("kernel32.dll",SetLastError=true)]
        private static extern bool CancelSynchronousIo(SafeFileHandle thread);
        [DllImport("kernel32.dll", SetLastError=true)]
        private static extern bool DeviceIoControl(SafeFileHandle handle,uint code,IntPtr input,uint inputSize,IntPtr output,uint outputSize,out uint returned,IntPtr overlapped);
            private static string FindInterfacePath(string deviceInstanceId)
            {
                uint node;
                if (CM_Locate_DevNodeW(out node, deviceInstanceId, 0) != 0)
                    throw new InvalidOperationException("The selected USB printer is disconnected.");
                uint parent;
                if (CM_Get_Parent(out parent, node, 0) != 0)
                    throw new InvalidOperationException("The USB printer has no USB parent interface.");
                uint length;
                if (CM_Get_Device_ID_Size(out length, parent, 0) != 0)
                    throw new InvalidOperationException("Could not read the USB printer parent identity.");
                var parentId = new StringBuilder(checked((int)length + 1));
                if (CM_Get_Device_IDW(parent, parentId, length + 1, 0) != 0)
                    throw new InvalidOperationException("Could not read the USB printer parent identity.");
                var interfaceGuid = UsbPrintInterface;
                var devices = SetupDiGetClassDevsW(ref interfaceGuid, null, IntPtr.Zero,
                    DigcfPresent | DigcfDeviceInterface);
                if (devices == InvalidHandleValue)
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not enumerate USB printer interfaces.");
                try
                {
                    for (uint index = 0; ; index++)
                    {
                        var interfaceData = new SpDeviceInterfaceData { cbSize = Marshal.SizeOf(typeof(SpDeviceInterfaceData)) };
                        if (!SetupDiEnumDeviceInterfaces(devices, IntPtr.Zero, ref interfaceGuid,
                            index, ref interfaceData))
                        {
                            var error = Marshal.GetLastWin32Error();
                            if (error == 259) break;
                            throw new Win32Exception(error, "Could not enumerate USB printer interfaces.");
                        }
                        uint required;
                        var info = new SpDevInfoData { cbSize = Marshal.SizeOf(typeof(SpDevInfoData)) };
                        SetupDiGetDeviceInterfaceDetailW(devices, ref interfaceData, IntPtr.Zero, 0,
                            out required, ref info);
                        if (required == 0 || required > 65536)
                            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not read USB printer interface size.");
                        var detail = Marshal.AllocHGlobal(checked((int)required));
                        try
                        {
                            Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                            if (!SetupDiGetDeviceInterfaceDetailW(devices, ref interfaceData, detail,
                                required, out required, ref info))
                                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not read USB printer interface.");
                            var instanceId = new StringBuilder(1024);
                            if (!SetupDiGetDeviceInstanceIdW(devices, ref info, instanceId,
                                instanceId.Capacity, IntPtr.Zero))
                                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not read USB printer interface identity.");
                            if (string.Equals(instanceId.ToString(), parentId.ToString(), StringComparison.OrdinalIgnoreCase))
                                return Marshal.PtrToStringUni(IntPtr.Add(detail, 4));
                        }
                        finally { Marshal.FreeHGlobal(detail); }
                    }
                }
                finally { SetupDiDestroyDeviceInfoList(devices); }
                throw new InvalidOperationException("The USB printer interface was not found.");
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct SpDeviceInterfaceData
            {
                public int cbSize;
                public Guid InterfaceClassGuid;
                public int Flags;
                public IntPtr Reserved;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct SpDevInfoData
            {
                public int cbSize;
                public Guid ClassGuid;
                public int DevInst;
                public IntPtr Reserved;
            }

            [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
            private static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
            [DllImport("cfgmgr32.dll")]
            private static extern uint CM_Get_Parent(out uint parent, uint node, uint flags);
            [DllImport("cfgmgr32.dll")]
            private static extern uint CM_Get_Device_ID_Size(out uint length, uint node, uint flags);
            [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
            private static extern uint CM_Get_Device_IDW(uint node, StringBuilder value, uint length, uint flags);
            [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern IntPtr SetupDiGetClassDevsW(ref Guid guid, string enumerator,
                IntPtr parent, uint flags);
            [DllImport("setupapi.dll", SetLastError = true)]
            private static extern bool SetupDiEnumDeviceInterfaces(IntPtr devices, IntPtr data,
                ref Guid guid, uint index, ref SpDeviceInterfaceData interfaceData);
            [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr devices,
                ref SpDeviceInterfaceData interfaceData, IntPtr detail, uint detailSize,
                out uint requiredSize, ref SpDevInfoData deviceInfoData);
            [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern bool SetupDiGetDeviceInstanceIdW(IntPtr devices,
                ref SpDevInfoData deviceInfoData, StringBuilder instanceId, int capacity,
                IntPtr requiredSize);
            [DllImport("setupapi.dll", SetLastError = true)]
            private static extern bool SetupDiDestroyDeviceInfoList(IntPtr devices);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern IntPtr CreateFileW(string name, uint access, uint share,
                IntPtr security, uint creation, uint flags, IntPtr template);
    }
}
