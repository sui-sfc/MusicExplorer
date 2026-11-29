using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Services;
using MusicExplorer.Domain.ValueObjects;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Tests;

public sealed class NormalizerAndPathTests
{
    [Fact]
    public void Normalizer_AppliesCustomAndBuiltinMappings()
    {
        var cfg = new MappingConfig
        {
            Artist = new(StringComparer.OrdinalIgnoreCase)
            {
                ["Miles Davis"] = "Miles Davis",
                ["Miles Davis Sextet"] = "Miles Davis (Sextet)",
            },
            Genre = new(StringComparer.OrdinalIgnoreCase)
            {
                ["Hard Bop"] = "Jazz",
            },
            Label = new(StringComparer.OrdinalIgnoreCase)
            {
                ["Blue Note Records"] = "Blue Note",
            },
        };
        var n = new Normalizer(cfg);

        // 長いキーが先に一致する
        Assert.Equal("Miles Davis (Sextet)", n.NormalizeArtist("Miles Davis Sextet Live"));
        Assert.Equal("Jazz", n.NormalizeGenre("Hard Bop"));
        Assert.Equal("J-Pop", n.NormalizeGenre("JPOP")); // 組み込みマッピング
        Assert.Equal("Blue Note", n.NormalizeLabel("Blue Note Records Japan"));
    }

    [Fact]
    public void Normalizer_SanitizesInvalidCharsAndReservedNames()
    {
        var n = new Normalizer();
        Assert.Equal("AC_DC Live_1979", n.SanitizeForPath("AC/DC   Live:1979... "));
        Assert.Equal("_CON", n.SanitizeForPath("CON"));
        Assert.Equal("Unknown", n.SanitizeForPath("   ...  "));
    }

    [Fact]
    public void PathResolver_OmitsDiscFolderForSingleDisc_AndIncludesForMultiDisc()
    {
        var resolver = new PathResolver(new Normalizer());
        var opts = new PathOptions("/music", "{albumartist}/{year} - {album}/{disc_folder}", "{track} - {title}");

        var single = new TrackAsset
        {
            SourcePath = "/in/raw.flac",
            NormalizedAlbumArtist = "Miles Davis",
            NormalizedArtist = "Miles Davis",
            Metadata = new AudioMetadata
            {
                Title = "So What",
                Album = "Kind of Blue",
                Year = 1959,
                TrackNumber = 1,
                DiscNumber = 1,
                DiscTotal = 1,
            },
        };
        var singlePath = resolver.Resolve(single, opts);
        Assert.Equal(Path.Combine("/music", "Miles Davis", "1959 - Kind of Blue", "01 - So What.flac"), singlePath);

        var multi = new TrackAsset
        {
            SourcePath = "/in/raw2.flac",
            NormalizedAlbumArtist = "Pink Floyd",
            NormalizedArtist = "Pink Floyd",
            Metadata = new AudioMetadata
            {
                Title = "Comfortably Numb",
                Album = "The Wall",
                Year = 1979,
                TrackNumber = 6,
                DiscNumber = 2,
                DiscTotal = 2,
            },
        };
        var multiPath = resolver.Resolve(multi, opts);
        Assert.Equal(Path.Combine("/music", "Pink Floyd", "1979 - The Wall", "Disc 2", "06 - Comfortably Numb.flac"), multiPath);
    }

    [Fact]
    public void PathResolver_ResolvesAudiophileQualityAndSpecAndInitial()
    {
        var resolver = new PathResolver(new Normalizer());
        var opts = new PathOptions("/music", "{quality}/{initial}/{albumartist}/{year} - {album} [{spec}]", "");

        var hiRes = new TrackAsset
        {
            SourcePath = "/in/01_Track.flac",
            NormalizedAlbumArtist = "The Beatles",
            Metadata = new AudioMetadata
            {
                Album = "Abbey Road",
                Year = 1969,
                FormatLabel = "FLAC",
                SampleRate = 96000,
                BitDepth = 24,
                IsLossless = true,
            },
        };
        Assert.Equal(
            Path.Combine("/music", "HiRes", "B", "The Beatles", "1969 - Abbey Road [24bit-96kHz]", "01_Track.flac"),
            resolver.Resolve(hiRes, opts));

        var dsd = new TrackAsset
        {
            SourcePath = "/in/01_Track.dsf",
            NormalizedAlbumArtist = "坂本龍一",
            Metadata = new AudioMetadata
            {
                Album = "1996",
                Year = 1996,
                FormatLabel = "DSF",
                SampleRate = 2822400,
                BitDepth = 1,
                IsLossless = true,
            },
        };
        Assert.Equal(
            Path.Combine("/music", "DSD", "漢字", "坂本龍一", "1996 - 1996 [DSD64]", "01_Track.dsf"),
            resolver.Resolve(dsd, opts));
    }

    [Fact]
    public void PathResolver_RoutesUntaggedTracksToNoMetadataFolder()
    {
        var resolver = new PathResolver(new Normalizer());
        var asset = new TrackAsset { SourcePath = "/in/mystery.flac", Metadata = null };
        var path = resolver.Resolve(asset, new PathOptions("/music", "{albumartist}/{album}", "", "_Untagged"));
        Assert.Equal(Path.Combine("/music", "_Untagged", "mystery.flac"), path);
    }

    [Fact]
    public void PathResolver_FindsUnknownVariables()
    {
        var resolver = new PathResolver(new Normalizer());
        var unknown = resolver.FindUnknownVariables("{albumartist}/{bogus}/{year}/{foo}");
        Assert.Equal(["{bogus}", "{foo}"], unknown);
    }
}
