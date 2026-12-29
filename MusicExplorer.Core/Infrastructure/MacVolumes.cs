using System.Diagnostics;
using System.Xml;
using System.Xml.Linq;

namespace MusicExplorer.Infrastructure;

/// <summary>
/// macOS の取り外せるドライブ（USB 接続のプレイヤー・SD カード）。
/// .NET の DriveInfo では取り外せるメディアかどうかが分からないため、diskutil で確かめる。
/// </summary>
public static class MacVolumes
{
    private const string MountRoot = "/Volumes";

    public static IEnumerable<DriveInfo> Removable() =>
        new DirectoryInfo(MountRoot).EnumerateDirectories()
            .Where(v => v.LinkTarget == null) // 起動ディスクは「/」へのリンク
            .Where(v => IsRemovable(v.FullName))
            .Select(v => new DriveInfo(v.FullName));

    private static bool IsRemovable(string mountPoint)
    {
        try
        {
            var psi = new ProcessStartInfo("/usr/sbin/diskutil") { RedirectStandardOutput = true, UseShellExecute = false };
            foreach (var a in new[] { "info", "-plist", mountPoint }) psi.ArgumentList.Add(a);
            using var process = Process.Start(psi)!;
            var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(5000))
            {
                process.Kill();
                return false;
            }
            return IsRemovableMedia(output.Result);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }

    /// <summary>diskutil info -plist の結果で、取り外せるメディアか。外付けの SSD / HDD と、開いているディスクイメージ（.dmg）は含まない</summary>
    public static bool IsRemovableMedia(string plist)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(plist), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
            var keys = XDocument.Load(reader).Descendants("key").ToList();
            XElement? Value(string key) => keys.FirstOrDefault(k => k.Value == key)?.ElementsAfterSelf().FirstOrDefault();
            // macOS はディスクイメージも「取り外せるメディア」と答える
            return Value("RemovableMedia")?.Name.LocalName == "true" && Value("BusProtocol")?.Value != "Disk Image";
        }
        catch (XmlException) { return false; }
    }
}
