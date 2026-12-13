using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace P22Display
{
    sealed class P22UsbClient : IDisposable
    {
        private static readonly Guid GuidP22WinUsb = new Guid("88bae032-5a81-49f0-bc3d-a4ff138216d6");
        private static readonly Guid GuidUsbDevice = new Guid("a5dcbf10-6530-11d2-901f-00c04fb951ed");

        private const int DIGCF_PRESENT = 0x02, DIGCF_DEVICEINTERFACE = 0x10;
        private const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
        private const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3;
        private const uint FILE_ATTRIBUTE_NORMAL = 0x80, FILE_FLAG_OVERLAPPED = 0x40000000;

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        private struct USB_INTERFACE_DESCRIPTOR { public byte bLength, bDescriptorType, bInterfaceNumber, bAlternateSetting, bNumEndpoints, bInterfaceClass, bInterfaceSubClass, bInterfaceProtocol, iInterface; }
        [StructLayout(LayoutKind.Sequential)]
        private struct WINUSB_PIPE_INFORMATION { public int PipeType; public byte PipeId; public ushort MaximumPacketSize; public byte Interval; }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, int memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData, int deviceInterfaceDetailDataSize, out int requiredSize, IntPtr deviceInfoData);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern SafeFileHandle CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);
        [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_Initialize(SafeFileHandle deviceHandle, out IntPtr interfaceHandle);
        [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_Free(IntPtr interfaceHandle);
        [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_QueryInterfaceSettings(IntPtr interfaceHandle, byte alternateInterfaceNumber, out USB_INTERFACE_DESCRIPTOR usbAltInterfaceDescriptor);
        [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_QueryPipe(IntPtr interfaceHandle, byte alternateInterfaceNumber, byte pipeIndex, out WINUSB_PIPE_INFORMATION pipeInformation);
        [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_SetPipePolicy(IntPtr interfaceHandle, byte pipeId, uint policyType, uint valueLength, ref uint value);
        [DllImport("winusb.dll", SetLastError = true)] private static extern bool WinUsb_WritePipe(IntPtr interfaceHandle, byte pipeId, byte[] buffer, uint bufferLength, out uint lengthTransferred, IntPtr overlapped);

        private SafeFileHandle _deviceHandle;
        private IntPtr _winUsbHandle = IntPtr.Zero;
        private byte[] _txBuf;
        private int _lastTotalLen;
        private readonly byte[] _lenBE = new byte[4];

        public byte BulkOutPipe { get; private set; }
        public byte BulkInPipe { get; private set; }
        public bool IsConnected { get { return _winUsbHandle != IntPtr.Zero && BulkOutPipe != 0; } }
        public bool CanResendLastFrame { get { return IsConnected && _lastTotalLen > 40 && _txBuf != null; } }
        public string LastError { get; private set; }

        public static string FindDevicePath() { return FindByGuid(GuidP22WinUsb) ?? FindByGuid(GuidUsbDevice); }

        private static string FindByGuid(Guid guid)
        {
            IntPtr hDevInfo = SetupDiGetClassDevsW(ref guid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (hDevInfo == IntPtr.Zero || hDevInfo == new IntPtr(-1)) return null;
            try
            {
                var ifaceData = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf(typeof(SP_DEVICE_INTERFACE_DATA)) };
                for (int idx = 0; SetupDiEnumDeviceInterfaces(hDevInfo, IntPtr.Zero, ref guid, idx, ref ifaceData); idx++)
                {
                    int reqSize;
                    SetupDiGetDeviceInterfaceDetailW(hDevInfo, ref ifaceData, IntPtr.Zero, 0, out reqSize, IntPtr.Zero);
                    if (reqSize <= 0) continue;
                    IntPtr detailBuf = Marshal.AllocHGlobal(reqSize);
                    try
                    {
                        Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                        if (SetupDiGetDeviceInterfaceDetailW(hDevInfo, ref ifaceData, detailBuf, reqSize, out reqSize, IntPtr.Zero))
                        {
                            string devPath = Marshal.PtrToStringUni(new IntPtr(detailBuf.ToInt64() + 4));
                            if (devPath != null &&
                                devPath.IndexOf("vid_0db0", StringComparison.OrdinalIgnoreCase) >= 0 &&
                                devPath.IndexOf("pid_037f", StringComparison.OrdinalIgnoreCase) >= 0)
                                return devPath;
                        }
                    }
                    finally { Marshal.FreeHGlobal(detailBuf); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(hDevInfo); }
            return null;
        }

        public bool Connect()
        {
            Disconnect();
            LastError = "";
            string path = FindDevicePath();
            if (path == null) { LastError = "未找到 P22 水冷屏"; return false; }

            _deviceHandle = CreateFileW(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL | FILE_FLAG_OVERLAPPED, IntPtr.Zero);
            if (_deviceHandle == null || _deviceHandle.IsInvalid)
            {
                LastError = "USB 被占用或无权限 (Win32=" + Marshal.GetLastWin32Error() + ")";
                Disconnect();
                return false;
            }
            if (!WinUsb_Initialize(_deviceHandle, out _winUsbHandle))
            {
                LastError = "WinUSB 初始化失败 (Win32=" + Marshal.GetLastWin32Error() + ")";
                Disconnect();
                return false;
            }
            USB_INTERFACE_DESCRIPTOR desc;
            if (!WinUsb_QueryInterfaceSettings(_winUsbHandle, 0, out desc))
            {
                LastError = "读取 USB 接口失败";
                Disconnect();
                return false;
            }
            for (byte i = 0; i < desc.bNumEndpoints; i++)
            {
                WINUSB_PIPE_INFORMATION pipe;
                if (WinUsb_QueryPipe(_winUsbHandle, 0, i, out pipe) && pipe.PipeType == 2)
                {
                    if ((pipe.PipeId & 0x80) != 0) BulkInPipe = pipe.PipeId;
                    else BulkOutPipe = pipe.PipeId;
                }
            }
            if (BulkOutPipe == 0) { LastError = "未找到 Bulk OUT 端点"; Disconnect(); return false; }

            uint timeoutMs = 2000;
            WinUsb_SetPipePolicy(_winUsbHandle, BulkOutPipe, 0x03, 4, ref timeoutMs);
            if (BulkInPipe != 0) WinUsb_SetPipePolicy(_winUsbHandle, BulkInPipe, 0x03, 4, ref timeoutMs);

            LastError = "OK";
            return true;
        }

        public bool SendFrame(byte[] jpgBytes, int jpgLen, int brightness, int sleepMode)
        {
            if (!IsConnected) { LastError = "设备未连接"; return false; }

            _lenBE[0] = (byte)((jpgLen >> 24) & 0xFF);
            _lenBE[1] = (byte)((jpgLen >> 16) & 0xFF);
            _lenBE[2] = (byte)((jpgLen >> 8) & 0xFF);
            _lenBE[3] = (byte)(jpgLen & 0xFF);
            ushort crc = ComputeModbusCrc16(_lenBE);

            int totalLen = 40 + jpgLen;
            if (_txBuf == null || _txBuf.Length < totalLen)
                _txBuf = new byte[Math.Max(totalLen, 131072)];

            _txBuf[0] = 0x5A;
            _txBuf[1] = 0xA5;
            _txBuf[2] = _lenBE[0];
            _txBuf[3] = _lenBE[1];
            _txBuf[4] = _lenBE[2];
            _txBuf[5] = _lenBE[3];
            _txBuf[6] = (byte)((crc >> 8) & 0xFF);
            _txBuf[7] = (byte)(crc & 0xFF);
            _txBuf[8] = (byte)(brightness & 0x7F);
            _txBuf[9] = 0;
            _txBuf[10] = (byte)(sleepMode & 0x01);
            Array.Clear(_txBuf, 11, 29);
            Buffer.BlockCopy(jpgBytes, 0, _txBuf, 40, jpgLen);

            uint written;
            if (!WinUsb_WritePipe(_winUsbHandle, BulkOutPipe, _txBuf, (uint)totalLen, out written, IntPtr.Zero))
            {
                LastError = "USB 发送失败 (Win32=" + Marshal.GetLastWin32Error() + ")";
                Disconnect();
                return false;
            }
            _lastTotalLen = totalLen;
            LastError = "OK";
            return true;
        }

        public bool ResendLastFrame()
        {
            if (!CanResendLastFrame) return false;
            uint written;
            if (!WinUsb_WritePipe(_winUsbHandle, BulkOutPipe, _txBuf, (uint)_lastTotalLen, out written, IntPtr.Zero))
            {
                LastError = "USB 心跳发送失败 (Win32=" + Marshal.GetLastWin32Error() + ")";
                Disconnect();
                return false;
            }
            LastError = "OK";
            return true;
        }

        private static ushort ComputeModbusCrc16(byte[] data)
        {
            ushort crc = 0xFFFF;
            for (int i = 0; i < data.Length; i++)
            {
                crc ^= data[i];
                for (int b = 0; b < 8; b++)
                    crc = (crc & 1) != 0 ? (ushort)((crc >> 1) ^ 0xA001) : (ushort)(crc >> 1);
            }
            return crc;
        }

        public void Disconnect()
        {
            _lastTotalLen = 0;
            if (_winUsbHandle != IntPtr.Zero) { try { WinUsb_Free(_winUsbHandle); } catch { } _winUsbHandle = IntPtr.Zero; }
            if (_deviceHandle != null) { try { _deviceHandle.Dispose(); } catch { } _deviceHandle = null; }
            BulkOutPipe = 0; BulkInPipe = 0;
        }

        public void Dispose() { Disconnect(); }
    }
}
