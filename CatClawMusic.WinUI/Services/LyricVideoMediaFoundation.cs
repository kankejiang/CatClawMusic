using System.Diagnostics;
using System.Runtime.InteropServices;
using CatClawMusic.Core.VideoExport;

namespace CatClawMusic.WinUI.Services;

// ══════════════════ Media Foundation 常量与 GUID ══════════════════
// 全部取自 Windows SDK 10.0.26100 头文件：mfapi.h / mfidl.h / mfobjects.h / mfreadwrite.h。

internal static class MfGuids
{
    internal static readonly Guid MediaTypeVideo = new("73646976-0000-0010-8000-00AA00389B71");
    internal static readonly Guid MediaTypeAudio = new("73647561-0000-0010-8000-00AA00389B71");
    internal static readonly Guid VideoH264 = new("34363248-0000-0010-8000-00AA00389B71");
    internal static readonly Guid VideoRgb32 = new("00000016-0000-0010-8000-00AA00389B71");
    internal static readonly Guid AudioPcm = new("00000001-0000-0010-8000-00AA00389B71");
    internal static readonly Guid AudioFloat = new("00000003-0000-0010-8000-00AA00389B71");
    internal static readonly Guid AudioAac = new("00001610-0000-0010-8000-00AA00389B71");
    internal static readonly Guid ContainerMpeg4 = new("dc6cd05d-b9d0-40ef-bd35-fa622c1ab28a");
    internal static readonly Guid TranscodeContainerType = new("150ff23f-4abc-478b-ac4f-e1916fba1cca");

    internal static readonly Guid MtMajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    internal static readonly Guid MtSubtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    internal static readonly Guid MtAvgBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    internal static readonly Guid MtInterlaceMode = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    internal static readonly Guid MtFrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    internal static readonly Guid MtFrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    internal static readonly Guid MtPixelAspectRatio = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    internal static readonly Guid MtDefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    internal static readonly Guid MtMpeg2Profile = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    internal static readonly Guid MtAudioNumChannels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    internal static readonly Guid MtAudioSamplesPerSecond = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    internal static readonly Guid MtAudioBitsPerSample = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    internal static readonly Guid MtAudioBlockAlignment = new("322de230-9eeb-43bd-ab7a-ff412251541d");
    internal static readonly Guid MtAudioAvgBytesPerSecond = new("1aab75c8-cfef-451c-ab95-ac034b8e1731");
    internal static readonly Guid MtAacAudioProfileLevelIndication = new("7632f0e6-9538-4d61-acda-ea29c8c14456");

    internal const int MfVersion = 0x00020070;   // MF_VERSION (MF_SDK_VERSION 2, MF_API_VERSION 0x70)
    internal const int VideoInterlaceProgressive = 2;
    internal const int H264ProfileMain = 77;     // eAVEncH264VProfile_Main
    internal const int AacProfileLc = 0x29;      // AAC-LC profile level indication
    internal const int SourceReaderAllStreams = unchecked((int)0xFFFFFFFE);
    internal const int SourceReaderFirstAudioStream = unchecked((int)0xFFFFFFFD);
    internal const int SourceReaderEndOfStream = 0x2;
}

internal static class MfInterop
{
    private const string MfPlat = "mfplat.dll";
    private const string MfReadWrite = "mfreadwrite.dll";

    [DllImport(MfPlat, ExactSpelling = true)]
    internal static extern int MFStartup(int version, int dwFlags);

    [DllImport(MfPlat, ExactSpelling = true)]
    internal static extern int MFShutdown();

    [DllImport(MfPlat, ExactSpelling = true)]
    internal static extern int MFCreateAttributes(out IMFAttributes attributes, int initialSize);

    [DllImport(MfPlat, ExactSpelling = true)]
    internal static extern int MFCreateMediaType(out IMFMediaType mediaType);

    [DllImport(MfPlat, ExactSpelling = true)]
    internal static extern int MFCreateSample(out IMFSample sample);

    [DllImport(MfPlat, ExactSpelling = true)]
    internal static extern int MFCreateMemoryBuffer(int maxLength, out IMFMediaBuffer buffer);

    [DllImport(MfReadWrite, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int MFCreateSinkWriterFromURL(
        string? outputUrl, IntPtr byteStream, IMFAttributes? attributes, out IMFSinkWriter sinkWriter);

    [DllImport(MfReadWrite, ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int MFCreateSourceReaderFromURL(
        string url, IMFAttributes? attributes, out IMFSourceReader sourceReader);

    internal static void ThrowIfFailed(int hr, string operation)
    {
        if (hr < 0) throw new MediaFoundationException(hr, operation);
    }
}

/// <summary>COM 方法要 ref Guid，静态只读字段不能直接传 ref，统一走这里。</summary>
internal static class MfType
{
    internal static void SetGuid(IMFAttributes attributes, Guid key, Guid value, string operation)
    {
        Guid k = key;
        Guid v = value;
        MfInterop.ThrowIfFailed(attributes.SetGUID(ref k, ref v), operation);
    }

    internal static void SetUInt32(IMFAttributes attributes, Guid key, int value, string operation)
    {
        Guid k = key;
        MfInterop.ThrowIfFailed(attributes.SetUINT32(ref k, value), operation);
    }

    internal static void SetUInt64(IMFAttributes attributes, Guid key, long value, string operation)
    {
        Guid k = key;
        MfInterop.ThrowIfFailed(attributes.SetUINT64(ref k, value), operation);
    }

    internal static Guid GetGuid(IMFAttributes attributes, Guid key, string operation)
    {
        Guid k = key;
        MfInterop.ThrowIfFailed(attributes.GetGUID(ref k, out Guid value), operation);
        return value;
    }

    internal static int GetUInt32(IMFAttributes attributes, Guid key, string operation)
    {
        Guid k = key;
        MfInterop.ThrowIfFailed(attributes.GetUINT32(ref k, out int value), operation);
        return value;
    }

    internal static void Release(object? comObject)
    {
        if (comObject is null) return;
        try
        {
            if (Marshal.IsComObject(comObject)) Marshal.ReleaseComObject(comObject);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"LyricVideoExport COM release failed: {ex.Message}");
        }
    }
}

/// <summary>MF 调用失败（HRESULT 转可读信息；只在服务内部用，不抛到 UI）。</summary>
internal sealed class MediaFoundationException : Exception
{
    public MediaFoundationException(int hr, string operation)
        : base($"{operation} 失败（HRESULT 0x{hr:X8}）")
    {
        HResult = hr;
    }
}

[ComImport]
[Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFAttributes
{
    [PreserveSig] int GetItem(ref Guid key, IntPtr value);
    [PreserveSig] int GetItemType(ref Guid key, out int type);
    [PreserveSig] int CompareItem(ref Guid key, IntPtr value, out int result);
    [PreserveSig] int Compare(IMFAttributes theirs, int matchType, out int result);
    [PreserveSig] int GetUINT32(ref Guid key, out int value);
    [PreserveSig] int GetUINT64(ref Guid key, out long value);
    [PreserveSig] int GetDouble(ref Guid key, out double value);
    [PreserveSig] int GetGUID(ref Guid key, out Guid value);
    [PreserveSig] int GetStringLength(ref Guid key, out int length);
    [PreserveSig] int GetString(ref Guid key, IntPtr value, int size, IntPtr length);
    [PreserveSig] int GetAllocatedString(ref Guid key, out IntPtr value, out int length);
    [PreserveSig] int GetBlobSize(ref Guid key, out int size);
    [PreserveSig] int GetBlob(ref Guid key, IntPtr buffer, int bufferSize, IntPtr blobSize);
    [PreserveSig] int GetAllocatedBlob(ref Guid key, out IntPtr buffer, out int size);
    [PreserveSig] int GetUnknown(ref Guid key, ref Guid iid, out IntPtr value);
    [PreserveSig] int SetItem(ref Guid key, IntPtr value);
    [PreserveSig] int DeleteItem(ref Guid key);
    [PreserveSig] int DeleteAllItems();
    [PreserveSig] int SetUINT32(ref Guid key, int value);
    [PreserveSig] int SetUINT64(ref Guid key, long value);
    [PreserveSig] int SetDouble(ref Guid key, double value);
    [PreserveSig] int SetGUID(ref Guid key, ref Guid value);
    [PreserveSig] int SetString(ref Guid key, [MarshalAs(UnmanagedType.LPWStr)] string value);
    [PreserveSig] int SetBlob(ref Guid key, IntPtr buffer, int size);
    [PreserveSig] int SetUnknown(ref Guid key, [MarshalAs(UnmanagedType.IUnknown)] object value);
    [PreserveSig] int LockStore();
    [PreserveSig] int UnlockStore();
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetItemByIndex(int index, out Guid key, IntPtr value);
    [PreserveSig] int CopyAllItems(IMFAttributes destination);
}

[ComImport]
[Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFMediaType : IMFAttributes
{
    [PreserveSig] int GetMajorType(out Guid majorType);
    [PreserveSig] int IsCompressedFormat(out int compressed);
    [PreserveSig] int IsEqual(IMFMediaType theirs, out int result);
    [PreserveSig] int GetRepresentation(ref Guid representation, out IntPtr value);
    [PreserveSig] int FreeRepresentation(ref Guid representation, IntPtr value);
}

[ComImport]
[Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFSample : IMFAttributes
{
    [PreserveSig] int GetSampleFlags(out int flags);
    [PreserveSig] int SetSampleFlags(int flags);
    [PreserveSig] int GetSampleTime(out long time);
    [PreserveSig] int SetSampleTime(long time);
    [PreserveSig] int GetSampleDuration(out long duration);
    [PreserveSig] int SetSampleDuration(long duration);
    [PreserveSig] int GetBufferCount(out int count);
    [PreserveSig] int GetBufferByIndex(int index, out IMFMediaBuffer buffer);
    [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer buffer);
    [PreserveSig] int AddBuffer(IMFMediaBuffer buffer);
    [PreserveSig] int RemoveBufferByIndex(int index);
    [PreserveSig] int RemoveAllBuffers();
    [PreserveSig] int GetTotalLength(out int length);
    [PreserveSig] int CopyToBuffer(IMFMediaBuffer buffer);
}

[ComImport]
[Guid("045FA593-8799-42B8-BC8D-8968C6453507")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFMediaBuffer
{
    [PreserveSig] int Lock(out IntPtr buffer, out int maxLength, out int currentLength);
    [PreserveSig] int Unlock();
    [PreserveSig] int GetCurrentLength(out int length);
    [PreserveSig] int SetCurrentLength(int length);
    [PreserveSig] int GetMaxLength(out int maxLength);
}

[ComImport]
[Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFSinkWriter
{
    [PreserveSig] int AddStream(IMFMediaType targetMediaType, out int streamIndex);
    [PreserveSig] int SetInputMediaType(int streamIndex, IMFMediaType inputMediaType, IMFAttributes? encodingParameters);
    [PreserveSig] int BeginWriting();
    [PreserveSig] int WriteSample(int streamIndex, IMFSample sample);
    [PreserveSig] int SendStreamTick(int streamIndex, long timestamp);
    [PreserveSig] int PlaceMarker(int streamIndex, IntPtr context);
    [PreserveSig] int NotifyEndOfSegment(int streamIndex);
    [PreserveSig] int Flush(int streamIndex);
    [PreserveSig] int Finalize();
    [PreserveSig] int GetServiceForStream(int streamIndex, ref Guid service, ref Guid iid, out IntPtr value);
    [PreserveSig] int GetStatistics(int streamIndex, IntPtr stats);
}

[ComImport]
[Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMFSourceReader
{
    [PreserveSig] int GetStreamSelection(int streamIndex, out int selected);
    [PreserveSig] int SetStreamSelection(int streamIndex, int selected);
    [PreserveSig] int GetNativeMediaType(int streamIndex, int mediaTypeIndex, out IMFMediaType mediaType);
    [PreserveSig] int GetCurrentMediaType(int streamIndex, out IMFMediaType mediaType);
    [PreserveSig] int SetCurrentMediaType(int streamIndex, IntPtr reserved, IMFMediaType mediaType);
    [PreserveSig] int SetCurrentPosition(IntPtr position);
    [PreserveSig] int ReadSample(int streamIndex, int controlFlags, out int actualStreamIndex,
        out int streamFlags, out IMFSample sample);
    [PreserveSig] int Flush(int streamIndex);
    [PreserveSig] int GetServiceForStream(int streamIndex, ref Guid service, ref Guid iid, out IntPtr value);
    [PreserveSig] int GetPresentationAttribute(int streamIndex, IntPtr attribute);
}

// ══════════════════ 音频解码：顺序 PCM → 44.1kHz/16bit/立体声 ══════════════════

/// <summary>
/// IMFSourceReader 解 PCM，按输出帧号映射到 44.1kHz（源为 44.1k 时直通，否则最近邻取样）。
/// 起点之前的帧顺序解码丢弃：不依赖 PROPVARIANT seek，简单且稳定。
/// </summary>
internal sealed class MfPcmSource : IDisposable
{
    private readonly IMFSourceReader _reader;
    private readonly int _sourceRate;
    private readonly int _channels;
    private readonly int _frameBytes;
    private readonly bool _isFloat;
    private readonly float[] _frame = new float[2];

    private byte[] _buffer = new byte[256 * 1024];
    private int _bufferOffset;
    private int _bufferLength;
    private bool _endOfStream;
    private long _decodedFrames = -1;

    public int SourceSampleRate => _sourceRate;

    private MfPcmSource(IMFSourceReader reader, int sourceRate, int channels, int bitsPerSample, bool isFloat)
    {
        _reader = reader;
        _sourceRate = sourceRate;
        _channels = channels;
        _isFloat = isFloat;
        _frameBytes = channels * bitsPerSample / 8;
    }

    /// <summary>打开并选音频流；失败返回 null（调用方走静音分支）。</summary>
    public static MfPcmSource? TryOpen(string path)
    {
        IMFSourceReader? reader = null;
        IMFMediaType? requested = null;
        IMFMediaType? current = null;
        try
        {
            MfInterop.ThrowIfFailed(
                MfInterop.MFCreateSourceReaderFromURL(path, null, out reader), "打开音频源");
            MfInterop.ThrowIfFailed(reader.SetStreamSelection(MfGuids.SourceReaderAllStreams, 0), "关闭默认流");
            MfInterop.ThrowIfFailed(reader.SetStreamSelection(MfGuids.SourceReaderFirstAudioStream, 1), "选择音频流");

            MfInterop.ThrowIfFailed(MfInterop.MFCreateMediaType(out requested), "创建 PCM 类型");
            SetPcmType(requested, LyricVideoRules.AudioSampleRateHz, LyricVideoRules.AudioChannels, 16);
            int hr = reader.SetCurrentMediaType(MfGuids.SourceReaderFirstAudioStream, IntPtr.Zero, requested);
            if (hr < 0)
            {
                // 退一步：只要求 PCM，采样率/声道由解码器决定，本类自行重采样。
                MfType.Release(requested);
                requested = null;
                MfInterop.ThrowIfFailed(MfInterop.MFCreateMediaType(out requested), "重建 PCM 类型");
                SetPcmType(requested, 0, 0, 0);
                MfInterop.ThrowIfFailed(
                    reader.SetCurrentMediaType(MfGuids.SourceReaderFirstAudioStream, IntPtr.Zero, requested),
                    "设置 PCM 输出类型");
            }

            MfInterop.ThrowIfFailed(reader.GetCurrentMediaType(MfGuids.SourceReaderFirstAudioStream, out current), "读 PCM 参数");
            int rate = MfType.GetUInt32(current, MfGuids.MtAudioSamplesPerSecond, "读采样率");
            int channels = MfType.GetUInt32(current, MfGuids.MtAudioNumChannels, "读声道数");
            int bits = MfType.GetUInt32(current, MfGuids.MtAudioBitsPerSample, "读位深");
            Guid subtype = MfType.GetGuid(current, MfGuids.MtSubtype, "读音频子类型");

            bool isFloat = subtype == MfGuids.AudioFloat;
            if (subtype != MfGuids.AudioPcm && !isFloat) return null;
            if (rate <= 0 || channels <= 0) return null;
            if (bits != 16 && bits != 32) return null;

            var source = new MfPcmSource(reader, rate, channels, bits, isFloat);
            reader = null;
            return source;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"LyricVideoExport audio open failed: {ex.Message}");
            return null;
        }
        finally
        {
            MfType.Release(current);
            MfType.Release(requested);
            MfType.Release(reader);
        }
    }

    private static void SetPcmType(IMFMediaType type, int sampleRate, int channels, int bits)
    {
        MfType.SetGuid(type, MfGuids.MtMajorType, MfGuids.MediaTypeAudio, "设置音频主类型");
        MfType.SetGuid(type, MfGuids.MtSubtype, MfGuids.AudioPcm, "设置音频子类型");
        if (sampleRate <= 0 || channels <= 0 || bits <= 0) return;

        MfType.SetUInt32(type, MfGuids.MtAudioSamplesPerSecond, sampleRate, "设置采样率");
        MfType.SetUInt32(type, MfGuids.MtAudioNumChannels, channels, "设置声道数");
        MfType.SetUInt32(type, MfGuids.MtAudioBitsPerSample, bits, "设置位深");
        MfType.SetUInt32(type, MfGuids.MtAudioBlockAlignment, channels * bits / 8, "设置块对齐");
        MfType.SetUInt32(type, MfGuids.MtAudioAvgBytesPerSecond, sampleRate * channels * bits / 8, "设置平均字节率");
    }

    /// <summary>
    /// 把源第 <paramref name="sourceStartFrame"/> 帧起的内容按 44.1kHz 写进 destination
    /// （destinationFrame 是输出帧偏移，交错立体声）；源提前结束则剩余保持静音。
    /// </summary>
    public int ReadFrames(short[] destination, int destinationFrame, int maxFrames, long sourceStartFrame,
        CancellationToken ct)
    {
        int written = 0;
        while (written < maxFrames)
        {
            if ((written & 0x3FF) == 0) ct.ThrowIfCancellationRequested();

            long needed = sourceStartFrame
                          + (long)(written * (double)_sourceRate / LyricVideoRules.AudioSampleRateHz);
            while (_decodedFrames < needed)
            {
                if (!DecodeNextFrame()) return written;
            }

            int index = (destinationFrame + written) * 2;
            destination[index] = ToPcm16(_frame[0]);
            destination[index + 1] = ToPcm16(_frame[1]);
            written++;
        }
        return written;
    }

    private bool DecodeNextFrame()
    {
        if (!EnsureFrameBytes()) return false;

        int offset = _bufferOffset;
        float left;
        float right;

        if (_isFloat)
        {
            left = BitConverter.ToSingle(_buffer, offset);
            right = _channels >= 2 ? BitConverter.ToSingle(_buffer, offset + 4) : left;
        }
        else
        {
            left = (short)(_buffer[offset] | (_buffer[offset + 1] << 8)) / 32768f;
            right = _channels >= 2
                ? (short)(_buffer[offset + 2] | (_buffer[offset + 3] << 8)) / 32768f
                : left;
        }

        _bufferOffset += _frameBytes;
        _decodedFrames++;
        _frame[0] = left;
        _frame[1] = right;
        return true;
    }

    private bool EnsureFrameBytes()
    {
        while (_bufferLength - _bufferOffset < _frameBytes)
        {
            if (_endOfStream) return false;
            if (!Refill()) return false;
        }
        return true;
    }

    private bool Refill()
    {
        if (_bufferOffset > 0 && _bufferLength > _bufferOffset)
        {
            Buffer.BlockCopy(_buffer, _bufferOffset, _buffer, 0, _bufferLength - _bufferOffset);
            _bufferLength -= _bufferOffset;
            _bufferOffset = 0;
        }
        else if (_bufferOffset >= _bufferLength)
        {
            _bufferOffset = 0;
            _bufferLength = 0;
        }

        IMFSample? sample = null;
        IMFMediaBuffer? mediaBuffer = null;
        try
        {
            int hr = _reader.ReadSample(MfGuids.SourceReaderFirstAudioStream, 0, out _, out int flags, out sample);
            if (hr < 0)
            {
                _endOfStream = true;
                return false;
            }
            if ((flags & MfGuids.SourceReaderEndOfStream) != 0)
            {
                _endOfStream = true;
                return false;
            }
            if (sample is null) return true;

            MfInterop.ThrowIfFailed(sample.ConvertToContiguousBuffer(out mediaBuffer), "取音频连续缓冲");
            MfInterop.ThrowIfFailed(mediaBuffer.Lock(out IntPtr pointer, out _, out int currentLength), "锁定音频缓冲");
            try
            {
                int remaining = currentLength;
                int copied = 0;
                while (remaining > 0)
                {
                    if (_bufferLength == _buffer.Length)
                    {
                        if (_buffer.Length >= 16 * 1024 * 1024) return false;
                        Array.Resize(ref _buffer, _buffer.Length * 2);
                    }
                    int chunk = Math.Min(remaining, _buffer.Length - _bufferLength);
                    Marshal.Copy(pointer + copied, _buffer, _bufferLength, chunk);
                    _bufferLength += chunk;
                    copied += chunk;
                    remaining -= chunk;
                }
            }
            finally
            {
                mediaBuffer.Unlock();
            }
            return true;
        }
        finally
        {
            MfType.Release(mediaBuffer);
            MfType.Release(sample);
        }
    }

    private static short ToPcm16(float value)
    {
        float clamped = Math.Clamp(value, -1f, 1f);
        return (short)Math.Round(clamped * 32767f);
    }

    public void Dispose() => MfType.Release(_reader);
}

// ══════════════════ SinkWriter：H.264 + AAC → MP4 ══════════════════

/// <summary>
/// SinkWriter 封装：视频 RGB32 输入（MF 约定自底向上，拷贝时反行序）→ H.264；PCM 16bit → AAC-LC。
/// 音频流创建失败只影响音轨（视频仍可导出）。
/// </summary>
internal sealed class MfMp4Writer : IDisposable
{
    private readonly IMFSinkWriter _sink;
    private readonly LyricVideoEncoding _encoding;
    private readonly int _videoStream;
    private readonly int _audioStream = -1;
    private byte[] _audioBytes = new byte[1024 * 1024];
    private bool _finalized;

    public MfMp4Writer(string outputPath, LyricVideoEncoding encoding, bool withAudio)
    {
        _encoding = encoding;
        IMFAttributes? attributes = null;
        try
        {
            MfInterop.ThrowIfFailed(MfInterop.MFCreateAttributes(out attributes, 1), "创建 SinkWriter 属性");
            MfType.SetGuid(attributes, MfGuids.TranscodeContainerType, MfGuids.ContainerMpeg4, "设置 MPEG-4 容器");
            MfInterop.ThrowIfFailed(
                MfInterop.MFCreateSinkWriterFromURL(outputPath, IntPtr.Zero, attributes, out _sink),
                "创建 SinkWriter（请确认保存路径可写）");
        }
        finally
        {
            MfType.Release(attributes);
        }

        _videoStream = AddStream(BuildVideoOutputType(), BuildVideoInputType(), "视频流");

        if (withAudio)
        {
            try
            {
                _audioStream = AddStream(BuildAudioOutputType(), BuildAudioInputType(), "音频流");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"LyricVideoExport audio stream unavailable: {ex.Message}");
                _audioStream = -1;
            }
        }

        MfInterop.ThrowIfFailed(_sink.BeginWriting(), "开始写 MP4");
    }

    public bool HasAudioStream => _audioStream >= 0;

    private int AddStream(IMFMediaType outputType, IMFMediaType inputType, string name)
    {
        IMFMediaType? output = outputType;
        IMFMediaType? input = inputType;
        try
        {
            MfInterop.ThrowIfFailed(_sink.AddStream(output, out int streamIndex), $"添加{name}");
            MfInterop.ThrowIfFailed(_sink.SetInputMediaType(streamIndex, input, null), $"设置{name}输入类型");
            return streamIndex;
        }
        finally
        {
            MfType.Release(input);
            MfType.Release(output);
        }
    }

    private IMFMediaType BuildVideoOutputType()
    {
        MfInterop.ThrowIfFailed(MfInterop.MFCreateMediaType(out IMFMediaType type), "创建视频输出类型");
        MfType.SetGuid(type, MfGuids.MtMajorType, MfGuids.MediaTypeVideo, "视频输出主类型");
        MfType.SetGuid(type, MfGuids.MtSubtype, MfGuids.VideoH264, "视频输出子类型(H.264)");
        MfType.SetUInt32(type, MfGuids.MtAvgBitrate, _encoding.H264BitrateKbps * 1000, "视频码率");
        MfType.SetUInt32(type, MfGuids.MtInterlaceMode, MfGuids.VideoInterlaceProgressive, "逐行扫描");
        MfType.SetUInt64(type, MfGuids.MtFrameSize, PackPair(_encoding.Width, _encoding.Height), "视频分辨率");
        MfType.SetUInt64(type, MfGuids.MtFrameRate, PackPair(_encoding.Fps, 1), "视频帧率");
        MfType.SetUInt64(type, MfGuids.MtPixelAspectRatio, PackPair(1, 1), "视频像素宽高比");
        MfType.SetUInt32(type, MfGuids.MtMpeg2Profile, MfGuids.H264ProfileMain, "H.264 Main Profile");
        return type;
    }

    private IMFMediaType BuildVideoInputType()
    {
        MfInterop.ThrowIfFailed(MfInterop.MFCreateMediaType(out IMFMediaType type), "创建视频输入类型");
        MfType.SetGuid(type, MfGuids.MtMajorType, MfGuids.MediaTypeVideo, "视频输入主类型");
        MfType.SetGuid(type, MfGuids.MtSubtype, MfGuids.VideoRgb32, "视频输入子类型(RGB32)");
        MfType.SetUInt64(type, MfGuids.MtFrameSize, PackPair(_encoding.Width, _encoding.Height), "输入分辨率");
        MfType.SetUInt64(type, MfGuids.MtFrameRate, PackPair(_encoding.Fps, 1), "输入帧率");
        MfType.SetUInt64(type, MfGuids.MtPixelAspectRatio, PackPair(1, 1), "输入像素宽高比");
        MfType.SetUInt32(type, MfGuids.MtDefaultStride, _encoding.Width * 4, "RGB32 stride");
        return type;
    }

    private IMFMediaType BuildAudioOutputType()
    {
        MfInterop.ThrowIfFailed(MfInterop.MFCreateMediaType(out IMFMediaType type), "创建音频输出类型");
        MfType.SetGuid(type, MfGuids.MtMajorType, MfGuids.MediaTypeAudio, "音频输出主类型");
        MfType.SetGuid(type, MfGuids.MtSubtype, MfGuids.AudioAac, "音频输出子类型(AAC)");
        MfType.SetUInt32(type, MfGuids.MtAudioBitsPerSample, 16, "AAC 位深");
        MfType.SetUInt32(type, MfGuids.MtAudioSamplesPerSecond, _encoding.AudioSampleRateHz, "AAC 采样率");
        MfType.SetUInt32(type, MfGuids.MtAudioNumChannels, _encoding.AudioChannels, "AAC 声道数");
        MfType.SetUInt32(type, MfGuids.MtAudioAvgBytesPerSecond, _encoding.AudioBitrateKbps * 1000 / 8, "AAC 码率");
        MfType.SetUInt32(type, MfGuids.MtAacAudioProfileLevelIndication, MfGuids.AacProfileLc, "AAC-LC");
        return type;
    }

    private IMFMediaType BuildAudioInputType()
    {
        MfInterop.ThrowIfFailed(MfInterop.MFCreateMediaType(out IMFMediaType type), "创建音频输入类型");
        MfType.SetGuid(type, MfGuids.MtMajorType, MfGuids.MediaTypeAudio, "音频输入主类型");
        MfType.SetGuid(type, MfGuids.MtSubtype, MfGuids.AudioPcm, "音频输入子类型(PCM)");
        MfType.SetUInt32(type, MfGuids.MtAudioBitsPerSample, 16, "PCM 位深");
        MfType.SetUInt32(type, MfGuids.MtAudioSamplesPerSecond, _encoding.AudioSampleRateHz, "PCM 采样率");
        MfType.SetUInt32(type, MfGuids.MtAudioNumChannels, _encoding.AudioChannels, "PCM 声道数");
        MfType.SetUInt32(type, MfGuids.MtAudioBlockAlignment, _encoding.AudioChannels * 2, "PCM 块对齐");
        MfType.SetUInt32(type, MfGuids.MtAudioAvgBytesPerSecond,
            _encoding.AudioSampleRateHz * _encoding.AudioChannels * 2, "PCM 平均字节率");
        return type;
    }

    public void WriteVideo(byte[] bgraTopDown, long time100ns, long duration100ns)
    {
        int width = _encoding.Width;
        int height = _encoding.Height;
        int stride = width * 4;
        int size = stride * height;

        IMFMediaBuffer? buffer = null;
        IMFSample? sample = null;
        try
        {
            MfInterop.ThrowIfFailed(MfInterop.MFCreateMemoryBuffer(size, out buffer), "创建视频缓冲");
            MfInterop.ThrowIfFailed(buffer.Lock(out IntPtr pointer, out _, out _), "锁定视频缓冲");
            try
            {
                // MF 的 RGB32 自底向上：Win2D 顶行写到缓冲最后一行。
                for (int y = 0; y < height; y++)
                {
                    int source = stride * (height - 1 - y);
                    if (source < 0 || source + stride > bgraTopDown.Length) break;
                    Marshal.Copy(bgraTopDown, source, pointer + y * stride, stride);
                }
            }
            finally
            {
                buffer.Unlock();
            }

            MfInterop.ThrowIfFailed(buffer.SetCurrentLength(size), "设置视频缓冲长度");
            MfInterop.ThrowIfFailed(MfInterop.MFCreateSample(out sample), "创建视频样本");
            MfInterop.ThrowIfFailed(sample.AddBuffer(buffer), "挂视频缓冲");
            MfInterop.ThrowIfFailed(sample.SetSampleTime(time100ns), "视频样本时间");
            MfInterop.ThrowIfFailed(sample.SetSampleDuration(duration100ns), "视频样本时长");
            MfInterop.ThrowIfFailed(_sink.WriteSample(_videoStream, sample), "写入视频帧");
        }
        finally
        {
            MfType.Release(sample);
            MfType.Release(buffer);
        }
    }

    public void WriteAudio(short[] pcm, int frameOffset, int frames, long time100ns, long duration100ns)
    {
        if (_audioStream < 0 || frames <= 0) return;

        int bytes = frames * 4;
        if (_audioBytes.Length < bytes) _audioBytes = new byte[bytes];
        Buffer.BlockCopy(pcm, frameOffset * 2, _audioBytes, 0, bytes);

        IMFMediaBuffer? buffer = null;
        IMFSample? sample = null;
        try
        {
            MfInterop.ThrowIfFailed(MfInterop.MFCreateMemoryBuffer(bytes, out buffer), "创建音频缓冲");
            MfInterop.ThrowIfFailed(buffer.Lock(out IntPtr pointer, out _, out _), "锁定音频缓冲");
            try
            {
                Marshal.Copy(_audioBytes, 0, pointer, bytes);
            }
            finally
            {
                buffer.Unlock();
            }

            MfInterop.ThrowIfFailed(buffer.SetCurrentLength(bytes), "设置音频缓冲长度");
            MfInterop.ThrowIfFailed(MfInterop.MFCreateSample(out sample), "创建音频样本");
            MfInterop.ThrowIfFailed(sample.AddBuffer(buffer), "挂音频缓冲");
            MfInterop.ThrowIfFailed(sample.SetSampleTime(time100ns), "音频样本时间");
            MfInterop.ThrowIfFailed(sample.SetSampleDuration(duration100ns), "音频样本时长");
            MfInterop.ThrowIfFailed(_sink.WriteSample(_audioStream, sample), "写入音频数据");
        }
        finally
        {
            MfType.Release(sample);
            MfType.Release(buffer);
        }
    }

    public void Finish()
    {
        if (_finalized) return;
        _finalized = true;
        MfInterop.ThrowIfFailed(_sink.Finalize(), "封装 MP4（确认磁盘可写且有空间）");
    }

    private static long PackPair(int high, int low) => ((long)high << 32) | (uint)low;

    public void Dispose() => MfType.Release(_sink);
}
