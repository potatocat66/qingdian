using System.IO.Compression;

namespace WinuiClicker;

/// <summary>
/// 安全解包：只接受
///   1) 顶层的 *.json / manifest.txt
///   2) screenshots/ 下的图片（*.png / *.jpg / *.jpeg / *.bmp）
/// 拒绝路径穿越（..）、绝对路径、盘符、其它子目录，并限制条目数与总大小。
/// </summary>
public static class SafePackage
{
    public const int MaxEntries = 500;
    public const long MaxTotalBytes = 64L * 1024 * 1024;     // 64 MB
    public const long MaxSingleFileBytes = 8L * 1024 * 1024;  // 8 MB

    private static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".bmp" };

    public static bool TryExtract(string zipPath, string destination, out string? error)
    {
        error = null;

        try
        {
            using var archive = ZipFile.OpenRead(zipPath);

            if (archive.Entries.Count == 0)
            {
                error = "压缩包是空的";
                return false;
            }

            if (archive.Entries.Count > MaxEntries)
            {
                error = $"压缩包条目过多（{archive.Entries.Count} > {MaxEntries}）";
                return false;
            }

            var plan = new List<(ZipArchiveEntry Entry, string Relative)>();
            long total = 0;

            foreach (var entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;   // 目录项

                var raw = entry.FullName;
                var normalized = raw.Replace('\\', '/');

                if (normalized.Contains("..", StringComparison.Ordinal) ||
                    normalized.StartsWith('/') ||
                    normalized.Contains(':'))
                {
                    error = $"压缩包含有非法路径：{raw}";
                    return false;
                }

                string relative;
                var slash = normalized.IndexOf('/');

                if (slash >= 0)
                {
                    // 只允许 screenshots/ 一层，且必须是图片
                    var folder = normalized[..slash];
                    var fileName = normalized[(slash + 1)..];

                    if (!string.Equals(folder, "screenshots", StringComparison.OrdinalIgnoreCase) ||
                        fileName.Contains('/'))
                    {
                        error = $"压缩包含有非法路径：{raw}";
                        return false;
                    }

                    if (!IsImage(fileName))
                    {
                        error = $"截图目录里只允许图片：{raw}";
                        return false;
                    }

                    relative = "screenshots/" + fileName;
                }
                else
                {
                    var isManifest = string.Equals(entry.Name, "manifest.txt", StringComparison.OrdinalIgnoreCase);
                    var isJson = entry.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
                    if (!isManifest && !isJson)
                    {
                        error = $"压缩包含有不支持的文件：{raw}";
                        return false;
                    }

                    relative = entry.Name;
                }

                if (entry.Length > MaxSingleFileBytes)
                {
                    error = $"文件过大：{raw}（{entry.Length / 1024 / 1024} MB）";
                    return false;
                }

                total += entry.Length;
                if (total > MaxTotalBytes)
                {
                    error = "压缩包解压后过大";
                    return false;
                }

                plan.Add((entry, relative));
            }

            if (plan.Count == 0)
            {
                error = "压缩包里没有可用文件";
                return false;
            }

            Directory.CreateDirectory(destination);
            foreach (var (entry, relative) in plan)
            {
                var target = Path.Combine(destination, relative.Replace('/', Path.DirectorySeparatorChar));
                var parent = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                entry.ExtractToFile(target, overwrite: true);
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            Log.Write("[安全解包] 失败: " + ex);
            return false;
        }
    }

    private static bool IsImage(string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ImageExtensions.Contains(ext);
    }
}
