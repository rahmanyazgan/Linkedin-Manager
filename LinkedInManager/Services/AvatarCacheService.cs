using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LinkedInManager.Services;

public static class AvatarCacheService
{
    public static string TempCacheDir => Path.Combine(Path.GetTempPath(), "linkedin_photo_cache");

    private static readonly SemaphoreSlim DiskLoadGate = new(4, 4);
    private static readonly ConcurrentDictionary<string, byte> CachedFiles = new(StringComparer.OrdinalIgnoreCase);
    private static volatile string? _indexedCacheDir;
    private static volatile string? _indexedCacheDirRaw;

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(10)
    };

    static AvatarCacheService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
    }

    public static Task WarmupIndexAsync(string cacheDir, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(cacheDir))
            return Task.CompletedTask;

        string normalizedDir = NormalizeDir(cacheDir);
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var files = new List<string>();
            if (Directory.Exists(normalizedDir))
            {
                try
                {
                    foreach (var file in Directory.EnumerateFiles(normalizedDir, "*.jpg"))
                    {
                        ct.ThrowIfCancellationRequested();
                        string name = Path.GetFileName(file);
                        if (!string.IsNullOrEmpty(name))
                            files.Add(name);
                    }
                }
                catch { }
            }

            CachedFiles.Clear();
            foreach (var name in files)
                CachedFiles[name] = 0;

            _indexedCacheDir = normalizedDir;
            _indexedCacheDirRaw = cacheDir;
        }, ct);
    }

    public static string GetCacheFileName(string key)
    {
        int maxBytes = Encoding.UTF8.GetMaxByteCount(key.Length);
        byte[]? rented = maxBytes > 512 ? new byte[maxBytes] : null;
        Span<byte> utf8 = rented is not null ? rented : stackalloc byte[512];
        int written = Encoding.UTF8.GetBytes(key, utf8);

        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(utf8[..written], hash);

        Span<char> name = stackalloc char[20];
        Convert.TryToHexStringLower(hash[..8], name, out _);
        name[16] = '.';
        name[17] = 'j';
        name[18] = 'p';
        name[19] = 'g';
        return new string(name);
    }

    public static string GetCacheFilePath(string cacheDir, string key) =>
        Path.Combine(cacheDir, GetCacheFileName(key));

    public static bool HasCachedPhoto(string cacheDir, string key)
    {
        if (string.IsNullOrWhiteSpace(cacheDir) || string.IsNullOrWhiteSpace(key))
            return false;

        if (IsIndexedFor(cacheDir))
        {
            if (CachedFiles.IsEmpty) return false;
            return CachedFiles.ContainsKey(GetCacheFileName(key));
        }

        return File.Exists(GetCacheFilePath(cacheDir, key));
    }

    public static ImageSource? LoadFromDisk(string cacheDir, string key)
    {
        if (string.IsNullOrWhiteSpace(cacheDir) || string.IsNullOrWhiteSpace(key)) return null;
        string fileName = GetCacheFileName(key);
        if (IsIndexedFor(cacheDir) && !CachedFiles.ContainsKey(fileName)) return null;

        string path = Path.Combine(cacheDir, fileName);
        if (!File.Exists(path)) return null;

        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            return bytes.Length > 0 ? DecodeBitmap(bytes) : null;
        }
        catch
        {
            return null;
        }
    }

    public static async Task<ImageSource?> LoadFromDiskAsync(string cacheDir, string key, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(cacheDir) || string.IsNullOrWhiteSpace(key) || ct.IsCancellationRequested)
            return null;

        string fileName = GetCacheFileName(key);
        if (IsIndexedFor(cacheDir) && !CachedFiles.ContainsKey(fileName))
            return null;

        bool entered = false;
        try
        {
            await DiskLoadGate.WaitAsync(ct).ConfigureAwait(false);
            entered = true;

            return await Task.Run(() =>
            {
                if (ct.IsCancellationRequested) return null;
                string path = Path.Combine(cacheDir, fileName);
                if (!File.Exists(path)) return null;
                byte[] bytes = File.ReadAllBytes(path);
                return bytes.Length > 0 ? DecodeBitmap(bytes) : null;
            }, ct).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (entered) DiskLoadGate.Release();
        }
    }

    public static async Task<ImageSource?> DownloadAndCacheAsync(string cacheDir, string key, string imageUrl, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(cacheDir) || string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(imageUrl))
            return null;

        try
        {
            byte[] bytes = await Http.GetByteArrayAsync(imageUrl, ct).ConfigureAwait(false);
            if (bytes.Length < 200) return null;

            Directory.CreateDirectory(cacheDir);
            string fileName = GetCacheFileName(key);
            string path = Path.Combine(cacheDir, fileName);
            await File.WriteAllBytesAsync(path, bytes, ct).ConfigureAwait(false);

            if (IsIndexedFor(cacheDir))
                CachedFiles[fileName] = 0;

            return DecodeBitmap(bytes);
        }
        catch
        {
            return null;
        }
    }

    public static void DeleteCachedPhoto(string cacheDir, string key)
    {
        if (string.IsNullOrWhiteSpace(cacheDir) || string.IsNullOrWhiteSpace(key)) return;
        string fileName = GetCacheFileName(key);
        if (IsIndexedFor(cacheDir))
            CachedFiles.TryRemove(fileName, out _);

        try
        {
            string path = Path.Combine(cacheDir, fileName);
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }

    public static void DeleteCachedPhotos(string cacheDir, IEnumerable<string> keys)
    {
        if (string.IsNullOrWhiteSpace(cacheDir)) return;
        foreach (var key in keys)
            DeleteCachedPhoto(cacheDir, key);
    }

    public static void ClearCache(string cacheDir)
    {
        if (string.IsNullOrWhiteSpace(cacheDir)) return;
        if (IsIndexedFor(cacheDir))
            CachedFiles.Clear();

        if (!Directory.Exists(cacheDir)) return;

        try
        {
            Directory.Delete(cacheDir, recursive: true);
        }
        catch
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(cacheDir, "*", SearchOption.AllDirectories))
                {
                    try { File.Delete(file); } catch { }
                }
                Directory.Delete(cacheDir, recursive: true);
            }
            catch { }
        }
    }

    private static bool IsIndexedFor(string cacheDir)
    {
        if (_indexedCacheDirRaw is string raw && string.Equals(raw, cacheDir, StringComparison.OrdinalIgnoreCase))
            return true;
        return _indexedCacheDir is string indexed &&
               string.Equals(indexed, NormalizeDir(cacheDir), StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeDir(string cacheDir) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(cacheDir));

    private static ImageSource DecodeBitmap(byte[] bytes)
    {
        using var ms = new MemoryStream(bytes, writable: false);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.StreamSource = ms;
        bmp.DecodePixelWidth = 48;
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }
}
