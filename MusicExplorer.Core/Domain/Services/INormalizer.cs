namespace MusicExplorer.Domain.Services;

/// <summary>アーティスト・ジャンル・レーベル名の表記ゆれを正規化するサービス</summary>
public interface INormalizer
{
    string NormalizeArtist(string? rawArtist);
    string NormalizeGenre(string? rawGenre);
    string NormalizeLabel(string? rawLabel);

    /// <summary>テンプレート変数の値をファイル名・フォルダ名として安全な文字列にする</summary>
    string SanitizeForPath(string value);
}
