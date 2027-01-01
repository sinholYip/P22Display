using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace P22Display
{
    /// <summary>
    /// Zero-dependency native WASAPI loopback audio capture + 32-band logarithmic FFT spectrum analyzer.
    /// </summary>
    sealed class AudioSpectrumAnalyzer : IDisposable
    {
        public const int BandCount = 32;
        private const int FftSize = 512;

        private static readonly Guid CLSID_MMDeviceEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        private static readonly Guid IID_IAudioClient = new Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
        private static readonly Guid IID_IAudioCaptureClient = new Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317");
        private static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = new Guid("00000003-0000-0010-8000-00AA00389B71");

        private const uint CLSCTX_ALL = 23;
        private const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
        private const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x00000002;

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
            [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr pClient);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr pClient);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
            [PreserveSig] int OpenPropertyStore(int stgmAccess, out IntPtr ppProperties);
            [PreserveSig] int GetId(out IntPtr ppstrId);
            [PreserveSig] int GetState(out uint pdwState);
        }

        [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioClient
        {
            [PreserveSig] int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
            [PreserveSig] int GetBufferSize(out uint pNumBufferFrames);
            [PreserveSig] int GetStreamLatency(out long phnsLatency);
            [PreserveSig] int GetCurrentPadding(out uint pNumPaddingFrames);
            [PreserveSig] int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
            [PreserveSig] int GetMixFormat(out IntPtr ppDeviceFormat);
            [PreserveSig] int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
            [PreserveSig] int Start();
            [PreserveSig] int Stop();
            [PreserveSig] int Reset();
            [PreserveSig] int SetEventHandle(IntPtr eventHandle);
            [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
        }

        [ComImport, Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioCaptureClient
        {
            [PreserveSig] int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags, out ulong pu64DevicePosition, out ulong pu64QpcPosition);
            [PreserveSig] int ReleaseBuffer(uint numFramesRead);
            [PreserveSig] int GetNextPacketSize(out uint pNumFramesInNextPacket);
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        private readonly object _lock = new object();
        private readonly float[] _bands = new float[BandCount];
        private readonly float[] _sampleRing = new float[FftSize];
        private int _ringPos;

        private readonly double[] _hann = new double[FftSize];
        private readonly double[] _fftRe = new double[FftSize];
        private readonly double[] _fftIm = new double[FftSize];
        private readonly float[] _rawBands = new float[BandCount];

        private volatile bool _enabled;
        private volatile bool _disposed;
        private volatile float _sensitivity = 1.2f;
        private float _bassLevel;
        private volatile bool _hasVisibleEnergy;
        private long _lastAudioTicks;
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private Thread _thread;

        public bool IsActive
        {
            get
            {
                if (!_enabled) return false;
                long last = Interlocked.Read(ref _lastAudioTicks);
                if (last == 0) return false;
                return (double)(System.Diagnostics.Stopwatch.GetTimestamp() - last) / System.Diagnostics.Stopwatch.Frequency < 1.2;
            }
        }
        public bool HasVisibleEnergy { get { return _enabled && _hasVisibleEnergy; } }

        public AudioSpectrumAnalyzer()
        {
            for (int i = 0; i < FftSize; i++)
                _hann[i] = 0.5 * (1.0 - Math.Cos(2.0 * Math.PI * i / (FftSize - 1)));

            _thread = new Thread(CaptureLoop)
            {
                IsBackground = true,
                Name = "P22WasapiLoopback"
            };
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.Start();
        }

        public void Configure(bool enabled, float sensitivity)
        {
            _sensitivity = sensitivity < 0.3f ? 0.3f : (sensitivity > 3.0f ? 3.0f : sensitivity);
            bool prev = _enabled;
            _enabled = enabled;
            if (!enabled)
            {
                lock (_lock)
                {
                    Array.Clear(_bands, 0, _bands.Length);
                    _bassLevel = 0f;
                    _hasVisibleEnergy = false;
                }
            }
            if (enabled != prev)
            {
                try { _wake.Set(); } catch { }
            }
        }

        public void CopySpectrum(float[] dest32, out float bassLevel)
        {
            lock (_lock)
            {
                if (dest32 != null)
                {
                    int n = Math.Min(dest32.Length, BandCount);
                    Array.Copy(_bands, 0, dest32, 0, n);
                }
                bassLevel = _bassLevel;
            }
        }

        private void CaptureLoop()
        {
            while (!_disposed)
            {
                if (!_enabled)
                {
                    try { _wake.WaitOne(350); } catch { break; }
                    continue;
                }

                RunWasapiSession();

                if (!_disposed && _enabled)
                {
                    DecayToZero();
                    try { _wake.WaitOne(800); } catch { break; }
                }
            }
        }

        private void RunWasapiSession()
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            IAudioClient client = null;
            IAudioCaptureClient capture = null;
            IntPtr pMixFmt = IntPtr.Zero;

            try
            {
                Type enumType = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator);
                enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(enumType);
                if (enumerator.GetDefaultAudioEndpoint(0, 0, out device) != 0 || device == null)
                    return;

                string activeDevId = GetDeviceId(device);

                Guid iidClient = IID_IAudioClient;
                object objClient;
                if (device.Activate(ref iidClient, CLSCTX_ALL, IntPtr.Zero, out objClient) != 0 || objClient == null)
                    return;
                client = (IAudioClient)objClient;

                if (client.GetMixFormat(out pMixFmt) != 0 || pMixFmt == IntPtr.Zero)
                    return;

                var fmt = (WAVEFORMATEX)Marshal.PtrToStructure(pMixFmt, typeof(WAVEFORMATEX));
                bool isFloat = (fmt.wFormatTag == 3);
                if (fmt.wFormatTag == 0xFFFE && fmt.cbSize >= 22)
                {
                    byte[] gBytes = new byte[16];
                    Marshal.Copy(new IntPtr(pMixFmt.ToInt64() + 24), gBytes, 0, 16);
                    var subFmt = new Guid(gBytes);
                    isFloat = (subFmt == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT);
                }
                int channels = Math.Max(1, (int)fmt.nChannels);
                int bits = fmt.wBitsPerSample;
                int sampleRate = (int)Math.Max(8000, fmt.nSamplesPerSec);

                // 100ms loopback buffer
                if (client.Initialize(0, AUDCLNT_STREAMFLAGS_LOOPBACK, 1000000, 0, pMixFmt, IntPtr.Zero) != 0)
                    return;

                Guid iidCap = IID_IAudioCaptureClient;
                object objCap;
                if (client.GetService(ref iidCap, out objCap) != 0 || objCap == null)
                    return;
                capture = (IAudioCaptureClient)objCap;

                if (client.Start() != 0) return;

                byte[] byteBuf = null;
                DateTime lastEndpointCheck = DateTime.UtcNow;
                while (_enabled && !_disposed)
                {
                    // Detect default output device switch (e.g. speakers -> headphones) every 2.5s
                    if ((DateTime.UtcNow - lastEndpointCheck).TotalSeconds >= 2.5)
                    {
                        lastEndpointCheck = DateTime.UtcNow;
                        IMMDevice curDef = null;
                        try
                        {
                            if (enumerator.GetDefaultAudioEndpoint(0, 0, out curDef) == 0 && curDef != null)
                            {
                                string curId = GetDeviceId(curDef);
                                if (!string.IsNullOrEmpty(curId) && curId != activeDevId)
                                    break; // restart session on new default audio device
                            }
                        }
                        catch { }
                        finally
                        {
                            if (curDef != null) try { Marshal.ReleaseComObject(curDef); } catch { }
                        }
                    }

                    uint packetLen;
                    int hr = capture.GetNextPacketSize(out packetLen);
                    if (hr < 0) break; // device changed or invalidated

                    bool gotAudio = false;
                    while (packetLen > 0 && _enabled && !_disposed)
                    {
                        IntPtr pData;
                        uint frames;
                        uint flags;
                        ulong devPos, qpcPos;
                        hr = capture.GetBuffer(out pData, out frames, out flags, out devPos, out qpcPos);
                        if (hr < 0) { packetLen = 0; break; }

                        try
                        {
                            if ((flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0 || pData == IntPtr.Zero)
                            {
                                PushSilence((int)frames);
                            }
                            else if (frames > 0 && fmt.nBlockAlign > 0)
                            {
                                int byteCount = (int)frames * fmt.nBlockAlign;
                                if (byteCount > 0 && byteCount <= 2 * 1024 * 1024)
                                {
                                    if (byteBuf == null || byteBuf.Length < byteCount)
                                        byteBuf = new byte[Math.Max(byteCount, 16384)];
                                    Marshal.Copy(pData, byteBuf, 0, byteCount);
                                    PushSamples(byteBuf, byteCount, (int)frames, fmt.nBlockAlign, channels, bits, isFloat);
                                    gotAudio = true;
                                }
                            }
                        }
                        finally
                        {
                            capture.ReleaseBuffer(frames);
                        }

                        if (capture.GetNextPacketSize(out packetLen) < 0) break;
                    }

                    if (gotAudio)
                        ComputeFftAndSmooth(sampleRate);
                    else
                        DecaySlightly();

                    Thread.Sleep(22);
                }

                try { client.Stop(); } catch { }
            }
            catch { }
            finally
            {
                if (pMixFmt != IntPtr.Zero) Marshal.FreeCoTaskMem(pMixFmt);
                if (capture != null) try { Marshal.ReleaseComObject(capture); } catch { }
                if (client != null) try { Marshal.ReleaseComObject(client); } catch { }
                if (device != null) try { Marshal.ReleaseComObject(device); } catch { }
                if (enumerator != null) try { Marshal.ReleaseComObject(enumerator); } catch { }
            }
        }

        private static string GetDeviceId(IMMDevice dev)
        {
            IntPtr pId = IntPtr.Zero;
            try
            {
                if (dev != null && dev.GetId(out pId) == 0 && pId != IntPtr.Zero)
                    return Marshal.PtrToStringUni(pId) ?? "";
            }
            catch { }
            finally
            {
                if (pId != IntPtr.Zero) Marshal.FreeCoTaskMem(pId);
            }
            return "";
        }

        private void PushSilence(int frames)
        {
            int n = Math.Min(frames, FftSize);
            for (int i = 0; i < n; i++)
            {
                _sampleRing[_ringPos] = 0f;
                _ringPos = (_ringPos + 1) & (FftSize - 1);
            }
        }

        private void PushSamples(byte[] buf, int byteCount, int frames, int blockAlign, int channels, int bits, bool isFloat)
        {
            int bytesPerSample = Math.Max(1, bits / 8);
            int stride = blockAlign >= bytesPerSample * channels ? blockAlign : (bytesPerSample * channels);
            float invCh = 1.0f / channels;
            double energy = 0;

            for (int f = 0; f < frames; f++)
            {
                int baseOff = f * stride;
                if (baseOff + channels * bytesPerSample > byteCount) break;
                float mono = 0f;
                if (isFloat && bits == 32)
                {
                    for (int c = 0; c < channels; c++)
                        mono += BitConverter.ToSingle(buf, baseOff + c * 4);
                    mono *= invCh;
                }
                else if (bits == 32)
                {
                    for (int c = 0; c < channels; c++)
                        mono += BitConverter.ToInt32(buf, baseOff + c * 4) / 2147483648f;
                    mono *= invCh;
                }
                else if (bits == 16)
                {
                    for (int c = 0; c < channels; c++)
                        mono += BitConverter.ToInt16(buf, baseOff + c * 2) / 32768f;
                    mono *= invCh;
                }
                else if (bits == 24)
                {
                    for (int c = 0; c < channels; c++)
                    {
                        int o = baseOff + c * 3;
                        int sample = buf[o] | (buf[o + 1] << 8) | ((sbyte)buf[o + 2] << 16);
                        mono += sample / 8388608f;
                    }
                    mono *= invCh;
                }

                energy += mono * mono;
                _sampleRing[_ringPos] = mono;
                _ringPos = (_ringPos + 1) & (FftSize - 1);
            }

            if (energy > 1e-6)
                Interlocked.Exchange(ref _lastAudioTicks, System.Diagnostics.Stopwatch.GetTimestamp());
        }

        private void ComputeFftAndSmooth(int sampleRate)
        {
            int idx = _ringPos;
            for (int i = 0; i < FftSize; i++)
            {
                _fftRe[i] = _sampleRing[idx] * _hann[i];
                _fftIm[i] = 0.0;
                idx = (idx + 1) & (FftSize - 1);
            }

            FftInPlace(_fftRe, _fftIm);

            int half = FftSize / 2;
            double binHz = (double)sampleRate / FftSize;
            double minHz = 45.0;
            double maxHz = Math.Min(12000.0, sampleRate * 0.45);
            double logMin = Math.Log(minHz);
            double logRange = Math.Log(maxHz) - logMin;
            float sens = _sensitivity;

            float bassSum = 0f;
            int bassCount = 0;

            for (int b = 0; b < BandCount; b++)
            {
                double f0 = Math.Exp(logMin + logRange * b / BandCount);
                double f1 = Math.Exp(logMin + logRange * (b + 1) / BandCount);
                int k0 = Math.Max(1, (int)Math.Floor(f0 / binHz));
                int k1 = Math.Min(half - 1, Math.Max(k0, (int)Math.Ceiling(f1 / binHz)));

                double magSum = 0;
                for (int k = k0; k <= k1; k++)
                {
                    double re = _fftRe[k], im = _fftIm[k];
                    magSum += Math.Sqrt(re * re + im * im);
                }
                double avg = magSum / (k1 - k0 + 1);
                // Slight high-frequency tilt compensation so treble bars look lively too
                double tilt = 1.0 + (b / (double)BandCount) * 1.4;
                double db = Math.Log10(1.0 + avg * tilt * 1.8 * sens) * 0.92;
                float val = (float)Math.Max(0.0, Math.Min(1.0, db));
                _rawBands[b] = val;

                if (b < 5) { bassSum += val; bassCount++; }
            }

            float newBass = bassCount > 0 ? bassSum / bassCount : 0f;

            lock (_lock)
            {
                bool any = false;
                for (int b = 0; b < BandCount; b++)
                {
                    float cur = _bands[b];
                    float nxt = _rawBands[b];
                    float val = nxt > cur ? (cur * 0.35f + nxt * 0.65f) : (cur * 0.80f + nxt * 0.20f);
                    if (val < 0.008f) val = 0f;
                    else any = true;
                    _bands[b] = val;
                }
                _bassLevel = newBass > _bassLevel ? (_bassLevel * 0.30f + newBass * 0.70f) : (_bassLevel * 0.84f + newBass * 0.16f);
                if (_bassLevel < 0.008f) _bassLevel = 0f;
                else any = true;
                _hasVisibleEnergy = any;
            }
        }

        private void DecaySlightly()
        {
            lock (_lock)
            {
                bool any = false;
                for (int i = 0; i < BandCount; i++)
                {
                    _bands[i] *= 0.82f;
                    if (_bands[i] < 0.008f) _bands[i] = 0f;
                    else any = true;
                }
                _bassLevel *= 0.84f;
                if (_bassLevel < 0.008f) _bassLevel = 0f;
                else any = true;
                _hasVisibleEnergy = any;
            }
        }

        private void DecayToZero()
        {
            lock (_lock)
            {
                Array.Clear(_bands, 0, _bands.Length);
                _bassLevel = 0f;
                _hasVisibleEnergy = false;
            }
        }

        private static void FftInPlace(double[] re, double[] im)
        {
            int n = re.Length;
            int j = 0;
            for (int i = 0; i < n; i++)
            {
                if (i < j)
                {
                    double tr = re[i]; re[i] = re[j]; re[j] = tr;
                    double ti = im[i]; im[i] = im[j]; im[j] = ti;
                }
                int m = n >> 1;
                while (m >= 1 && j >= m) { j -= m; m >>= 1; }
                j += m;
            }

            for (int len = 2; len <= n; len <<= 1)
            {
                double ang = -2.0 * Math.PI / len;
                double wLenRe = Math.Cos(ang);
                double wLenIm = Math.Sin(ang);
                int half = len >> 1;
                for (int i = 0; i < n; i += len)
                {
                    double wRe = 1.0, wIm = 0.0;
                    for (int k = 0; k < half; k++)
                    {
                        int uIdx = i + k;
                        int vIdx = uIdx + half;
                        double uRe = re[uIdx], uIm = im[uIdx];
                        double vRe = re[vIdx] * wRe - im[vIdx] * wIm;
                        double vIm = re[vIdx] * wIm + im[vIdx] * wRe;
                        re[uIdx] = uRe + vRe;
                        im[uIdx] = uIm + vIm;
                        re[vIdx] = uRe - vRe;
                        im[vIdx] = uIm - vIm;
                        double nWRe = wRe * wLenRe - wIm * wLenIm;
                        wIm = wRe * wLenIm + wIm * wLenRe;
                        wRe = nWRe;
                    }
                }
            }
        }

        public void Dispose()
        {
            _disposed = true;
            _enabled = false;
            try { _wake.Set(); } catch { }
            if (_thread != null && _thread.IsAlive)
            {
                try { _thread.Join(1200); } catch { }
            }
            try { _wake.Dispose(); } catch { }
        }
    }
}
