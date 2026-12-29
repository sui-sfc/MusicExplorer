using System.Runtime.InteropServices;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Mac.Services;

/// <summary>
/// macOS 標準の AudioToolbox（ExtAudioFile）で FLAC / ALAC / MP3 / AAC / WAV / AIFF を float サンプルへデコードする。
/// 外部ツールも一時ファイルも使わない。
/// </summary>
public sealed unsafe partial class CoreAudioSampleDecoder : IAudioSampleDecoder
{
    public bool TryOpen(string filePath, out IAudioSampleStream? stream)
    {
        stream = null;
        if (!OperatingSystem.IsMacOS() || !File.Exists(filePath)) return false;

        var path = System.Text.Encoding.UTF8.GetBytes(filePath);
        IntPtr url = CFURLCreateFromFileSystemRepresentation(IntPtr.Zero, path, path.Length, 0);
        if (url == IntPtr.Zero) return false;
        IntPtr file;
        try
        {
            if (ExtAudioFileOpenURL(url, out file) != 0) return false;
        }
        finally { CFRelease(url); }

        StreamFormat format;
        uint size = (uint)sizeof(StreamFormat);
        if (ExtAudioFileGetProperty(file, FileDataFormat, ref size, &format) == 0
            && format is { SampleRate: > 0, ChannelsPerFrame: > 0 })
        {
            uint bytesPerFrame = format.ChannelsPerFrame * sizeof(float);
            var client = new StreamFormat
            {
                SampleRate = format.SampleRate,
                FormatId = LinearPcm,
                FormatFlags = FloatPacked,
                BytesPerPacket = bytesPerFrame,
                FramesPerPacket = 1,
                BytesPerFrame = bytesPerFrame,
                ChannelsPerFrame = format.ChannelsPerFrame,
                BitsPerChannel = 32,
            };
            if (ExtAudioFileSetProperty(file, ClientDataFormat, (uint)sizeof(StreamFormat), &client) == 0)
            {
                stream = new SampleStream(file, (int)format.SampleRate, (int)format.ChannelsPerFrame);
                return true;
            }
        }
        ExtAudioFileDispose(file);
        return false;
    }

    private sealed class SampleStream(IntPtr file, int sampleRate, int channels) : IAudioSampleStream
    {
        private IntPtr _file = file;

        public int SampleRate => sampleRate;
        public int Channels => channels;

        public int Read(float[] buffer, int count)
        {
            ObjectDisposedException.ThrowIf(_file == IntPtr.Zero, this);
            uint frames = (uint)(Math.Min(count, buffer.Length) / channels);
            if (frames == 0) return 0;
            fixed (float* p = buffer)
            {
                var list = new BufferList
                {
                    NumberBuffers = 1,
                    Channels = (uint)channels,
                    ByteSize = frames * (uint)channels * sizeof(float),
                    Data = p,
                };
                int status = ExtAudioFileRead(_file, ref frames, &list);
                // 途中で壊れたファイルを「正常に最後まで読めた」と扱わない
                if (status != 0) throw new IOException($"音声を読み込めませんでした（コード {status}）");
            }
            return (int)frames * channels;
        }

        public void Dispose()
        {
            if (_file == IntPtr.Zero) return;
            ExtAudioFileDispose(_file);
            _file = IntPtr.Zero;
        }
    }

    private const uint FileDataFormat   = 0x66666D74; // 'ffmt'
    private const uint ClientDataFormat = 0x63666D74; // 'cfmt'
    private const uint LinearPcm        = 0x6C70636D; // 'lpcm'
    private const uint FloatPacked      = 1 | 8;      // kAudioFormatFlagIsFloat | IsPacked

    /// <summary>AudioStreamBasicDescription</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct StreamFormat
    {
        public double SampleRate;
        public uint FormatId, FormatFlags, BytesPerPacket, FramesPerPacket, BytesPerFrame, ChannelsPerFrame, BitsPerChannel, Reserved;
    }

    /// <summary>AudioBufferList（インターリーブなので要素は 1 つ）</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct BufferList
    {
        public uint NumberBuffers;
        private readonly uint _padding;
        public uint Channels, ByteSize;
        public void* Data;
    }

    private const string AudioToolbox = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    [LibraryImport(CoreFoundation)]
    private static partial IntPtr CFURLCreateFromFileSystemRepresentation(IntPtr allocator, byte[] path, nint length, byte isDirectory);

    [LibraryImport(CoreFoundation)]
    private static partial void CFRelease(IntPtr obj);

    [LibraryImport(AudioToolbox)]
    private static partial int ExtAudioFileOpenURL(IntPtr url, out IntPtr file);

    [LibraryImport(AudioToolbox)]
    private static partial int ExtAudioFileGetProperty(IntPtr file, uint property, ref uint size, void* data);

    [LibraryImport(AudioToolbox)]
    private static partial int ExtAudioFileSetProperty(IntPtr file, uint property, uint size, void* data);

    [LibraryImport(AudioToolbox)]
    private static partial int ExtAudioFileRead(IntPtr file, ref uint frames, BufferList* data);

    [LibraryImport(AudioToolbox)]
    private static partial int ExtAudioFileDispose(IntPtr file);
}
