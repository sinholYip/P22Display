using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace P22Display
{
    struct SensorData
    {
        public double? CpuTemp;
        public double? GpuTemp;
        public double? CpuUsage;
        public double? GpuUsage;
        public double? RamUsage;
    }

    sealed class SensorReader : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct NvmlUtilization
        {
            public uint gpu;
            public uint memory;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct FILETIME
        {
            public uint dwLowDateTime;
            public uint dwHighDateTime;
            public ulong ToUInt64() { return ((ulong)dwHighDateTime << 32) | dwLowDateTime; }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2", CallingConvention = CallingConvention.Cdecl)]
        private static extern int NvmlInitV2();
        [DllImport("nvml.dll", EntryPoint = "nvmlShutdown", CallingConvention = CallingConvention.Cdecl)]
        private static extern int NvmlShutdown();
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2", CallingConvention = CallingConvention.Cdecl)]
        private static extern int NvmlDeviceGetHandleByIndexV2(uint index, out IntPtr device);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetTemperature", CallingConvention = CallingConvention.Cdecl)]
        private static extern int NvmlDeviceGetTemperature(IntPtr device, uint sensorType, out uint temp);
        [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetUtilizationRates", CallingConvention = CallingConvention.Cdecl)]
        private static extern int NvmlDeviceGetUtilizationRates(IntPtr device, out NvmlUtilization utilization);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr LoadLibraryW(string lpFileName);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FreeLibrary(IntPtr hModule);
        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        private static extern IntPtr GetProcAddress(IntPtr hModule, IntPtr procName);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int HwInitDelegate(uint flags);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void HwDeInitDelegate();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int HwGetNumSensorsDelegate();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void HwPollSensorDelegate(int sensorIndex);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void HwGetSensorNameDelegate(int sensorIndex, byte[] buffer, int bufferLen);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int HwGetReadingDelegate(int readingType, int sensorIndex, int readingIndex, byte[] outStruct);

        private const int ReadingStructSize = 464;
        private readonly string _cpuMatch;
        private IntPtr _nvmlDevice = IntPtr.Zero;
        private IntPtr _hwModule = IntPtr.Zero;
        private HwInitDelegate _hwInit;
        private HwDeInitDelegate _hwDeInit;
        private HwGetNumSensorsDelegate _hwGetNumSensors;
        private HwPollSensorDelegate _hwPollSensor;
        private HwGetSensorNameDelegate _hwGetSensorName;
        private HwGetReadingDelegate _hwGetReading;

        private int _cpuSensorIdx = -1, _cpuReadingIdx = -1;
        private int _gpuSensorIdx = -1, _gpuReadingIdx = -1;
        private readonly byte[] _readingBuf = new byte[ReadingStructSize];

        private bool _hasPrevCpuTimes;
        private ulong _prevIdle, _prevKernel, _prevUser;
        private double? _lastCpuUsage;

        public bool NvmlReady { get; private set; }
        public bool HwInfoReady { get; private set; }
        public int HwInfoSensorCount { get; private set; }
        public string MatchedCpuSensor { get; private set; }
        public string MatchedGpuSensor { get; private set; }

        public SensorReader(string cpuMatch)
        {
            _cpuMatch = string.IsNullOrEmpty(cpuMatch) ? "CPU (Tctl/Tdie)" : cpuMatch;
        }

        public void Initialize()
        {
            if (!NvmlReady) InitNvml();
            if (!HwInfoReady) InitHwInfo();
            ReadCpuUsageSample();
        }

        private void InitNvml()
        {
            try
            {
                if (NvmlInitV2() == 0)
                {
                    IntPtr dev;
                    if (NvmlDeviceGetHandleByIndexV2(0, out dev) == 0 && dev != IntPtr.Zero)
                    {
                        _nvmlDevice = dev;
                        NvmlReady = true;
                        MatchedGpuSensor = "NVIDIA NVML GPU0";
                    }
                    else
                    {
                        try { NvmlShutdown(); } catch { }
                    }
                }
            }
            catch { }
        }

        private void InitHwInfo()
        {
            try
            {
                if (_hwModule != IntPtr.Zero)
                {
                    try { FreeLibrary(_hwModule); } catch { }
                    _hwModule = IntPtr.Zero;
                }

                string localDll = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "HWiNFO64.dll");
                string msiDll = @"C:\Program Files (x86)\MSI_EZ_Display_P22\HWiNFO64.dll";
                string dllPath = File.Exists(localDll) ? localDll : (File.Exists(msiDll) ? msiDll : null);
                if (dllPath == null) return;

                _hwModule = LoadLibraryW(dllPath);
                if (_hwModule == IntPtr.Zero) return;

                _hwInit = GetOrdinal<HwInitDelegate>(721);
                _hwDeInit = GetOrdinal<HwDeInitDelegate>(391);
                _hwGetNumSensors = GetOrdinal<HwGetNumSensorsDelegate>(606);
                _hwPollSensor = GetOrdinal<HwPollSensorDelegate>(855);
                _hwGetSensorName = GetOrdinal<HwGetSensorNameDelegate>(379);
                _hwGetReading = GetOrdinal<HwGetReadingDelegate>(428);

                if (_hwInit == null || _hwGetNumSensors == null || _hwPollSensor == null ||
                    _hwGetSensorName == null || _hwGetReading == null)
                {
                    FreeLibrary(_hwModule); _hwModule = IntPtr.Zero;
                    return;
                }

                if (_hwInit(0x40) != 0)
                {
                    FreeLibrary(_hwModule); _hwModule = IntPtr.Zero;
                    return;
                }

                HwInfoSensorCount = _hwGetNumSensors();
                if (HwInfoSensorCount <= 0)
                {
                    if (_hwDeInit != null) try { _hwDeInit(); } catch { }
                    FreeLibrary(_hwModule); _hwModule = IntPtr.Zero;
                    return;
                }

                HwInfoReady = true;
                DiscoverSensors();
            }
            catch
            {
                if (_hwModule != IntPtr.Zero)
                {
                    try { FreeLibrary(_hwModule); } catch { }
                    _hwModule = IntPtr.Zero;
                }
            }
        }

        private T GetOrdinal<T>(int ordinal) where T : class
        {
            IntPtr p = GetProcAddress(_hwModule, (IntPtr)ordinal);
            return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
        }

        private void DiscoverSensors()
        {
            byte[] nameBuf = new byte[256];
            byte[] readingBuf = new byte[ReadingStructSize];
            int bestCpuScore = -1, bestGpuScore = 0;

            for (int s = 0; s < HwInfoSensorCount; s++)
            {
                Array.Clear(nameBuf, 0, nameBuf.Length);
                _hwPollSensor(s);
                _hwGetSensorName(s, nameBuf, nameBuf.Length);
                string sensorName = ReadCString(nameBuf, 0, nameBuf.Length);
                if (string.IsNullOrEmpty(sensorName)) continue;

                bool isCpuGroup = sensorName.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0;
                bool isGpuGroup = sensorName.IndexOf("GPU", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!isCpuGroup && !isGpuGroup) continue;

                for (int r = 0; r < 512; r++)
                {
                    Array.Clear(readingBuf, 0, readingBuf.Length);
                    if (_hwGetReading(1, s, r, readingBuf) == 0) continue;
                    if (BitConverter.ToInt32(readingBuf, 0) == 0) continue;

                    double val = BitConverter.ToDouble(readingBuf, 8);
                    if (val < -20 || val > 150) continue;

                    string label = ReadCString(readingBuf, 0x148, 128);
                    if (string.IsNullOrEmpty(label)) continue;

                    if (isCpuGroup)
                    {
                        int score = ScoreCpuLabel(sensorName, label);
                        if (score > bestCpuScore)
                        {
                            bestCpuScore = score;
                            _cpuSensorIdx = s;
                            _cpuReadingIdx = r;
                            MatchedCpuSensor = label;
                        }
                    }

                    if (isGpuGroup)
                    {
                        int score = ScoreGpuLabel(sensorName, label);
                        if (score > bestGpuScore)
                        {
                            bestGpuScore = score;
                            _gpuSensorIdx = s;
                            _gpuReadingIdx = r;
                            if (!NvmlReady)
                                MatchedGpuSensor = ShortenGpuName(sensorName) + " / " + label;
                        }
                    }
                }
            }
        }

        private static string ShortenGpuName(string sensorName)
        {
            int idx = sensorName.IndexOf("RTX", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                string sub = sensorName.Substring(idx);
                int colon = sub.IndexOf(':');
                return colon > 0 ? sub.Substring(0, colon).Trim() : sub.Trim();
            }
            return sensorName.Length > 24 ? sensorName.Substring(0, 24) : sensorName;
        }

        private int ScoreCpuLabel(string sensorName, string label)
        {
            if (label.IndexOf(_cpuMatch, StringComparison.OrdinalIgnoreCase) >= 0) return 100;
            if (label.IndexOf("Tctl/Tdie", StringComparison.OrdinalIgnoreCase) >= 0) return 95;
            if (label.IndexOf("CPU Package", StringComparison.OrdinalIgnoreCase) >= 0) return 90;
            if (label.IndexOf("CPU Die (average)", StringComparison.OrdinalIgnoreCase) >= 0) return 85;
            if (label.IndexOf("Core Max", StringComparison.OrdinalIgnoreCase) >= 0) return 80;
            if (label.IndexOf("CPU", StringComparison.OrdinalIgnoreCase) >= 0 && label.IndexOf("Temp", StringComparison.OrdinalIgnoreCase) >= 0) return 70;
            if (label.Equals("CPU", StringComparison.OrdinalIgnoreCase)) return 65;
            if (sensorName.IndexOf("Enhanced", StringComparison.OrdinalIgnoreCase) >= 0) return 40;
            return 10;
        }

        private int ScoreGpuLabel(string sensorName, string label)
        {
            int score = 0;
            if (sensorName.IndexOf("dGPU", StringComparison.OrdinalIgnoreCase) >= 0) score += 200;
            if (sensorName.IndexOf("NVIDIA", StringComparison.OrdinalIgnoreCase) >= 0 ||
                sensorName.IndexOf("GeForce", StringComparison.OrdinalIgnoreCase) >= 0 ||
                sensorName.IndexOf("RTX", StringComparison.OrdinalIgnoreCase) >= 0) score += 100;
            if (sensorName.IndexOf("iGPU", StringComparison.OrdinalIgnoreCase) >= 0) score -= 300;

            if (label.Equals("GPU Temperature", StringComparison.OrdinalIgnoreCase)) score += 100;
            else if (label.IndexOf("GPU Temp", StringComparison.OrdinalIgnoreCase) >= 0 &&
                label.IndexOf("Hot Spot", StringComparison.OrdinalIgnoreCase) < 0 &&
                label.IndexOf("Memory", StringComparison.OrdinalIgnoreCase) < 0) score += 80;
            else score += 10;
            return score;
        }

        private double? ReadCpuUsageSample()
        {
            try
            {
                FILETIME idleFt, kernelFt, userFt;
                if (GetSystemTimes(out idleFt, out kernelFt, out userFt))
                {
                    ulong idle = idleFt.ToUInt64();
                    ulong kernel = kernelFt.ToUInt64();
                    ulong user = userFt.ToUInt64();
                    if (_hasPrevCpuTimes)
                    {
                        ulong dIdle = idle - _prevIdle;
                        ulong dKernel = kernel - _prevKernel;
                        ulong dUser = user - _prevUser;
                        ulong total = dKernel + dUser;
                        if (total > 0)
                        {
                            double usage = (double)(total - dIdle) * 100.0 / total;
                            if (usage < 0) usage = 0;
                            if (usage > 100) usage = 100;
                            _lastCpuUsage = usage;
                        }
                    }
                    _prevIdle = idle;
                    _prevKernel = kernel;
                    _prevUser = user;
                    _hasPrevCpuTimes = true;
                }
            }
            catch { }
            return _lastCpuUsage;
        }

        private static double? ReadRamUsage()
        {
            try
            {
                var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX)) };
                if (GlobalMemoryStatusEx(ref mem))
                    return mem.dwMemoryLoad;
            }
            catch { }
            return null;
        }

        public SensorData Read()
        {
            var data = new SensorData
            {
                CpuUsage = ReadCpuUsageSample(),
                RamUsage = ReadRamUsage()
            };

            if (NvmlReady && _nvmlDevice != IntPtr.Zero)
            {
                try
                {
                    uint temp;
                    if (NvmlDeviceGetTemperature(_nvmlDevice, 0, out temp) == 0)
                        data.GpuTemp = temp;

                    NvmlUtilization util;
                    if (NvmlDeviceGetUtilizationRates(_nvmlDevice, out util) == 0)
                        data.GpuUsage = util.gpu;
                }
                catch { }
            }

            if (HwInfoReady)
            {
                if (_cpuSensorIdx >= 0 && _cpuReadingIdx >= 0)
                {
                    try
                    {
                        _hwPollSensor(_cpuSensorIdx);
                        Array.Clear(_readingBuf, 0, _readingBuf.Length);
                        if (_hwGetReading(1, _cpuSensorIdx, _cpuReadingIdx, _readingBuf) != 0 && BitConverter.ToInt32(_readingBuf, 0) != 0)
                            data.CpuTemp = BitConverter.ToDouble(_readingBuf, 8);
                    }
                    catch { }
                }
                if (!data.GpuTemp.HasValue && _gpuSensorIdx >= 0 && _gpuReadingIdx >= 0)
                {
                    try
                    {
                        _hwPollSensor(_gpuSensorIdx);
                        Array.Clear(_readingBuf, 0, _readingBuf.Length);
                        if (_hwGetReading(1, _gpuSensorIdx, _gpuReadingIdx, _readingBuf) != 0 && BitConverter.ToInt32(_readingBuf, 0) != 0)
                            data.GpuTemp = BitConverter.ToDouble(_readingBuf, 8);
                    }
                    catch { }
                }
            }

            return data;
        }

        private static string ReadCString(byte[] buf, int offset, int maxLen)
        {
            int end = offset, limit = Math.Min(buf.Length, offset + maxLen);
            while (end < limit && buf[end] != 0) end++;
            return end == offset ? "" : Encoding.ASCII.GetString(buf, offset, end - offset);
        }

        public void Dispose()
        {
            if (HwInfoReady && _hwDeInit != null) { try { _hwDeInit(); } catch { } HwInfoReady = false; }
            if (_hwModule != IntPtr.Zero) { try { FreeLibrary(_hwModule); } catch { } _hwModule = IntPtr.Zero; }
            if (NvmlReady) { try { NvmlShutdown(); } catch { } NvmlReady = false; }
        }
    }
}
