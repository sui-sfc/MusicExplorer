using MusicExplorer.Infrastructure;
using NAudio.Wave;

namespace MusicExplorer.Presentation.Services;

/// <summary>
/// NAudio (MIT) + Windows Media Foundation を使った音声サンプルデコーダ。
/// Windows 10/11 標準コーデックで FLAC / ALAC (M4A) / MP3 / AAC / WAV / WMA を外部ツール不要で float サンプルへデコードする。
/// </summary>
public sealed class WindowsAudioSampleDecoder : IAudioSampleDecoder
{
    public bool TryOpen(string filePath, out IAudioSampleStream? stream)
    {
        stream = null;
        if (!File.Exists(filePath)) return false;
        try
        {
            var reader = new MediaFoundationReader(filePath);
            var provider = reader.ToSampleProvider();
            stream = new NaudioSampleStream(reader, provider);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private sealed class NaudioSampleStream(MediaFoundationReader reader, ISampleProvider provider) : IAudioSampleStream
    {
        public int SampleRate => provider.WaveFormat.SampleRate;
        public int Channels   => provider.WaveFormat.Channels;

        public int Read(float[] buffer, int count) => provider.Read(buffer, 0, count);

        public void Dispose() => reader.Dispose();
    }
}
