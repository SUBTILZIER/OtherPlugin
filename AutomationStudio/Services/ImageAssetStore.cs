using System.IO;
using System.Security.Cryptography;

namespace AutomationStudioWpf.Services;

/// <summary>Only user-selected crops are stored. Names are content hashes so
/// undo, copy and different graphs can share immutable images without paths.</summary>
internal static class ImageAssetStore
{
    public const string Prefix = "asset://";
    public const int MaxAssetBytes = 32 * 1024 * 1024;
    private static string DirectoryPath => Path.Combine(GraphLibraryService.ResolveLibraryDirectory(), "Images");

    public static string Resolve(string? value, string baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        if (!value.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            return Path.IsPathRooted(value) ? value : Path.GetFullPath(value, Path.GetFullPath(baseDirectory));
        if (!TryGetName(value, out var name)) return "";
        return Path.Combine(DirectoryPath, name);
    }

    public static bool TryGetName(string value, out string name)
    {
        name = "";
        if (!value.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return false;
        var candidate = value[Prefix.Length..].ToLowerInvariant();
        if (candidate.Length is < 68 or > 69 || candidate[64..] is not (".png" or ".bmp" or ".jpg" or ".jpeg"))
            return false;
        if (candidate[..64].Any(c => !char.IsAsciiHexDigit(c))) return false;
        name = candidate;
        return true;
    }

    public static string Identify(ReadOnlySpan<byte> bytes, string extension)
    {
        if (bytes.Length is 0 or > MaxAssetBytes) throw new InvalidDataException("图片为空或超过 32 MB。");
        var uri = Prefix + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() + extension.ToLowerInvariant();
        if (!TryGetName(uri, out _)) throw new InvalidDataException("仅支持 PNG、BMP、JPEG 图片。");
        return uri;
    }

    public static string Store(ReadOnlySpan<byte> bytes, string extension = ".png")
    {
        var uri = Identify(bytes, extension);
        string dir = DirectoryPath;
        Directory.CreateDirectory(dir);
        if (File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("图片库目录是重定向路径，请检查资源目录。");
        string destination = Path.Combine(dir, uri[Prefix.Length..]);
        if (!File.Exists(destination))
        {
            string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(bytes);
                    file.Flush(true);
                }
                try { File.Move(temp, destination); }
                catch (IOException) when (File.Exists(destination)) { }
            }
            finally { File.Delete(temp); }
        }
        var info = new FileInfo(destination);
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.Length != bytes.Length ||
            !bytes.SequenceEqual(File.ReadAllBytes(destination)))
            throw new IOException("图片库已有同名文件但内容不符，请检查资源目录。");
        return uri;
    }
}
