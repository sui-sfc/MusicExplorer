using System.Globalization;

namespace MusicExplorer.Infrastructure;

public sealed record ReplayGainTrackMeasurement(
    string FilePath,
    double LoudnessLufs,
    double TrackGainDb,
    double TrackPeak,
    IReadOnlyList<double> BlockEnergies)
{
    public string FormattedGain => $"{TrackGainDb:+0.00;-0.00;+0.00} dB";
    public string FormattedPeak => TrackPeak.ToString("0.000000", CultureInfo.InvariantCulture);
}

public sealed record ReplayGainAlbumMeasurement(
    double AlbumLoudnessLufs,
    double AlbumGainDb,
    double AlbumPeak,
    IReadOnlyList<ReplayGainTrackMeasurement> Tracks)
{
    public string FormattedAlbumGain => $"{AlbumGainDb:+0.00;-0.00;+0.00} dB";
    public string FormattedAlbumPeak => AlbumPeak.ToString("0.000000", CultureInfo.InvariantCulture);
}

/// <summary>音声ファイルをインターリーブ float (-1.0〜+1.0) サンプル列として読み出すデコーダ抽象</summary>
public interface IAudioSampleDecoder
{
    bool TryOpen(string filePath, out IAudioSampleStream? stream);
}

public interface IAudioSampleStream : IDisposable
{
    int SampleRate { get; }
    int Channels { get; }
    /// <summary>インターリーブ float サンプルを読み込む。終了時は 0 を返す。</summary>
    int Read(float[] buffer, int count);
}

/// <summary>
/// 純 C# の WAV (PCM 8/16/24/32bit & IEEE Float 32bit) デコーダ（クロスプラットフォーム動作）。
/// Windows 上では NAudio MediaFoundation デコーダと組み合わせて FLAC / ALAC / MP3 / AAC / WMA も解析できる。
/// </summary>
public sealed class WavPcmSampleDecoder : IAudioSampleDecoder
{
    public bool TryOpen(string filePath, out IAudioSampleStream? stream)
    {
        stream = null;
        if (!filePath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) || !File.Exists(filePath))
            return false;

        FileStream? fs = null;
        BinaryReader? br = null;
        try
        {
            fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            br = new BinaryReader(fs);
            var riff = new string(br.ReadChars(4));
            if (riff != "RIFF") { br.Dispose(); return false; }
            br.ReadInt32(); // file size
            var wave = new string(br.ReadChars(4));
            if (wave != "WAVE") { br.Dispose(); return false; }

            ushort audioFormat = 0, channels = 0, bitsPerSample = 0;
            int sampleRate = 0;
            long dataStart = -1, dataLength = 0;

            while (fs.Position + 8 <= fs.Length)
            {
                var chunkId = new string(br.ReadChars(4));
                uint chunkSize = br.ReadUInt32();
                long chunkStart = fs.Position;

                if (chunkId == "fmt ")
                {
                    audioFormat = br.ReadUInt16();
                    channels = br.ReadUInt16();
                    sampleRate = br.ReadInt32();
                    br.ReadInt32(); // byteRate
                    br.ReadUInt16(); // blockAlign
                    bitsPerSample = br.ReadUInt16();
                }
                else if (chunkId == "data")
                {
                    dataStart = chunkStart;
                    dataLength = chunkSize;
                    break;
                }

                fs.Position = chunkStart + chunkSize + (chunkSize & 1);
            }

            if (dataStart < 0 || channels == 0 || sampleRate <= 0 || (audioFormat != 1 && audioFormat != 3))
            {
                br.Dispose();
                return false;
            }

            fs.Position = dataStart;
            stream = new WavSampleStream(fs, br, sampleRate, channels, bitsPerSample, audioFormat == 3, dataLength);
            return true;
        }
        catch
        {
            br?.Dispose();
            fs?.Dispose();
            return false;
        }
    }

    private sealed class WavSampleStream : IAudioSampleStream
    {
        private readonly FileStream _fs;
        private readonly BinaryReader _br;
        private readonly int _bitsPerSample;
        private readonly bool _isFloat;
        private long _remainingBytes;
        private readonly byte[] _rawBuf = new byte[65536];

        public WavSampleStream(FileStream fs, BinaryReader br, int sampleRate, int channels, int bitsPerSample, bool isFloat, long dataLength)
        {
            _fs = fs;
            _br = br;
            SampleRate = sampleRate;
            Channels = channels;
            _bitsPerSample = bitsPerSample;
            _isFloat = isFloat;
            _remainingBytes = dataLength;
        }

        public int SampleRate { get; }
        public int Channels { get; }

        public int Read(float[] buffer, int count)
        {
            if (_remainingBytes <= 0) return 0;
            int bytesPerSample = _bitsPerSample / 8;
            int ch = Math.Max(1, Channels);
            int bytesPerFrame = bytesPerSample * ch;
            if (bytesPerSample <= 0 || bytesPerFrame <= 0) return 0;

            // 必ずフレーム単位（チャンネル数の整数倍）で読み取り、チャンネルずれを防ぐ
            int maxFrames = (int)Math.Min(count / ch, Math.Min(_rawBuf.Length / bytesPerFrame, _remainingBytes / bytesPerFrame));
            if (maxFrames <= 0) return 0;

            int toRead = maxFrames * bytesPerFrame;
            int read = 0;
            while (read < toRead)
            {
                int n = _fs.Read(_rawBuf, read, toRead - read);
                if (n <= 0) break;
                read += n;
            }
            if (read < bytesPerFrame) { _remainingBytes = 0; return 0; }
            int completeBytes = (read / bytesPerFrame) * bytesPerFrame;
            _remainingBytes -= read;

            int samplesRead = completeBytes / bytesPerSample;
            for (int i = 0; i < samplesRead; i++)
            {
                int off = i * bytesPerSample;
                if (_isFloat && bytesPerSample == 4)
                    buffer[i] = BitConverter.ToSingle(_rawBuf, off);
                else if (bytesPerSample == 2)
                    buffer[i] = BitConverter.ToInt16(_rawBuf, off) / 32768f;
                else if (bytesPerSample == 3)
                {
                    int v = _rawBuf[off] | (_rawBuf[off + 1] << 8) | ((sbyte)_rawBuf[off + 2] << 16);
                    buffer[i] = v / 8388608f;
                }
                else if (bytesPerSample == 4)
                    buffer[i] = BitConverter.ToInt32(_rawBuf, off) / 2147483648f;
                else if (bytesPerSample == 1)
                    buffer[i] = (_rawBuf[off] - 128) / 128f;
            }
            return samplesRead;
        }

        public void Dispose()
        {
            _br.Dispose();
            _fs.Dispose();
        }
    }
}

/// <summary>複数デコーダを順に試す合成デコーダ</summary>
public sealed class CompositeAudioSampleDecoder(params IAudioSampleDecoder[] decoders) : IAudioSampleDecoder
{
    public bool TryOpen(string filePath, out IAudioSampleStream? stream)
    {
        foreach (var d in decoders)
        {
            if (d.TryOpen(filePath, out stream) && stream != null)
                return true;
        }
        stream = null;
        return false;
    }
}

/// <summary>
/// ITU-R BS.1770-4 / EBU R128（ReplayGain 2.0: 基準 -18.0 LUFS）準拠の純 C# ラウドネス・ReplayGain 解析器。
/// 任意のサンプリングレート（44.1kHz / 48kHz / 96kHz / 192kHz 等）に対応し、トラック単位およびアルバム単位の Gain / Peak を算出する。
/// </summary>
public sealed class ReplayGainAnalyzer
{
    public const double ReferenceLufs = -18.0; // ReplayGain 2.0 基準値
    private readonly IAudioSampleDecoder _decoder;

    public ReplayGainAnalyzer(IAudioSampleDecoder? decoder = null)
    {
        _decoder = decoder ?? new WavPcmSampleDecoder();
    }

    public ReplayGainTrackMeasurement? AnalyzeTrack(string filePath, CancellationToken cancellationToken = default)
    {
        if (!_decoder.TryOpen(filePath, out var stream) || stream == null)
            return null;

        using (stream)
        {
            int sr = stream.SampleRate;
            int ch = Math.Max(1, stream.Channels);
            var preFilters = new KWeightingFilter[ch];
            for (int c = 0; c < ch; c++) preFilters[c] = new KWeightingFilter(sr);

            // 100ms ステップ（400ms ブロック = 4 ステップの移動窓、75% オーバーラップ）
            int stepFrames = Math.Max(1, sr / 10);
            var stepSums = new List<double>();
            double curStepSum = 0;
            int curStepFrames = 0;
            double peak = 0;

            var buf = new float[ch * 4096];
            int read;
            while ((read = stream.Read(buf, buf.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int frames = read / ch;
                for (int f = 0; f < frames; f++)
                {
                    double frameEnergy = 0;
                    int baseIdx = f * ch;
                    for (int c = 0; c < ch; c++)
                    {
                        float sample = buf[baseIdx + c];
                        double abs = Math.Abs(sample);
                        if (abs > peak) peak = abs;

                        // LFE (ch index 3 in 5.1) は BS.1770 で除外、サラウンドは 1.41 倍重み
                        if (ch >= 6 && c == 3) continue;
                        double weight = (ch >= 5 && (c == 4 || c == 5)) ? 1.41 : 1.0;

                        double filtered = preFilters[c].Process(sample);
                        frameEnergy += weight * filtered * filtered;
                    }

                    curStepSum += frameEnergy;
                    curStepFrames++;
                    if (curStepFrames >= stepFrames)
                    {
                        stepSums.Add(curStepSum / curStepFrames);
                        curStepSum = 0;
                        curStepFrames = 0;
                    }
                }
            }

            if (curStepFrames > 0 && stepSums.Count == 0)
                stepSums.Add(curStepSum / curStepFrames);

            // 400ms ブロックエネルギー一覧
            var blocks = new List<double>();
            if (stepSums.Count >= 4)
            {
                for (int i = 0; i + 3 < stepSums.Count; i++)
                    blocks.Add((stepSums[i] + stepSums[i + 1] + stepSums[i + 2] + stepSums[i + 3]) * 0.25);
            }
            else if (stepSums.Count > 0)
            {
                blocks.Add(stepSums.Average());
            }

            double lufs = ComputeGatedLoudness(blocks);
            double gainDb = double.IsFinite(lufs) ? Math.Clamp(ReferenceLufs - lufs, -30.0, 30.0) : 0.0;
            return new ReplayGainTrackMeasurement(filePath, lufs, gainDb, peak, blocks);
        }
    }

    public ReplayGainAlbumMeasurement? AnalyzeAlbum(IReadOnlyList<string> filePaths, CancellationToken cancellationToken = default)
    {
        var tracks = new List<ReplayGainTrackMeasurement>();
        var allBlocks = new List<double>();
        double albumPeak = 0;

        foreach (var path in filePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var m = AnalyzeTrack(path, cancellationToken);
            if (m == null) continue;
            tracks.Add(m);
            allBlocks.AddRange(m.BlockEnergies);
            if (m.TrackPeak > albumPeak) albumPeak = m.TrackPeak;
        }

        if (tracks.Count == 0) return null;
        double albumLufs = ComputeGatedLoudness(allBlocks);
        double albumGain = double.IsFinite(albumLufs) ? Math.Clamp(ReferenceLufs - albumLufs, -30.0, 30.0) : 0.0;
        return new ReplayGainAlbumMeasurement(albumLufs, albumGain, albumPeak, tracks);
    }

    internal static double ComputeGatedLoudness(IReadOnlyList<double> blockEnergies)
    {
        if (blockEnergies.Count == 0) return -70.0;

        // 第 1 段階: 絶対ゲート (-70 LUFS)
        double absThreshold = Math.Pow(10.0, (-70.0 + 0.691) / 10.0);
        var aboveAbs = blockEnergies.Where(e => e > absThreshold).ToList();
        if (aboveAbs.Count == 0)
        {
            var avgAll = blockEnergies.Average();
            return avgAll > 1e-12 ? -0.691 + 10.0 * Math.Log10(avgAll) : -70.0;
        }

        double ungatedLufs = -0.691 + 10.0 * Math.Log10(aboveAbs.Average());

        // 第 2 段階: 相対ゲート (-10 LU)
        double relThreshold = Math.Pow(10.0, (ungatedLufs - 10.0 + 0.691) / 10.0);
        var aboveRel = aboveAbs.Where(e => e > relThreshold).ToList();
        if (aboveRel.Count == 0) return ungatedLufs;

        return -0.691 + 10.0 * Math.Log10(aboveRel.Average());
    }

    /// <summary>ITU-R BS.1770-4 K-Weighting 2段バイクアッドフィルタ（任意サンプルレート対応）</summary>
    private sealed class KWeightingFilter
    {
        private readonly Biquad _highShelf;
        private readonly Biquad _highPass;

        public KWeightingFilter(int sampleRate)
        {
            // Stage 1: +4 dB high-shelf at ~1681.97 Hz (Q = 0.7071752369554196)
            _highShelf = CreateHighShelf(sampleRate, 1681.974450955533, 3.999843853973347, 0.7071752369554196);
            // Stage 2: High-pass RLB weighting at ~38.135 Hz (Q = 0.5003270373238773)
            _highPass = CreateHighPass(sampleRate, 38.13547087602444, 0.5003270373238773);
        }

        public double Process(double x) => _highPass.Process(_highShelf.Process(x));

        private static Biquad CreateHighShelf(int fs, double f0, double dbGain, double q)
        {
            double k = Math.Tan(Math.PI * f0 / fs);
            double vh = Math.Pow(10.0, dbGain / 20.0);
            double vb = Math.Pow(vh, 0.4996667741545416);
            double a0 = 1.0 + k / q + k * k;
            double b0 = (vh + vb * k / q + k * k) / a0;
            double b1 = 2.0 * (k * k - vh) / a0;
            double b2 = (vh - vb * k / q + k * k) / a0;
            double a1 = 2.0 * (k * k - 1.0) / a0;
            double a2 = (1.0 - k / q + k * k) / a0;
            return new Biquad(b0, b1, b2, a1, a2);
        }

        private static Biquad CreateHighPass(int fs, double f0, double q)
        {
            double k = Math.Tan(Math.PI * f0 / fs);
            double a0 = 1.0 + k / q + k * k;
            double b0 = 1.0 / a0;
            double b1 = -2.0 / a0;
            double b2 = 1.0 / a0;
            double a1 = 2.0 * (k * k - 1.0) / a0;
            double a2 = (1.0 - k / q + k * k) / a0;
            return new Biquad(b0, b1, b2, a1, a2);
        }
    }

    private sealed class Biquad(double b0, double b1, double b2, double a1, double a2)
    {
        private double _z1, _z2;
        public double Process(double x)
        {
            double y = b0 * x + _z1;
            _z1 = b1 * x - a1 * y + _z2;
            _z2 = b2 * x - a2 * y;
            return y;
        }
    }
}
