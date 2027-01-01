using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace P22Display
{
    sealed class VideoBackgroundPlayer : IDisposable
    {
        private static readonly Guid MF_MT_MAJOR_TYPE = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        private static readonly Guid MF_MT_SUBTYPE = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        private static readonly Guid MF_MT_FRAME_SIZE = new Guid("1652c33d-d6b2-4012-b834-72030849a37d");
        private static readonly Guid MF_MT_FRAME_RATE = new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
        private static readonly Guid MF_MT_DEFAULT_STRIDE = new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        private static readonly Guid MF_MT_MINIMUM_DISPLAY_APERTURE = new Guid("d7388766-18fe-48c6-a177-ee894867c8c4");
        private static readonly Guid MFMediaType_Video = new Guid("73646976-0000-0010-8000-00AA00389B71");
        private static readonly Guid MFVideoFormat_NV12 = new Guid("3231564E-0000-0010-8000-00AA00389B71");
        private static readonly Guid MFVideoFormat_RGB32 = new Guid("00000016-0000-0010-8000-00AA00389B71");

        private const uint MF_SOURCE_READER_ALL_STREAMS = 0xFFFFFFFE;
        private const uint MF_SOURCE_READER_FIRST_VIDEO_STREAM = 0xFFFFFFFC;
        private const uint MF_SOURCE_READERF_ERROR = 0x00000001;
        private const uint MF_SOURCE_READERF_ENDOFSTREAM = 0x00000002;
        private const uint MF_SOURCE_READERF_NATIVEMEDIATYPECHANGED = 0x00000010;
        private const uint MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED = 0x00000020;

        [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint dwFlags);
        [DllImport("mfplat.dll")] private static extern int MFShutdown();
        [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out IMFAttributes ppMFType);
        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
        private static extern int MFCreateSourceReaderFromURL(string pwszURL, IntPtr pAttributes, out IMFSourceReader ppSourceReader);

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3")]
        private interface IMFAttributes
        {
            [PreserveSig] int GetItem(ref Guid guidKey, IntPtr pValue);
            [PreserveSig] int GetItemType(ref Guid guidKey, out int pType);
            [PreserveSig] int CompareItem(ref Guid guidKey, IntPtr value, out bool pbResult);
            [PreserveSig] int Compare(IMFAttributes pTheirs, int matchType, out bool pbResult);
            [PreserveSig] int GetUINT32(ref Guid guidKey, out uint punValue);
            [PreserveSig] int GetUINT64(ref Guid guidKey, out ulong punValue);
            [PreserveSig] int GetDouble(ref Guid guidKey, out double pfValue);
            [PreserveSig] int GetGUID(ref Guid guidKey, out Guid pguidValue);
            [PreserveSig] int GetStringLength(ref Guid guidKey, out uint pcchLength);
            [PreserveSig] int GetString(ref Guid guidKey, IntPtr pwszValue, uint cchBufSize, out uint pcchLength);
            [PreserveSig] int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
            [PreserveSig] int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
            [PreserveSig] int GetBlob(ref Guid guidKey, byte[] pBuf, uint cbBufSize, out uint pcbBlobSize);
            [PreserveSig] int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
            [PreserveSig] int GetUnknown(ref Guid guidKey, ref Guid riid, out IntPtr ppv);
            [PreserveSig] int SetItem(ref Guid guidKey, IntPtr value);
            [PreserveSig] int DeleteItem(ref Guid guidKey);
            [PreserveSig] int DeleteAllItems();
            [PreserveSig] int SetUINT32(ref Guid guidKey, uint unValue);
            [PreserveSig] int SetUINT64(ref Guid guidKey, ulong unValue);
            [PreserveSig] int SetDouble(ref Guid guidKey, double fValue);
            [PreserveSig] int SetGUID(ref Guid guidKey, ref Guid guidValue);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("045FA593-8799-42b8-BC8D-8968C6453507")]
        private interface IMFMediaBuffer
        {
            [PreserveSig] int Lock(out IntPtr ppbBuffer, out uint pcbMaxLength, out uint pcbCurrentLength);
            [PreserveSig] int Unlock();
            [PreserveSig] int GetCurrentLength(out uint pcbCurrentLength);
            [PreserveSig] int SetCurrentLength(uint cbCurrentLength);
            [PreserveSig] int GetMaxLength(out uint pcbMaxLength);
        }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ConvertToContiguousBufferDel(IntPtr pSample, out IMFMediaBuffer ppBuffer);

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993")]
        private interface IMFSourceReader
        {
            [PreserveSig] int GetStreamSelection(uint dwStreamIndex, out bool pfSelected);
            [PreserveSig] int SetStreamSelection(uint dwStreamIndex, bool fSelected);
            [PreserveSig] int GetNativeMediaType(uint dwStreamIndex, uint dwMediaTypeIndex, out IMFAttributes ppMediaType);
            [PreserveSig] int GetCurrentMediaType(uint dwStreamIndex, out IMFAttributes ppMediaType);
            [PreserveSig] int SetCurrentMediaType(uint dwStreamIndex, IntPtr pdwReserved, IMFAttributes pMediaType);
            [PreserveSig] int SetCurrentPosition(ref Guid guidTimeFormat, ref PROPVARIANT varPosition);
            [PreserveSig] int ReadSample(uint dwStreamIndex, uint dwControlFlags, out uint pdwActualStreamIndex, out uint pdwStreamFlags, out long pllTimestamp, out IntPtr ppSample);
        }

        [StructLayout(LayoutKind.Explicit, Size = 24)]
        private struct PROPVARIANT
        {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(8)] public long hVal;
        }

        private bool _mfStarted;
        private IMFSourceReader _reader;
        private int _width;
        private int _height;
        private int _cropW;
        private int _cropH;
        private int _outW;
        private int _outH;
        private int[] _mapX;
        private int[] _mapY;
        private int _stride;
        private bool _isNv12;
        private const int MaxShortSide = 600;
        private byte[] _rawBuf;
        private byte[] _rgbBuf;
        private Bitmap _frameBmp;
        private IntPtr _cachedVtbl;
        private ConvertToContiguousBufferDel _cachedConvertDel;

        private double _nativeFps = 24.0;
        private double _frameAccum;
        private readonly Stopwatch _clock = new Stopwatch();

        public bool IsLoaded { get { return _reader != null && _cropW > 0 && _cropH > 0; } }

        public static bool IsVideoFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            return ext == ".mp4" || ext == ".avi" || ext == ".mov" || ext == ".wmv" || ext == ".m4v" || ext == ".mkv";
        }

        public bool Open(string filePath)
        {
            Close();
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return false;

            try
            {
                if (!_mfStarted)
                {
                    if (MFStartup(0x00020070, 0) < 0) return false;
                    _mfStarted = true;
                }

                if (MFCreateSourceReaderFromURL(filePath, IntPtr.Zero, out _reader) < 0 || _reader == null)
                {
                    Close();
                    return false;
                }

                _reader.SetStreamSelection(MF_SOURCE_READER_ALL_STREAMS, false);
                _reader.SetStreamSelection(MF_SOURCE_READER_FIRST_VIDEO_STREAM, true);

                IMFAttributes mt = null;
                try
                {
                    if (MFCreateMediaType(out mt) < 0 || mt == null)
                    {
                        Close();
                        return false;
                    }
                    Guid gMaj = MF_MT_MAJOR_TYPE, gSub = MF_MT_SUBTYPE, gVid = MFMediaType_Video, gNv12 = MFVideoFormat_NV12;
                    mt.SetGUID(ref gMaj, ref gVid);
                    mt.SetGUID(ref gSub, ref gNv12);

                    if (_reader.SetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, IntPtr.Zero, mt) >= 0)
                    {
                        _isNv12 = true;
                    }
                    else
                    {
                        Guid gRgb = MFVideoFormat_RGB32;
                        mt.SetGUID(ref gSub, ref gRgb);
                        if (_reader.SetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, IntPtr.Zero, mt) >= 0)
                            _isNv12 = false;
                        else
                        {
                            Close();
                            return false;
                        }
                    }
                }
                finally
                {
                    if (mt != null) try { Marshal.ReleaseComObject(mt); } catch { }
                }

                RefreshMediaTypeInfo();
                _frameAccum = 1.0;
                _clock.Restart();
                return IsLoaded;
            }
            catch
            {
                Close();
                return false;
            }
        }

        private void RefreshMediaTypeInfo()
        {
            IMFAttributes cur;
            if (_reader.GetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM, out cur) < 0 || cur == null)
                return;

            try
            {
                Guid gSize = MF_MT_FRAME_SIZE, gStride = MF_MT_DEFAULT_STRIDE, gAp = MF_MT_MINIMUM_DISPLAY_APERTURE, gFps = MF_MT_FRAME_RATE;
                ulong sz = 0;
                cur.GetUINT64(ref gSize, out sz);
                _width = (int)(sz >> 32);
                _height = (int)(sz & 0xFFFFFFFF);
                _cropW = _width;
                _cropH = _height;

                ulong fpsRaw = 0;
                if (cur.GetUINT64(ref gFps, out fpsRaw) >= 0 && fpsRaw > 0)
                {
                    uint num = (uint)(fpsRaw >> 32);
                    uint den = (uint)(fpsRaw & 0xFFFFFFFF);
                    if (den > 0 && num > 0)
                    {
                        double f = (double)num / den;
                        if (f >= 5.0 && f <= 120.0) _nativeFps = f;
                    }
                }

                byte[] ap = new byte[16];
                uint apLen = 0;
                if (cur.GetBlob(ref gAp, ap, 16, out apLen) >= 0 && apLen >= 16)
                {
                    int aw = BitConverter.ToInt32(ap, 8);
                    int ah = BitConverter.ToInt32(ap, 12);
                    if (aw > 0 && aw <= _width && ah > 0 && ah <= _height)
                    {
                        _cropW = aw;
                        _cropH = ah;
                    }
                }

                uint strideU = 0;
                cur.GetUINT32(ref gStride, out strideU);
                int s = unchecked((int)strideU);
                _stride = s != 0 ? Math.Abs(s) : (_isNv12 ? _width : _width * 4);
            }
            finally
            {
                Marshal.ReleaseComObject(cur);
            }
        }

        /// <summary>
        /// Reads frame paced by real elapsed time * speedMultiplier (e.g. 0.5x, 1.0x, 1.5x, 2.0x).
        /// </summary>
        public Bitmap ReadFramePaced(float speedMultiplier)
        {
            if (!IsLoaded) return null;
            if (_frameBmp == null)
            {
                _clock.Restart();
                _frameAccum = 0;
                return ReadNextFrame();
            }

            double dt = _clock.Elapsed.TotalSeconds;
            _clock.Restart();
            if (dt > 0.35) dt = 0.35; // clamp pauses

            float spd = speedMultiplier < 0.25f ? 0.25f : (speedMultiplier > 4.0f ? 4.0f : speedMultiplier);
            _frameAccum += dt * _nativeFps * spd;

            if (_frameAccum < 1.0)
                return _frameBmp;

            int steps = (int)_frameAccum;
            _frameAccum -= steps;
            if (steps > 4) steps = 4; // cap decode burst per tick

            IntPtr lastSample = IntPtr.Zero;
            for (int step = 0; step < steps; step++)
            {
                IntPtr pSample = ReadRawSample();
                if (pSample != IntPtr.Zero)
                {
                    if (lastSample != IntPtr.Zero) Marshal.Release(lastSample);
                    lastSample = pSample;
                }
            }

            if (lastSample != IntPtr.Zero)
            {
                try { DecodeSample(lastSample); }
                finally { Marshal.Release(lastSample); }
            }
            return _frameBmp;
        }

        public Bitmap ReadNextFrame()
        {
            if (!IsLoaded) return null;
            IntPtr pSample = ReadRawSample();
            if (pSample != IntPtr.Zero)
            {
                try { DecodeSample(pSample); }
                finally { Marshal.Release(pSample); }
            }
            return _frameBmp;
        }

        private IntPtr ReadRawSample()
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                uint act, flags;
                long ts;
                IntPtr pSample = IntPtr.Zero;
                int hr = _reader.ReadSample(MF_SOURCE_READER_FIRST_VIDEO_STREAM, 0, out act, out flags, out ts, out pSample);
                if (hr < 0 || (flags & MF_SOURCE_READERF_ERROR) != 0)
                {
                    if (pSample != IntPtr.Zero) Marshal.Release(pSample);
                    return IntPtr.Zero;
                }

                if ((flags & (MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED | MF_SOURCE_READERF_NATIVEMEDIATYPECHANGED)) != 0)
                    RefreshMediaTypeInfo();

                if ((flags & MF_SOURCE_READERF_ENDOFSTREAM) != 0)
                {
                    if (pSample != IntPtr.Zero) Marshal.Release(pSample);
                    Guid empty = Guid.Empty;
                    var pv = new PROPVARIANT { vt = 20, hVal = 0 };
                    _reader.SetCurrentPosition(ref empty, ref pv);
                    continue;
                }

                if (pSample != IntPtr.Zero) return pSample;
            }
            return IntPtr.Zero;
        }

        private void DecodeSample(IntPtr pSample)
        {
            IntPtr vtbl = Marshal.ReadIntPtr(pSample);
            if (_cachedConvertDel == null || _cachedVtbl != vtbl)
            {
                _cachedVtbl = vtbl;
                IntPtr fn = Marshal.ReadIntPtr(vtbl, 41 * IntPtr.Size);
                _cachedConvertDel = (ConvertToContiguousBufferDel)Marshal.GetDelegateForFunctionPointer(fn, typeof(ConvertToContiguousBufferDel));
            }

            IMFMediaBuffer buf;
            if (_cachedConvertDel(pSample, out buf) < 0 || buf == null) return;

            try
            {
                IntPtr pData;
                uint maxLen, curLen;
                if (buf.Lock(out pData, out maxLen, out curLen) < 0 || curLen == 0) return;

                try
                {
                    if (_rawBuf == null || _rawBuf.Length < curLen)
                        _rawBuf = new byte[curLen];
                    Marshal.Copy(pData, _rawBuf, 0, (int)curLen);
                }
                finally
                {
                    buf.Unlock();
                }

                EnsureFrameBitmap();

                if (_isNv12)
                    ConvertNv12ToBitmap((int)curLen);
                else
                    ConvertRgb32ToBitmap((int)curLen);
            }
            finally
            {
                Marshal.ReleaseComObject(buf);
            }
        }

        private void EnsureFrameBitmap()
        {
            int targetW = _cropW;
            int targetH = _cropH;
            int minSide = Math.Min(_cropW, _cropH);
            if (minSide > MaxShortSide)
            {
                double scale = (double)MaxShortSide / minSide;
                targetW = Math.Max(2, (int)Math.Round(_cropW * scale));
                targetH = Math.Max(2, (int)Math.Round(_cropH * scale));
            }

            if (_frameBmp != null && _frameBmp.Width == targetW && _frameBmp.Height == targetH &&
                _outW == targetW && _outH == targetH && _mapX != null && _mapY != null)
                return;

            if (_frameBmp != null) _frameBmp.Dispose();
            _outW = targetW;
            _outH = targetH;
            _frameBmp = new Bitmap(_outW, _outH, PixelFormat.Format24bppRgb);

            _mapX = new int[_outW];
            _mapY = new int[_outH];
            for (int x = 0; x < _outW; x++)
            {
                int sx = (int)((long)x * _cropW / _outW);
                if (sx >= _cropW) sx = _cropW - 1;
                _mapX[x] = sx;
            }
            for (int y = 0; y < _outH; y++)
            {
                int sy = (int)((long)y * _cropH / _outH);
                if (sy >= _cropH) sy = _cropH - 1;
                _mapY[y] = sy;
            }
        }

        private void ConvertNv12ToBitmap(int dataLen)
        {
            int srcH = _cropH;
            int w = _outW;
            int h = _outH;
            int pitch = _stride;
            int planeH = _height;

            int alignedW = (_width + 15) & ~15;
            int alignedH = (_height + 15) & ~15;
            if (dataLen == alignedW * alignedH * 3 / 2)
            {
                pitch = alignedW;
                planeH = alignedH;
            }
            else if (pitch > 0 && dataLen >= pitch * srcH * 3 / 2)
            {
                int inferredH = (dataLen * 2) / (pitch * 3);
                if (inferredH >= srcH && inferredH <= srcH + 32)
                    planeH = inferredH;
            }

            if (pitch < _cropW || srcH <= 0 || _cropW <= 0) return;
            int uvStart = pitch * planeH;
            int maxUvRow = (srcH - 1) >> 1;
            int maxUvCol = ((_cropW - 1) & ~1) + 2;
            if (uvStart + maxUvRow * pitch + maxUvCol > dataLen) return;

            BitmapData bd = _frameBmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                int dstStride = bd.Stride;
                int dstBytes = dstStride * h;
                if (_rgbBuf == null || _rgbBuf.Length < dstBytes)
                    _rgbBuf = new byte[dstBytes];

                byte[] src = _rawBuf;
                byte[] dst = _rgbBuf;
                int[] mx = _mapX;
                int[] my = _mapY;

                for (int y = 0; y < h; y++)
                {
                    int sy = my[y];
                    int yRow = sy * pitch;
                    int uvRow = uvStart + (sy >> 1) * pitch;
                    int dstRow = y * dstStride;

                    for (int x = 0; x < w; x++)
                    {
                        int sx = mx[x];
                        int Y = src[yRow + sx] - 16;
                        if (Y < 0) Y = 0;
                        int uvIdx = uvRow + (sx & ~1);
                        int U = src[uvIdx] - 128;
                        int V = src[uvIdx + 1] - 128;

                        int c = 298 * Y;
                        int r = (c + 409 * V + 128) >> 8;
                        int g = (c - 100 * U - 208 * V + 128) >> 8;
                        int b = (c + 516 * U + 128) >> 8;

                        int d = dstRow + x * 3;
                        dst[d] = (byte)(b < 0 ? 0 : (b > 255 ? 255 : b));
                        dst[d + 1] = (byte)(g < 0 ? 0 : (g > 255 ? 255 : g));
                        dst[d + 2] = (byte)(r < 0 ? 0 : (r > 255 ? 255 : r));
                    }
                }

                Marshal.Copy(dst, 0, bd.Scan0, dstBytes);
            }
            finally
            {
                _frameBmp.UnlockBits(bd);
            }
        }

        private void ConvertRgb32ToBitmap(int dataLen)
        {
            int srcW = _cropW, srcH = _cropH;
            int w = _outW, h = _outH;
            int srcStride = _stride >= srcW * 4 ? _stride : srcW * 4;
            if (srcStride * srcH > dataLen) return;

            BitmapData bd = _frameBmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                int dstStride = bd.Stride;
                int dstBytes = dstStride * h;
                if (_rgbBuf == null || _rgbBuf.Length < dstBytes)
                    _rgbBuf = new byte[dstBytes];

                byte[] src = _rawBuf;
                byte[] dst = _rgbBuf;
                int[] mx = _mapX;
                int[] my = _mapY;

                for (int y = 0; y < h; y++)
                {
                    int sRow = my[y] * srcStride;
                    int dRow = y * dstStride;
                    for (int x = 0; x < w; x++)
                    {
                        int s = sRow + mx[x] * 4;
                        int d = dRow + x * 3;
                        dst[d] = src[s];
                        dst[d + 1] = src[s + 1];
                        dst[d + 2] = src[s + 2];
                    }
                }
                Marshal.Copy(dst, 0, bd.Scan0, dstBytes);
            }
            finally
            {
                _frameBmp.UnlockBits(bd);
            }
        }

        public void Close()
        {
            if (_reader != null)
            {
                try { Marshal.ReleaseComObject(_reader); } catch { }
                _reader = null;
            }
            if (_frameBmp != null)
            {
                _frameBmp.Dispose();
                _frameBmp = null;
            }
            _rawBuf = null;
            _rgbBuf = null;
            _mapX = null;
            _mapY = null;
            _cachedVtbl = IntPtr.Zero;
            _cachedConvertDel = null;
            _width = _height = _cropW = _cropH = _outW = _outH = _stride = 0;
            _frameAccum = 0;
            _clock.Reset();
        }

        public void Dispose()
        {
            Close();
            if (_mfStarted)
            {
                try { MFShutdown(); } catch { }
                _mfStarted = false;
            }
        }
    }
}
