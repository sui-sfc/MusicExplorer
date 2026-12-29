using Avalonia.Threading;

namespace MusicExplorer.Mac.Services;

/// <summary>
/// /Volumes を定期的に見て、ドライブの接続・取り外しを知らせる。
/// （マウントはファイルの変更通知に必ず現れるとは限らないため、名前の一覧だけを軽く見比べる）
/// </summary>
internal sealed class VolumeWatcher : IDisposable
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private string[] _known = [];

    public event Action? Changed;

    public VolumeWatcher() => _timer.Tick += (_, _) =>
    {
        var now = Volumes();
        if (now.SequenceEqual(_known)) return;
        _known = now;
        Changed?.Invoke();
    };

    public void Start()
    {
        _known = Volumes();
        _timer.Start();
    }

    public void Dispose() => _timer.Stop();

    private static string[] Volumes()
    {
        try { return [.. Directory.EnumerateFileSystemEntries("/Volumes").Order(StringComparer.Ordinal)]; }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }
}
