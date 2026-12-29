using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace PersonalHub.Modules.Recorder {
    /// <summary>
    /// 基于 Windows 原生 Media Foundation (mfplat.dll / mfreadwrite.dll) 的纯 H.264 MP4 编码器。
    /// 零第三方依赖，仅支持在独立 MTA 后台线程上按顺序写入帧并 Finalize。
    /// </summary>
    internal sealed class MfMp4Writer : IDisposable {
        #region COM Interop (Exact Media Foundation VTable Layout)

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3")]
        private interface IMFAttributes {
            void GetItem();
            void GetItemType();
            void CompareItem();
            void Compare();
            void GetUINT32();
            void GetUINT64();
            void GetDouble();
            void GetGUID();
            void GetStringLength();
            void GetString();
            void GetAllocatedString();
            void GetBlobSize();
            void GetBlob();
            void GetAllocatedBlob();
            void GetUnknown();
            void SetItem();
            void DeleteItem();
            void DeleteAllItems();
            [PreserveSig] int SetUINT32([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, uint unValue);
            [PreserveSig] int SetUINT64([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, ulong unValue);
            void SetDouble();
            [PreserveSig] int SetGUID([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, [In, MarshalAs(UnmanagedType.LPStruct)] Guid guidValue);
            void SetString();
            void SetBlob();
            void SetUnknown();
            void LockStore();
            void UnlockStore();
            void GetCount();
            void GetItemByIndex();
            void CopyAllItems();
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555")]
        private interface IMFMediaType : IMFAttributes {
            new void GetItem();
            new void GetItemType();
            new void CompareItem();
            new void Compare();
            new void GetUINT32();
            new void GetUINT64();
            new void GetDouble();
            new void GetGUID();
            new void GetStringLength();
            new void GetString();
            new void GetAllocatedString();
            new void GetBlobSize();
            new void GetBlob();
            new void GetAllocatedBlob();
            new void GetUnknown();
            new void SetItem();
            new void DeleteItem();
            new void DeleteAllItems();
            [PreserveSig] new int SetUINT32([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, uint unValue);
            [PreserveSig] new int SetUINT64([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, ulong unValue);
            new void SetDouble();
            [PreserveSig] new int SetGUID([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, [In, MarshalAs(UnmanagedType.LPStruct)] Guid guidValue);
            new void SetString();
            new void SetBlob();
            new void SetUnknown();
            new void LockStore();
            new void UnlockStore();
            new void GetCount();
            new void GetItemByIndex();
            new void CopyAllItems();
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("045FA593-8799-42b8-BC8D-8968C6453507")]
        private interface IMFMediaBuffer {
            [PreserveSig] int Lock(out IntPtr ppbBuffer, out uint pcbMaxLength, out uint pcbCurrentLength);
            [PreserveSig] int Unlock();
            [PreserveSig] int GetCurrentLength(out uint pcbCurrentLength);
            [PreserveSig] int SetCurrentLength(uint cbCurrentLength);
            [PreserveSig] int GetMaxLength(out uint pcbMaxLength);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4")]
        private interface IMFSample : IMFAttributes {
            new void GetItem();
            new void GetItemType();
            new void CompareItem();
            new void Compare();
            new void GetUINT32();
            new void GetUINT64();
            new void GetDouble();
            new void GetGUID();
            new void GetStringLength();
            new void GetString();
            new void GetAllocatedString();
            new void GetBlobSize();
            new void GetBlob();
            new void GetAllocatedBlob();
            new void GetUnknown();
            new void SetItem();
            new void DeleteItem();
            new void DeleteAllItems();
            [PreserveSig] new int SetUINT32([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, uint unValue);
            [PreserveSig] new int SetUINT64([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, ulong unValue);
            new void SetDouble();
            [PreserveSig] new int SetGUID([In, MarshalAs(UnmanagedType.LPStruct)] Guid guidKey, [In, MarshalAs(UnmanagedType.LPStruct)] Guid guidValue);
            new void SetString();
            new void SetBlob();
            new void SetUnknown();
            new void LockStore();
            new void UnlockStore();
            new void GetCount();
            new void GetItemByIndex();
            new void CopyAllItems();
            void GetSampleFlags();
            void SetSampleFlags();
            void GetSampleTime();
            [PreserveSig] int SetSampleTime(long hnsSampleTime);
            void GetSampleDuration();
            [PreserveSig] int SetSampleDuration(long hnsSampleDuration);
            void GetBufferCount();
            void GetBufferByIndex();
            void ConvertToContiguousBuffer();
            [PreserveSig] int AddBuffer(IMFMediaBuffer pBuffer);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d")]
        private interface IMFSinkWriter {
            [PreserveSig] int AddStream(IMFMediaType pTargetMediaType, out uint pdwStreamIndex);
            [PreserveSig] int SetInputMediaType(uint dwStreamIndex, IMFMediaType pInputMediaType, IMFAttributes pEncodingParameters);
            [PreserveSig] int BeginWriting();
            [PreserveSig] int WriteSample(uint dwStreamIndex, IMFSample pSample);
            [PreserveSig] int SendStreamTick(uint dwStreamIndex, long llTimestamp);
            void PlaceMarker();
            void NotifyEndOfSegment();
            [PreserveSig] int Flush(uint dwStreamIndex);
            [PreserveSig] int FinalizeWriter();
        }

        private const uint MF_VERSION = 0x00020070;
        private const uint MFVideoInterlace_Progressive = 2;

        private static readonly Guid MFMediaType_Video = new Guid("73646976-0000-0010-8000-00AA00389B71");
        private static readonly Guid MFVideoFormat_H264 = new Guid("34363248-0000-0010-8000-00AA00389B71");
        private static readonly Guid MFVideoFormat_RGB32 = new Guid("00000016-0000-0010-8000-00AA00389B71");
        private static readonly Guid MF_MT_MAJOR_TYPE = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        private static readonly Guid MF_MT_SUBTYPE = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        private static readonly Guid MF_MT_AVG_BITRATE = new Guid("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
        private static readonly Guid MF_MT_INTERLACE_MODE = new Guid("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
        private static readonly Guid MF_MT_FRAME_SIZE = new Guid("1652c33d-d6b2-4012-b834-72030849a37d");
        private static readonly Guid MF_MT_FRAME_RATE = new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
        private static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new Guid("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
        private static readonly Guid MF_MT_DEFAULT_STRIDE = new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        private static readonly Guid MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS = new Guid("a634a91c-822b-41b9-a494-4de4643612b0");
        private static readonly Guid MF_SINK_WRITER_DISABLE_THROTTLING = new Guid("08b845d8-2b74-4afe-9d53-be16d2d5ae4f");

        [DllImport("mfplat.dll", ExactSpelling = true)]
        private static extern int MFStartup(uint version, uint dwFlags);

        [DllImport("mfplat.dll", ExactSpelling = true)]
        private static extern int MFShutdown();

        [DllImport("mfplat.dll", ExactSpelling = true)]
        private static extern int MFCreateAttributes(out IMFAttributes ppMFAttributes, uint cInitialSize);

        [DllImport("mfplat.dll", ExactSpelling = true)]
        private static extern int MFCreateMediaType(out IMFMediaType ppMFType);

        [DllImport("mfplat.dll", ExactSpelling = true)]
        private static extern int MFCreateMemoryBuffer(uint cbMaxLength, out IMFMediaBuffer ppBuffer);

        [DllImport("mfplat.dll", ExactSpelling = true)]
        private static extern int MFCreateSample(out IMFSample ppIMFSample);

        [DllImport("mfreadwrite.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int MFCreateSinkWriterFromURL(
            string pwszOutputURL,
            IntPtr pByteStream,
            IMFAttributes pAttributes,
            out IMFSinkWriter ppSinkWriter
        );

        #endregion

        private readonly int _width;
        private readonly int _height;
        private readonly int _fps;
        private readonly uint _frameByteLength;
        private readonly byte[] _frameBuffer;

        private bool _mfStarted;
        private IMFSinkWriter _writer;
        private uint _streamIndex;
        private long _lastSampleTimeHns = -1;
        private int _framesWritten;
        private bool _finalized;
        private bool _disposed;

        public int Width { get { return _width; } }
        public int Height { get { return _height; } }
        public int Fps { get { return _fps; } }
        public int FramesWritten { get { return _framesWritten; } }

        public MfMp4Writer(string outputPath, int width, int height, int fps) {
            if (width < 16 || height < 16 || (width & 1) != 0 || (height & 1) != 0) {
                throw new ArgumentException("H.264 录屏宽高必须为不小于 16 的偶数。");
            }
            _width = width;
            _height = height;
            _fps = Math.Max(10, Math.Min(60, fps));
            _frameByteLength = (uint)(_width * _height * 4);
            _frameBuffer = new byte[_frameByteLength];

            CheckHr("MFStartup", MFStartup(MF_VERSION, 0));
            _mfStarted = true;

            try {
                // 优先尝试启用硬件加速 MFT，失败则自动回退到 Windows 内置软件 H.264 编码器
                try {
                    InitializeSinkWriter(outputPath, true);
                } catch {
                    ReleaseWriter();
                    InitializeSinkWriter(outputPath, false);
                }
            } catch {
                Dispose();
                throw;
            }
        }

        private void InitializeSinkWriter(string outputPath, bool enableHardware) {
            IMFAttributes attrs = null;
            IMFMediaType outType = null;
            IMFMediaType inType = null;
            try {
                CheckHr("MFCreateAttributes", MFCreateAttributes(out attrs, 2));
                attrs.SetUINT32(MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, enableHardware ? 1u : 0u);
                attrs.SetUINT32(MF_SINK_WRITER_DISABLE_THROTTLING, 1u);

                CheckHr("MFCreateSinkWriterFromURL", MFCreateSinkWriterFromURL(outputPath, IntPtr.Zero, attrs, out _writer));

                // 自适应高清码率（确保桌面代码和中文小字边缘清晰）
                double pixels = (double)_width * _height;
                uint bitrate = (uint)Math.Max(1500000L, Math.Min(16000000L, (long)(pixels * _fps * 0.14)));

                CheckHr("MFCreateMediaType(out)", MFCreateMediaType(out outType));
                CheckHr("Set out major", outType.SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video));
                CheckHr("Set out subtype", outType.SetGUID(MF_MT_SUBTYPE, MFVideoFormat_H264));
                CheckHr("Set out bitrate", outType.SetUINT32(MF_MT_AVG_BITRATE, bitrate));
                CheckHr("Set out interlace", outType.SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive));
                CheckHr("Set out size", outType.SetUINT64(MF_MT_FRAME_SIZE, Pack2((uint)_width, (uint)_height)));
                CheckHr("Set out fps", outType.SetUINT64(MF_MT_FRAME_RATE, Pack2((uint)_fps, 1u)));
                CheckHr("Set out par", outType.SetUINT64(MF_MT_PIXEL_ASPECT_RATIO, Pack2(1u, 1u)));

                CheckHr("AddStream", _writer.AddStream(outType, out _streamIndex));

                CheckHr("MFCreateMediaType(in)", MFCreateMediaType(out inType));
                CheckHr("Set in major", inType.SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video));
                CheckHr("Set in subtype", inType.SetGUID(MF_MT_SUBTYPE, MFVideoFormat_RGB32));
                CheckHr("Set in interlace", inType.SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive));
                CheckHr("Set in size", inType.SetUINT64(MF_MT_FRAME_SIZE, Pack2((uint)_width, (uint)_height)));
                CheckHr("Set in fps", inType.SetUINT64(MF_MT_FRAME_RATE, Pack2((uint)_fps, 1u)));
                CheckHr("Set in par", inType.SetUINT64(MF_MT_PIXEL_ASPECT_RATIO, Pack2(1u, 1u)));
                // 明确声明自顶向下步幅 (+width * 4)，直接匹配 GDI+ Bitmap.LockBits 行序
                CheckHr("Set in stride", inType.SetUINT32(MF_MT_DEFAULT_STRIDE, (uint)(_width * 4)));

                CheckHr("SetInputMediaType", _writer.SetInputMediaType(_streamIndex, inType, null));
                CheckHr("BeginWriting", _writer.BeginWriting());
            } finally {
                SafeReleaseCom(inType);
                SafeReleaseCom(outType);
                SafeReleaseCom(attrs);
            }
        }

        public void WriteFrame(Bitmap frame, long sampleTimeHns, long durationHns) {
            if (_disposed || _finalized || _writer == null) return;
            if (frame.Width != _width || frame.Height != _height) {
                throw new ArgumentException("输入帧尺寸与编码器初始化尺寸不一致。");
            }

            if (sampleTimeHns <= _lastSampleTimeHns) {
                sampleTimeHns = _lastSampleTimeHns + 10000L; // 至少推进 1ms，保证单调递增
            }
            if (durationHns <= 0) {
                durationHns = 10000000L / _fps;
            }

            int strideBytes = _width * 4;
            var rect = new Rectangle(0, 0, _width, _height);
            BitmapData data = frame.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try {
                if (data.Stride == strideBytes) {
                    Marshal.Copy(data.Scan0, _frameBuffer, 0, (int)_frameByteLength);
                } else {
                    for (int y = 0; y < _height; y++) {
                        IntPtr srcRow = IntPtr.Add(data.Scan0, y * data.Stride);
                        Marshal.Copy(srcRow, _frameBuffer, y * strideBytes, strideBytes);
                    }
                }
            } finally {
                frame.UnlockBits(data);
            }

            IMFMediaBuffer buf = null;
            IMFSample sample = null;
            try {
                CheckHr("MFCreateMemoryBuffer", MFCreateMemoryBuffer(_frameByteLength, out buf));
                IntPtr dstPtr;
                uint maxLen, curLen;
                CheckHr("Buffer.Lock", buf.Lock(out dstPtr, out maxLen, out curLen));
                try {
                    Marshal.Copy(_frameBuffer, 0, dstPtr, (int)_frameByteLength);
                } finally {
                    buf.Unlock();
                }
                CheckHr("Buffer.SetCurrentLength", buf.SetCurrentLength(_frameByteLength));

                CheckHr("MFCreateSample", MFCreateSample(out sample));
                CheckHr("Sample.AddBuffer", sample.AddBuffer(buf));
                CheckHr("Sample.SetSampleTime", sample.SetSampleTime(sampleTimeHns));
                CheckHr("Sample.SetSampleDuration", sample.SetSampleDuration(durationHns));

                CheckHr("WriteSample", _writer.WriteSample(_streamIndex, sample));
                _lastSampleTimeHns = sampleTimeHns;
                _framesWritten++;
            } finally {
                SafeReleaseCom(sample);
                SafeReleaseCom(buf);
            }
        }

        public void Finish() {
            if (_disposed || _finalized) return;
            _finalized = true;
            if (_writer != null && _framesWritten > 0) {
                CheckHr("FinalizeWriter", _writer.FinalizeWriter());
            }
            ReleaseWriter();
        }

        private void ReleaseWriter() {
            if (_writer != null) {
                SafeReleaseCom(_writer);
                _writer = null;
            }
        }

        private static void CheckHr(string step, int hr) {
            if (hr < 0) {
                throw new COMException(string.Format("Media Foundation {0} 失败 (0x{1:X8})", step, hr), hr);
            }
        }

        private static ulong Pack2(uint hi, uint lo) {
            return ((ulong)hi << 32) | lo;
        }

        private static void SafeReleaseCom(object obj) {
            if (obj != null) {
                try { Marshal.ReleaseComObject(obj); } catch { }
            }
        }

        public void Dispose() {
            if (_disposed) return;
            _disposed = true;
            try {
                ReleaseWriter();
            } finally {
                if (_mfStarted) {
                    _mfStarted = false;
                    try { MFShutdown(); } catch { }
                }
            }
        }
    }
}
