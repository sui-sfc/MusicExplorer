using System.Text;
using MusicExplorer.Application;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Tests;

public sealed class CustomLyricsTests
{
    [Fact]
    public async Task Attach_CopiesNextToTrack_MovesOldLyricsAway_AndUndoRestores()
    {
        using var tmp = new TempDir();
        var track = AudioTestFactory.CreateTaggedWav(tmp.Combine("lib", "A", "01 - Song.wav"),
            title: "Song", artist: "A", albumArtist: "A", album: "Al", year: 2024, sampleSeed: 51);
        var oldLrc = Path.Combine(Path.GetDirectoryName(track)!, "01 - Song.lrc");
        var oldTxt = Path.Combine(Path.GetDirectoryName(track)!, "01 - Song.wav.txt");
        File.WriteAllText(oldLrc, "[00:01.00] old synced\n", Encoding.UTF8);
        File.WriteAllText(oldTxt, "old plain\n", Encoding.UTF8);
        var mine = tmp.Combine("my_lyrics", "自作.lrc");
        Directory.CreateDirectory(Path.GetDirectoryName(mine)!);
        File.WriteAllText(mine, "[00:01.00] my own lyrics\n", Encoding.UTF8);

        var (_, assets, journal, history, _) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;
        var service = new CustomLyricsService(journal);
        var backupRoot = tmp.Combine("backup");

        var res = await service.AttachAsync(track, mine, backupRoot);

        Assert.False(res.Unchanged);
        Assert.Equal(oldLrc, res.LyricsPath);
        Assert.Contains("my own lyrics", File.ReadAllText(oldLrc, Encoding.UTF8));
        Assert.False(File.Exists(oldTxt));                         // 別の歌詞が使われないよう退避
        Assert.True(File.Exists(mine));                            // 選んだファイルは残す
        Assert.Equal(2, res.MovedAway.Count);                      // 上書き・削除せず退避
        Assert.All(res.MovedAway, p => Assert.True(File.Exists(p)));
        Assert.Contains(res.MovedAway, p => File.ReadAllText(p, Encoding.UTF8).Contains("old synced"));

        // 同じ歌詞をもう一度選んでも何もしない
        var again = await service.AttachAsync(track, mine, backupRoot);
        Assert.True(again.Unchanged);

        // 元に戻すと前の歌詞に戻る
        var undo = await new UndoService(journal, history).UndoAsync(res.RunId!, outputRoot: null);
        Assert.Equal(0, undo.Failed);
        Assert.Contains("old synced", File.ReadAllText(oldLrc, Encoding.UTF8));
        Assert.Equal("old plain\n", File.ReadAllText(oldTxt, Encoding.UTF8));
    }

    [Fact]
    public async Task Attach_RejectsUnsupportedFiles_AndUsesPickedExtension()
    {
        using var tmp = new TempDir();
        var track = AudioTestFactory.CreateTaggedWav(tmp.Combine("lib", "02 - Plain.wav"),
            title: "Plain", artist: "A", albumArtist: "A", album: "Al", year: 2024, sampleSeed: 52);
        var service = new CustomLyricsService(null);

        var doc = tmp.Combine("x.docx");
        File.WriteAllText(doc, "x");
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AttachAsync(track, doc, tmp.Combine("b")));

        var txt = tmp.Combine("words.TXT");
        File.WriteAllText(txt, "plain words\n");
        var res = await service.AttachAsync(track, txt, tmp.Combine("b"));
        Assert.Equal(Path.Combine(Path.GetDirectoryName(track)!, "02 - Plain.txt"), res.LyricsPath);
        Assert.Empty(res.MovedAway);
    }
}
