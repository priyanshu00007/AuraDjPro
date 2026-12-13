using System.IO;
using System.Runtime.InteropServices;

namespace AuraDJPro.Audio;

public interface IFloatSampleSource
{
    int Read(float[] buffer, int offset, int count);
}

public sealed class NativeWaveOut : IDisposable
{
    private const int WaveMapper = -1;
    private const uint CallbackEvent = 0x00050000;
    private const uint WhdrDone = 0x00000001;
    private const int BufferCount = 4;
    private const int FramesPerBuffer = 1024;

    [StructLayout(LayoutKind.Sequential)]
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

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    [DllImport("winmm.dll")] private static extern int waveOutOpen(out IntPtr hWaveOut, int uDeviceID, ref WAVEFORMATEX lpFormat, IntPtr dwCallback, IntPtr dwInstance, uint dwFlags);
    [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, int uSize);
    [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(IntPtr hWaveOut, IntPtr lpWaveOutHdr, int uSize);
    [DllImport("winmm.dll")] private static extern int waveOutWrite(IntPtr hWaveOut, IntPtr lpWaveOutHdr, int uSize);
    [DllImport("winmm.dll")] private static extern int waveOutReset(IntPtr hWaveOut);
    [DllImport("winmm.dll")] private static extern int waveOutClose(IntPtr hWaveOut);

    private readonly IFloatSampleSource _source;
    private readonly AutoResetEvent _event = new(false);
    private readonly IntPtr _hWaveOut;
    private readonly IntPtr[] _hdrPtrs = new IntPtr[BufferCount];
    private readonly byte[][] _pcmBuffers = new byte[BufferCount][];
    private readonly GCHandle[] _pins = new GCHandle[BufferCount];
    private readonly float[] _floatScratch = new float[FramesPerBuffer * 2];
    private readonly Thread _audioThread;
    private volatile bool _running = true;

    public NativeWaveOut(IFloatSampleSource source, int sampleRate = 44100)
    {
        _source = source;

        var fmt = new WAVEFORMATEX
        {
            wFormatTag = 1,
            nChannels = 2,
            nSamplesPerSec = (uint)sampleRate,
            wBitsPerSample = 16,
            nBlockAlign = 4,
            nAvgBytesPerSec = (uint)(sampleRate * 4),
            cbSize = 0
        };

        int res = waveOutOpen(out _hWaveOut, WaveMapper, ref fmt, _event.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CallbackEvent);
        if (res != 0) throw new InvalidOperationException($"waveOutOpen failed with code {res}");

        int hdrSize = Marshal.SizeOf<WAVEHDR>();
        int bytesPerBuf = FramesPerBuffer * 4;

        for (int i = 0; i < BufferCount; i++)
        {
            _pcmBuffers[i] = new byte[bytesPerBuf];
            _pins[i] = GCHandle.Alloc(_pcmBuffers[i], GCHandleType.Pinned);
            _hdrPtrs[i] = Marshal.AllocHGlobal(hdrSize);

            var hdr = new WAVEHDR
            {
                lpData = _pins[i].AddrOfPinnedObject(),
                dwBufferLength = (uint)bytesPerBuf,
                dwFlags = WhdrDone
            };
            Marshal.StructureToPtr(hdr, _hdrPtrs[i], false);
            waveOutPrepareHeader(_hWaveOut, _hdrPtrs[i], hdrSize);
            FillAndSubmit(i, hdrSize);
        }

        _audioThread = new Thread(AudioLoop) { IsBackground = true, Priority = ThreadPriority.Highest };
        _audioThread.Start();
    }

    private void FillAndSubmit(int idx, int hdrSize)
    {
        Array.Clear(_floatScratch, 0, _floatScratch.Length);
        _source.Read(_floatScratch, 0, _floatScratch.Length);

        byte[] dst = _pcmBuffers[idx];
        for (int i = 0; i < _floatScratch.Length; i++)
        {
            float clamped = Math.Clamp(_floatScratch[i], -1f, 1f);
            short s16 = (short)(clamped * 32767f);
            dst[i * 2] = (byte)(s16 & 0xFF);
            dst[i * 2 + 1] = (byte)((s16 >> 8) & 0xFF);
        }

        var hdr = Marshal.PtrToStructure<WAVEHDR>(_hdrPtrs[idx]);
        hdr.dwFlags &= ~WhdrDone;
        Marshal.StructureToPtr(hdr, _hdrPtrs[idx], false);
        waveOutWrite(_hWaveOut, _hdrPtrs[idx], hdrSize);
    }

    private void AudioLoop()
    {
        int hdrSize = Marshal.SizeOf<WAVEHDR>();
        while (_running)
        {
            _event.WaitOne(20);
            if (!_running) break;

            for (int i = 0; i < BufferCount; i++)
            {
                var hdr = Marshal.PtrToStructure<WAVEHDR>(_hdrPtrs[i]);
                if ((hdr.dwFlags & WhdrDone) != 0)
                    FillAndSubmit(i, hdrSize);
            }
        }
    }

    public void Dispose()
    {
        _running = false;
        _event.Set();
        _audioThread.Join(300);

        if (_hWaveOut != IntPtr.Zero)
        {
            waveOutReset(_hWaveOut);
            int hdrSize = Marshal.SizeOf<WAVEHDR>();
            for (int i = 0; i < BufferCount; i++)
            {
                if (_hdrPtrs[i] != IntPtr.Zero)
                {
                    waveOutUnprepareHeader(_hWaveOut, _hdrPtrs[i], hdrSize);
                    Marshal.FreeHGlobal(_hdrPtrs[i]);
                }
                if (_pins[i].IsAllocated) _pins[i].Free();
            }
            waveOutClose(_hWaveOut);
        }
        _event.Dispose();
    }
}

public sealed class NativeWavWriter : IDisposable
{
    private readonly FileStream _fs;
    private readonly BinaryWriter _bw;
    private uint _dataBytes;

    public NativeWavWriter(string filePath, int sampleRate = 44100)
    {
        _fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.Read);
        _bw = new BinaryWriter(_fs);

        _bw.Write("RIFF"u8);
        _bw.Write(0u);
        _bw.Write("WAVE"u8);
        _bw.Write("fmt "u8);
        _bw.Write(16u);
        _bw.Write((ushort)1);
        _bw.Write((ushort)2);
        _bw.Write((uint)sampleRate);
        _bw.Write((uint)(sampleRate * 4));
        _bw.Write((ushort)4);
        _bw.Write((ushort)16);
        _bw.Write("data"u8);
        _bw.Write(0u);
    }

    public void WriteSamples(float[] samples, int offset, int count)
    {
        for (int i = 0; i < count; i++)
        {
            float clamped = Math.Clamp(samples[offset + i], -1f, 1f);
            _bw.Write((short)(clamped * 32767f));
            _dataBytes += 2;
        }
    }

    public void Dispose()
    {
        _bw.Flush();
        _fs.Seek(4, SeekOrigin.Begin);
        _bw.Write(36u + _dataBytes);
        _fs.Seek(40, SeekOrigin.Begin);
        _bw.Write(_dataBytes);
        _bw.Dispose();
        _fs.Dispose();
    }
}

public static class NativeMediaDecoder
{
    private const uint MF_VERSION = 0x00020070;
    private const uint MF_SOURCE_READER_ALL_STREAMS = 0xFFFFFFFE;
    private const uint MF_SOURCE_READER_FIRST_AUDIO_STREAM = 0xFFFFFFFD;
    private const uint MF_SOURCE_READERF_ENDOFSTREAM = 0x00000002;

    private static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid MFMediaType_Audio = new("73647561-0000-0010-8000-00AA00389B71");
    private static readonly Guid MFAudioFormat_Float = new("00000003-0000-0010-8000-00AA00389B71");

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEFORMATEX_READ
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint dwFlags);
    [DllImport("mfplat.dll")] private static extern int MFShutdown();
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out IMFMediaType ppMFType);
    [DllImport("mfplat.dll")] private static extern int MFCreateWaveFormatExFromMFMediaType(IMFMediaType pMFType, out IntPtr ppWF, out uint pcbSize, uint Flags);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] private static extern int MFCreateSourceReaderFromURL(string pwszURL, IntPtr pAttributes, out IMFSourceReader ppSourceReader);
    [DllImport("ole32.dll")] private static extern void CoTaskMemFree(IntPtr pv);

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("70ae66f2-c809-4e4f-8915-bdcb406b7993")]
    private interface IMFSourceReader
    {
        [PreserveSig] int GetStreamSelection(uint dwStreamIndex, [MarshalAs(UnmanagedType.Bool)] out bool pfSelected);
        [PreserveSig] int SetStreamSelection(uint dwStreamIndex, [MarshalAs(UnmanagedType.Bool)] bool fSelected);
        [PreserveSig] int GetNativeMediaType(uint dwStreamIndex, uint dwMediaTypeIndex, out IMFMediaType ppMediaType);
        [PreserveSig] int GetCurrentMediaType(uint dwStreamIndex, out IMFMediaType ppMediaType);
        [PreserveSig] int SetCurrentMediaType(uint dwStreamIndex, IntPtr pdwReserved, IMFMediaType pMediaType);
        [PreserveSig] int SetCurrentPosition(in Guid guidTimeFormat, IntPtr varPosition);
        [PreserveSig] int ReadSample(uint dwStreamIndex, uint dwControlFlags, out uint pdwActualStreamIndex, out uint pdwStreamFlags, out long pllTimestamp, out IMFSample? ppSample);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555")]
    private interface IMFMediaType
    {
        [PreserveSig] int GetItem(in Guid guidKey, IntPtr pValue);
        [PreserveSig] int GetItemType(in Guid guidKey, out int pType);
        [PreserveSig] int CompareItem(in Guid guidKey, IntPtr Value, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
        [PreserveSig] int Compare(IntPtr pTheirs, int MatchType, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
        [PreserveSig] int GetUINT32(in Guid guidKey, out uint punValue);
        [PreserveSig] int GetUINT64(in Guid guidKey, out ulong punValue);
        [PreserveSig] int GetDouble(in Guid guidKey, out double pfValue);
        [PreserveSig] int GetGUID(in Guid guidKey, out Guid pguidValue);
        [PreserveSig] int GetStringLength(in Guid guidKey, out uint pcchLength);
        [PreserveSig] int GetString(in Guid guidKey, IntPtr pwszValue, uint cchBufSize, out uint pcchLength);
        [PreserveSig] int GetAllocatedString(in Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
        [PreserveSig] int GetBlobSize(in Guid guidKey, out uint pcbBlobSize);
        [PreserveSig] int GetBlob(in Guid guidKey, IntPtr pBuf, uint cbBufSize, out uint pcbBlobSize);
        [PreserveSig] int GetAllocatedBlob(in Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
        [PreserveSig] int GetUnknown(in Guid guidKey, in Guid riid, out IntPtr ppv);
        [PreserveSig] int SetItem(in Guid guidKey, IntPtr Value);
        [PreserveSig] int DeleteItem(in Guid guidKey);
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32(in Guid guidKey, uint unValue);
        [PreserveSig] int SetUINT64(in Guid guidKey, ulong unValue);
        [PreserveSig] int SetDouble(in Guid guidKey, double fValue);
        [PreserveSig] int SetGUID(in Guid guidKey, in Guid guidValue);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4")]
    private interface IMFSample
    {
        [PreserveSig] int GetItem(in Guid guidKey, IntPtr pValue);
        [PreserveSig] int GetItemType(in Guid guidKey, out int pType);
        [PreserveSig] int CompareItem(in Guid guidKey, IntPtr Value, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
        [PreserveSig] int Compare(IntPtr pTheirs, int MatchType, [MarshalAs(UnmanagedType.Bool)] out bool pbResult);
        [PreserveSig] int GetUINT32(in Guid guidKey, out uint punValue);
        [PreserveSig] int GetUINT64(in Guid guidKey, out ulong punValue);
        [PreserveSig] int GetDouble(in Guid guidKey, out double pfValue);
        [PreserveSig] int GetGUID(in Guid guidKey, out Guid pguidValue);
        [PreserveSig] int GetStringLength(in Guid guidKey, out uint pcchLength);
        [PreserveSig] int GetString(in Guid guidKey, IntPtr pwszValue, uint cchBufSize, out uint pcchLength);
        [PreserveSig] int GetAllocatedString(in Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
        [PreserveSig] int GetBlobSize(in Guid guidKey, out uint pcbBlobSize);
        [PreserveSig] int GetBlob(in Guid guidKey, IntPtr pBuf, uint cbBufSize, out uint pcbBlobSize);
        [PreserveSig] int GetAllocatedBlob(in Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
        [PreserveSig] int GetUnknown(in Guid guidKey, in Guid riid, out IntPtr ppv);
        [PreserveSig] int SetItem(in Guid guidKey, IntPtr Value);
        [PreserveSig] int DeleteItem(in Guid guidKey);
        [PreserveSig] int DeleteAllItems();
        [PreserveSig] int SetUINT32(in Guid guidKey, uint unValue);
        [PreserveSig] int SetUINT64(in Guid guidKey, ulong unValue);
        [PreserveSig] int SetDouble(in Guid guidKey, double fValue);
        [PreserveSig] int SetGUID(in Guid guidKey, in Guid guidValue);
        [PreserveSig] int SetString(in Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
        [PreserveSig] int SetBlob(in Guid guidKey, IntPtr pBuf, uint cbBufSize);
        [PreserveSig] int SetUnknown(in Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
        [PreserveSig] int LockStore();
        [PreserveSig] int UnlockStore();
        [PreserveSig] int GetCount(out uint pcItems);
        [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
        [PreserveSig] int CopyAllItems(IntPtr pDest);
        [PreserveSig] int GetSampleFlags(out uint pdwSampleFlags);
        [PreserveSig] int SetSampleFlags(uint dwSampleFlags);
        [PreserveSig] int GetSampleTime(out long phnsSampleTime);
        [PreserveSig] int SetSampleTime(long hnsSampleTime);
        [PreserveSig] int GetSampleDuration(out long phnsSampleDuration);
        [PreserveSig] int SetSampleDuration(long hnsSampleDuration);
        [PreserveSig] int GetBufferCount(out uint pdwBufferCount);
        [PreserveSig] int GetBufferByIndex(uint dwIndex, out IMFMediaBuffer ppBuffer);
        [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer ppBuffer);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("045fa593-8799-42b8-bc8d-8968c6453507")]
    private interface IMFMediaBuffer
    {
        [PreserveSig] int Lock(out IntPtr ppbBuffer, out uint pcbMaxLength, out uint pcbCurrentLength);
        [PreserveSig] int Unlock();
    }

    public static float[] DecodeTo44100StereoFloat(string filePath)
    {
        int hr = MFStartup(MF_VERSION, 0);
        if (hr != 0) throw new InvalidOperationException($"MFStartup failed: 0x{hr:X8}");

        try
        {
            hr = MFCreateSourceReaderFromURL(filePath, IntPtr.Zero, out var reader);
            if (hr != 0) throw new InvalidOperationException($"Could not open file: 0x{hr:X8}");

            try
            {
                reader.SetStreamSelection(MF_SOURCE_READER_ALL_STREAMS, false);
                reader.SetStreamSelection(MF_SOURCE_READER_FIRST_AUDIO_STREAM, true);

                MFCreateMediaType(out var targetType);
                targetType.SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio);
                targetType.SetGUID(MF_MT_SUBTYPE, MFAudioFormat_Float);
                hr = reader.SetCurrentMediaType(MF_SOURCE_READER_FIRST_AUDIO_STREAM, IntPtr.Zero, targetType);
                Marshal.ReleaseComObject(targetType);
                if (hr != 0) throw new InvalidOperationException($"Unsupported audio stream: 0x{hr:X8}");

                reader.GetCurrentMediaType(MF_SOURCE_READER_FIRST_AUDIO_STREAM, out var actualType);
                MFCreateWaveFormatExFromMFMediaType(actualType, out IntPtr pWfx, out _, 0);
                var wfx = Marshal.PtrToStructure<WAVEFORMATEX_READ>(pWfx);
                CoTaskMemFree(pWfx);
                Marshal.ReleaseComObject(actualType);

                var floatList = new List<float>(44100 * 10);
                while (true)
                {
                    hr = reader.ReadSample(MF_SOURCE_READER_FIRST_AUDIO_STREAM, 0, out _, out uint flags, out _, out var sample);
                    if (hr != 0 || (flags & MF_SOURCE_READERF_ENDOFSTREAM) != 0 || sample == null)
                    {
                        if (sample != null) Marshal.ReleaseComObject(sample);
                        break;
                    }

                    sample.ConvertToContiguousBuffer(out var buf);
                    buf.Lock(out IntPtr ptr, out _, out uint len);
                    if (len > 0)
                    {
                        byte[] bytes = new byte[len];
                        Marshal.Copy(ptr, bytes, 0, (int)len);
                        int sampleCount = (int)len / 4;
                        for (int i = 0; i < sampleCount; i++)
                            floatList.Add(BitConverter.ToSingle(bytes, i * 4));
                    }
                    buf.Unlock();
                    Marshal.ReleaseComObject(buf);
                    Marshal.ReleaseComObject(sample);
                }

                return ConvertTo44100Stereo(floatList.ToArray(), (int)wfx.nSamplesPerSec, wfx.nChannels);
            }
            finally
            {
                Marshal.ReleaseComObject(reader);
            }
        }
        finally
        {
            MFShutdown();
        }
    }

    private static float[] ConvertTo44100Stereo(float[] input, int srcRate, int srcChannels)
    {
        int srcFrames = input.Length / Math.Max(1, srcChannels);
        if (srcFrames == 0) return Array.Empty<float>();
        if (srcRate == 44100 && srcChannels == 2) return input;

        int dstFrames = (int)Math.Round(srcFrames * (44100.0 / srcRate));
        float[] output = new float[dstFrames * 2];
        double ratio = (double)srcRate / 44100.0;

        for (int i = 0; i < dstFrames; i++)
        {
            double pos = i * ratio;
            int idx0 = Math.Min((int)pos, srcFrames - 1);
            int idx1 = Math.Min(idx0 + 1, srcFrames - 1);
            float frac = (float)(pos - idx0);

            float l0 = input[idx0 * srcChannels];
            float l1 = input[idx1 * srcChannels];
            float r0 = srcChannels > 1 ? input[idx0 * srcChannels + 1] : l0;
            float r1 = srcChannels > 1 ? input[idx1 * srcChannels + 1] : l1;

            output[i * 2] = l0 * (1f - frac) + l1 * frac;
            output[i * 2 + 1] = r0 * (1f - frac) + r1 * frac;
        }
        return output;
    }
}