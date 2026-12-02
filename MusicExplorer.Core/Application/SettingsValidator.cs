using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Domain.Services;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Application;

public sealed record ValidationResult(IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings)
{
    public bool IsValid => Errors.Count == 0;
}

/// <summary>実行前に設定の矛盾や危険な組み合わせをチェックする</summary>
public static class SettingsValidator
{
    public static ValidationResult Validate(AppSettings s, IPathResolver resolver, bool checkWritable = true)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        bool writes = s.Mode != OperationMode.DryRun;

        if (string.IsNullOrWhiteSpace(s.InputDirectory))
            errors.Add("入力フォルダを指定してください。");
        else if (!Directory.Exists(s.InputDirectory))
            errors.Add($"入力フォルダが見つかりません: {s.InputDirectory}");

        bool hasOutput = !string.IsNullOrWhiteSpace(s.OutputDirectory);
        if (writes && !hasOutput)
            errors.Add("COPY / MOVE では保存先フォルダを指定してください。");

        if (hasOutput && !string.IsNullOrWhiteSpace(s.InputDirectory) && !IsRooted(s.OutputDirectory))
            errors.Add("保存先フォルダはドライブ名から始まるフルパスで指定してください。");

        if (hasOutput && !string.IsNullOrWhiteSpace(s.InputDirectory) && IsRooted(s.OutputDirectory) && IsRooted(s.InputDirectory))
        {
            if (PathUtil.PathEquals(s.InputDirectory, s.OutputDirectory))
            {
                if (s.Mode == OperationMode.Move && s.AllowInPlaceMove)
                    warnings.Add("入力フォルダと保存先フォルダが同じです（その場直接移動モードでフォルダ構成を再構築します）。");
                else if (writes)
                    errors.Add("入力フォルダと保存先フォルダが同じです。別のフォルダを指定するか、「詳細オプション」で「同じフォルダ内でその場直接移動を許可」をオンにしてください。");
                else
                    warnings.Add("入力フォルダと保存先フォルダが同じです。");
            }
            else if (PathUtil.IsSameOrUnder(s.OutputDirectory, s.InputDirectory))
                warnings.Add("保存先フォルダが入力フォルダの中にあります（保存先フォルダはスキャン対象から除外します）。");
        }

        if (!string.IsNullOrWhiteSpace(s.TrashDirectory))
        {
            if (!IsRooted(s.TrashDirectory))
                errors.Add("重複の退避先はフルパスで指定してください。");
            else
            {
                if (IsRooted(s.InputDirectory) && PathUtil.PathEquals(s.TrashDirectory, s.InputDirectory))
                    errors.Add("重複の退避先が入力フォルダと同じです。");
                if (hasOutput && IsRooted(s.OutputDirectory) && PathUtil.PathEquals(s.TrashDirectory, s.OutputDirectory))
                    errors.Add("重複の退避先が保存先フォルダと同じです。");
            }
        }

        if (string.IsNullOrWhiteSpace(s.FolderTemplate))
            errors.Add("フォルダ構成テンプレートを入力してください。");
        else
        {
            var unknown = resolver.FindUnknownVariables(s.FolderTemplate);
            if (unknown.Count > 0)
                errors.Add($"フォルダ構成テンプレートに使えない変数があります: {string.Join(" ", unknown)}");
        }

        if (!string.IsNullOrWhiteSpace(s.FileNameTemplate))
        {
            var unknown = resolver.FindUnknownVariables(s.FileNameTemplate);
            if (unknown.Count > 0)
                errors.Add($"ファイル名テンプレートに使えない変数があります: {string.Join(" ", unknown)}");
            if (!s.FileNameTemplate.Contains("{name}")
                && !s.FileNameTemplate.Contains("{title}")
                && !s.FileNameTemplate.Contains("{track}"))
                warnings.Add("ファイル名テンプレートに {title} / {track} / {name} が無いと、同じ名前になった曲に _001 のような連番が付きます。");
        }

        if ((s.ExportEmbeddedCoverArt || s.StandardizeCoverFileName) && string.IsNullOrWhiteSpace(s.CoverArtBaseName))
            errors.Add("ジャケット画像の書き出し名（例: cover や folder）を指定してください。");

        if (s.FilterStartYear.HasValue && s.FilterEndYear.HasValue && s.FilterStartYear > s.FilterEndYear)
            errors.Add("発売年フィルタの開始年が終了年より後になっています。");

        if (s.MaxDegreeOfParallelism is < 1 or > 32)
            errors.Add("並列数は 1〜32 の範囲で指定してください。");

        if (writes && checkWritable && hasOutput && errors.Count == 0)
        {
            var problem = CheckWritable(s.OutputDirectory);
            if (problem != null) errors.Add(problem);
            if (!string.IsNullOrWhiteSpace(s.TrashDirectory))
            {
                problem = CheckWritable(s.TrashDirectory);
                if (problem != null) errors.Add(problem);
            }
        }

        return new ValidationResult(errors, warnings);
    }

    private static bool IsRooted(string path)
    {
        try { return Path.IsPathFullyQualified(path); }
        catch { return false; }
    }

    /// <summary>書き込み可能か確認する（未作成フォルダは作成せず、存在する最も近い親フォルダで検証する）</summary>
    public static string? CheckWritable(string directory)
    {
        try
        {
            var probeDir = Path.GetFullPath(directory);
            while (!Directory.Exists(probeDir))
            {
                var parent = Path.GetDirectoryName(probeDir);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, probeDir, StringComparison.OrdinalIgnoreCase))
                    return $"保存先のドライブまたは親フォルダが見つかりません: {directory}";
                probeDir = parent;
            }
            var probe = Path.Combine(probeDir, $".musicexplorer_write_test_{Guid.NewGuid():N}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return null;
        }
        catch (Exception ex)
        {
            return $"フォルダに書き込めません: {directory}（{ex.Message}）";
        }
    }
}
