using MusicExplorer.Domain.Entities;

namespace MusicExplorer.Domain.Services;

public sealed record PathOptions(
    string OutputRoot,
    string FolderTemplate,
    string FileNameTemplate = "",
    string NoMetadataFolderName = "");

/// <summary>テンプレートから出力先パスを解決するサービス</summary>
public interface IPathResolver
{
    /// <summary>楽曲の出力先フルパスを返す</summary>
    string Resolve(TrackAsset asset, PathOptions options);

    /// <summary>テンプレート中の未対応の {変数} を返す</summary>
    IReadOnlyList<string> FindUnknownVariables(string template);
}
