using MusicExplorer.Application;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Tests;

public sealed class TagManagementTests
{
    [Fact]
    public void MusicBrainzClient_ParsesJapaneseAliasesAndWorkRecordingCredits()
    {
        const string sampleJson = """
        {
          "id": "11111111-2222-3333-4444-555555555555",
          "title": "ペルソナ5 オリジナル・サウンドトラック",
          "country": "JP",
          "date": "2017-01-17",
          "artist-credit": [
            {
              "name": "Shoji Meguro",
              "artist": {
                "name": "Shoji Meguro",
                "aliases": [
                  { "name": "目黒将司", "locale": "ja", "primary": true }
                ]
              }
            }
          ],
          "label-info": [
            {
              "catalog-number": "LNCM-1175",
              "label": { "name": "Mastard Records" }
            }
          ],
          "media": [
            {
              "position": 1,
              "tracks": [
                {
                  "position": 1,
                  "title": "Wake Up, Get Up, Get Out There",
                  "length": 277000,
                  "recording": {
                    "title": "Wake Up, Get Up, Get Out There",
                    "relations": [
                      {
                        "type": "arranger",
                        "artist": {
                          "name": "Atsushi Kitajoh",
                          "aliases": [{ "name": "喜多條敦志", "locale": "ja", "primary": true }]
                        }
                      },
                      {
                        "type": "performance",
                        "work": {
                          "title": "Wake Up, Get Up, Get Out There",
                          "relations": [
                            {
                              "type": "composer",
                              "artist": {
                                "name": "Shoji Meguro",
                                "aliases": [{ "name": "目黒将司", "locale": "ja", "primary": true }]
                              }
                            },
                            {
                              "type": "lyricist",
                              "artist": { "name": "Benjamin Franklin" }
                            }
                          ]
                        }
                      }
                    ]
                  }
                }
              ]
            }
          ]
        }
        """;

        var rel = MusicBrainzClient.ParseReleaseDetailResponse(sampleJson);
        Assert.NotNull(rel);
        Assert.Equal("目黒将司", rel!.AlbumArtist);
        Assert.Equal("Mastard Records", rel.Label);
        Assert.Equal("LNCM-1175", rel.CatalogNumber);
        Assert.Equal(2017, rel.Year);
        Assert.Single(rel.Tracks);
        Assert.Equal("目黒将司", rel.Tracks[0].Composer);
        Assert.Equal("喜多條敦志", rel.Tracks[0].Arranger);
        Assert.Equal("Benjamin Franklin", rel.Tracks[0].Lyricist);
    }

    [Fact]
    public void CreditTextParser_ParsesJapaneseAndVgmdbStyleCreditsAndTrackRanges()
    {
        const string pasted = """
        M-01 恋愛サーキュレーション
          作詞：meg rock / 作曲・編曲：神前暁 / 歌：千石撫子 (CV.花澤香菜)
        M-02~03
          Composed by 目黒将司 / Arranged by 喜多條敦志 / Lyrics by 西森英行
        作曲：澤野弘之 (04, 05)
        """;

        var parsed = CreditTextParser.Parse(pasted, "テスト盤");
        Assert.Equal(5, parsed.Tracks.Count);

        var t1 = parsed.Tracks.Single(t => t.TrackNumber == 1);
        Assert.Equal("恋愛サーキュレーション", t1.Title);
        Assert.Equal("meg rock", t1.Lyricist);
        Assert.Equal("神前暁", t1.Composer);
        Assert.Equal("神前暁", t1.Arranger);
        Assert.Equal("千石撫子 (CV.花澤香菜)", t1.Artist);

        var t2 = parsed.Tracks.Single(t => t.TrackNumber == 2);
        var t3 = parsed.Tracks.Single(t => t.TrackNumber == 3);
        Assert.Equal("目黒将司", t2.Composer);
        Assert.Equal("喜多條敦志", t2.Arranger);
        Assert.Equal("西森英行", t3.Lyricist);

        var t4 = parsed.Tracks.Single(t => t.TrackNumber == 4);
        var t5 = parsed.Tracks.Single(t => t.TrackNumber == 5);
        Assert.Equal("澤野弘之", t4.Composer);
        Assert.Equal("澤野弘之", t5.Composer);
    }

    [Fact]
    public async Task TagCleanupService_DetectsSpaceAndCvVariants_AndFixesSplitAndVariousAlbumArtists()
    {
        using var tmp = new TempDir();
        var lib = tmp.Combine("anison_lib");

        // アルバム 1: 分裂した AlbumArtist + スペース揺れ / キャラ名・CV 揺れ
        var alb1 = Path.Combine(lib, "Alb1");
        var f1 = AudioTestFactory.CreateTaggedWav(Path.Combine(alb1, "01.wav"),
            title: "Song 1", artist: "雪ノ下雪乃 (CV.早見沙織)", albumArtist: "雪ノ下雪乃 (CV.早見沙織)",
            album: "「やはり俺の青春ラブコメはまちがっている。」キャラクターソング", year: 2013, trackNumber: 1, sampleSeed: 41);
        var f2 = AudioTestFactory.CreateTaggedWav(Path.Combine(alb1, "02.wav"),
            title: "Song 2", artist: "雪ノ下 雪乃(CV:早見 沙織)", albumArtist: "由比ヶ浜結衣 (CV.東山奈央)",
            album: "「やはり俺の青春ラブコメはまちがっている。」キャラクターソング", year: 2013, trackNumber: 2, sampleSeed: 42);
        var f3 = AudioTestFactory.CreateTaggedWav(Path.Combine(alb1, "03.wav"),
            title: "Song 3", artist: "早見沙織", albumArtist: "早見 沙織",
            album: "Solo Single", year: 2015, trackNumber: 1, sampleSeed: 43);

        // アルバム 2: Various Artists になっているゲーム OST
        var alb2 = Path.Combine(lib, "Alb2");
        var f4 = AudioTestFactory.CreateTaggedWav(Path.Combine(alb2, "01.wav"),
            title: "Last Surprise", artist: "Lyn", albumArtist: "Various Artists",
            album: "ペルソナ5 オリジナル・サウンドトラック", year: 2017, trackNumber: 1, sampleSeed: 44);
        var f5 = AudioTestFactory.CreateTaggedWav(Path.Combine(alb2, "02.wav"),
            title: "Life Will Change", artist: "Lyn", albumArtist: "Various Artists",
            album: "ペルソナ5 オリジナル・サウンドトラック", year: 2017, trackNumber: 2, sampleSeed: 45);

        // 作曲家スペース揺れ（"神前 暁" vs "神前暁"）をタグ書き込み
        var writer = new AtlTagWriter();
        writer.ApplyPatch(f1, new TagPatch { Composer = "神前 暁", Arranger = "神前 暁", Lyricist = "畑亜貴" });
        writer.ApplyPatch(f2, new TagPatch { Composer = "神前暁", Arranger = "神前暁" });
        writer.ApplyPatch(f4, new TagPatch { Composer = "目黒将司" });
        writer.ApplyPatch(f5, new TagPatch { Composer = "目黒将司" });

        var (useCase, assets, journal, history, _) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;
        await useCase.ExecuteAsync(new AppSettings { InputDirectory = lib, OutputDirectory = "", Mode = OperationMode.DryRun });

        var libSvc = new LibraryService(assets, new Normalizer(), new AtlMetadataExtractor());
        var tracks = await libSvc.LoadAsync();
        Assert.Equal(5, tracks.Count);

        var cleanup = new TagCleanupService();

        // 1) 作曲家のスペース有無揺れを検出（"神前 暁" / "神前暁" → "神前暁"）
        var compVariants = cleanup.DetectSpellingVariants(tracks, TagFieldKind.Composer, SpellingUnifyStrategy.RemoveJapaneseSpaces);
        Assert.Single(compVariants);
        Assert.Equal("神前暁", compVariants[0].SuggestedTarget);
        Assert.Equal(2, compVariants[0].TotalTrackCount);

        // 2) Artist の キャラ名/CV 揺れを検出（声優名に統一戦略で「早見沙織」にまとまる）
        var vaVariants = cleanup.DetectSpellingVariants(tracks, TagFieldKind.Artist, SpellingUnifyStrategy.PreferVoiceActor);
        Assert.Single(vaVariants);
        Assert.Equal("早見沙織", vaVariants[0].SuggestedTarget);
        Assert.Equal(3, vaVariants[0].TotalTrackCount); // 雪ノ下雪乃 (CV.早見沙織) + 雪ノ下 雪乃(CV:早見 沙織) + 早見沙織

        // 3) 標準 CV 書式統一戦略
        var cvStd = cleanup.DetectSpellingVariants(tracks, TagFieldKind.Artist, SpellingUnifyStrategy.StandardizeCvFormat);
        Assert.Single(cvStd);
        Assert.Equal("雪ノ下雪乃 (CV.早見沙織)", cvStd[0].SuggestedTarget);

        // 4) AlbumArtist 診断: Alb1 = SplitAcrossTracks, Alb2 = VariousArtists
        var aaIssues = cleanup.AnalyzeAlbumArtists(tracks);
        var splitIssue = Assert.Single(aaIssues, i => i.IssueKind == AlbumArtistIssueKind.SplitAcrossTracks);
        Assert.Contains("やはり俺の青春ラブコメはまちがっている。", splitIssue.Candidates);

        var vaIssue = Assert.Single(aaIssues, i => i.IssueKind == AlbumArtistIssueKind.VariousArtists);
        Assert.Contains("ペルソナ5", vaIssue.Candidates);
        Assert.Contains("目黒将司", vaIssue.Candidates);
    }

    [Fact]
    public async Task MetadataEnrichmentService_AppliesPatches_UndoRestores_AndDownloadsLyricsFromFetcher()
    {
        using var tmp = new TempDir();
        var lib = tmp.Combine("lib");
        var wav = AudioTestFactory.CreateTaggedWav(
            Path.Combine(lib, "01 - Opening.wav"),
            title: "紅蓮華", artist: "LiSA", albumArtist: "Various Artists",
            album: "鬼滅の刃", year: 2019, trackNumber: 1, sampleSeed: 55);

        var (useCase, assets, journal, history, _) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;
        using var tagHistory = new TagHistoryRepository(tmp.Combine("tag_history.db"));

        await useCase.ExecuteAsync(new AppSettings { InputDirectory = lib, OutputDirectory = "", Mode = OperationMode.DryRun });
        var libSvc = new LibraryService(assets, new Normalizer(), new AtlMetadataExtractor());
        var tracks = await libSvc.LoadAsync();
        var t = Assert.Single(tracks);

        var writer = new AtlTagWriter();
        var enrich = new MetadataEnrichmentService(writer, tagHistory, assets, new Normalizer(), journal);

        // 作曲・編曲・作詞・AlbumArtist を安全に書き込み
        var applyRes = await enrich.ApplyPatchesAsync(
            [(t.Asset, t.CurrentPath, new TagPatch
            {
                AlbumArtist = "LiSA",
                Composer    = "草野華余子",
                Arranger    = "江口亮",
                Lyricist    = "LiSA",
            })],
            "テスト補完",
            onlyFillEmpty: false);

        Assert.Equal(1, applyRes.UpdatedTracks);
        Assert.Equal(0, applyRes.FailedTracks);

        var afterRead = AtlMetadataExtractor.ExtractOne(wav).Data!;
        Assert.Equal("LiSA", afterRead.AlbumArtist);
        Assert.Equal("草野華余子", afterRead.Composer);
        Assert.Equal("江口亮", afterRead.Arranger);
        Assert.Equal("LiSA", afterRead.Lyricist);

        // Undo で元のタグへ復元されること
        var undoRes = await enrich.UndoLastTagBatchAsync();
        Assert.Equal(1, undoRes.RestoredTracks);
        var restored = AtlMetadataExtractor.ExtractOne(wav).Data!;
        Assert.Equal("Various Artists", restored.AlbumArtist);
        Assert.Null(restored.Composer);
        Assert.Null(restored.Arranger);

        // 歌詞自動ダウンロード（フェイク LRCLIB で同期歌詞 .lrc が上書き禁止で保存されること）
        var fakeFetcher = new FakeLyricsFetcher("[00:01.00] 強くなれる理由を知った\n", "強くなれる理由を知った\n");
        var dlRes = await enrich.DownloadLyricsBatchAsync(
            [t], fakeFetcher, skipIfAlreadyHasLyrics: true, preferSyncedLrc: true, alsoEmbedInAudioFile: false);

        Assert.Equal(1, dlRes.DownloadedSynced);
        var expectedLrc = Path.Combine(lib, "01 - Opening.lrc");
        Assert.True(File.Exists(expectedLrc));
        Assert.Contains("[00:01.00] 強くなれる理由を知った", File.ReadAllText(expectedLrc));

        // 2 回目は上書き禁止でスキップされること
        var dlAgain = await enrich.DownloadLyricsBatchAsync(
            [t], fakeFetcher, skipIfAlreadyHasLyrics: false, preferSyncedLrc: true);
        Assert.Equal(0, dlAgain.DownloadedSynced);
        Assert.Equal(1, dlAgain.Skipped);

        // ファイル名に Off Vocal を含む曲はフェッチャーを呼ばずスキップされること
        var instWav = AudioTestFactory.CreateTaggedWav(
            Path.Combine(lib, "02 - Opening (Off Vocal).wav"),
            title: "紅蓮華", artist: "LiSA", albumArtist: "LiSA",
            album: "鬼滅の刃", year: 2019, trackNumber: 2, sampleSeed: 56);
        await useCase.ExecuteAsync(new AppSettings { InputDirectory = lib, OutputDirectory = "", Mode = OperationMode.DryRun });
        var allTracks = await libSvc.LoadAsync();
        var instTrack = Assert.Single(allTracks, x => x.CurrentPath == instWav);
        var countingFetcher = new FakeLyricsFetcher("[00:01.00] dummy\n", "dummy\n");
        var instRes = await enrich.DownloadLyricsBatchAsync([instTrack], countingFetcher, skipIfAlreadyHasLyrics: true, preferSyncedLrc: true);
        Assert.Equal(0, countingFetcher.CallCount);
        Assert.Equal(1, instRes.Skipped);
        Assert.Equal(0, instRes.DownloadedSynced);
    }

    private sealed class FakeLyricsFetcher(string? synced, string? plain) : ILyricsFetcher
    {
        public int CallCount { get; private set; }
        public Task<LrclibResult?> FetchAsync(string title, string? artist, string? album, double durationSeconds, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult<LrclibResult?>(new LrclibResult(synced, plain, false, title, artist));
        }
    }
}
