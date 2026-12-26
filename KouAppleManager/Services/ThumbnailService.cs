using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using KouAppleManager.Models;

namespace KouAppleManager.Services;

public sealed class ThumbnailService
{
    private static readonly HttpClient Http = CreateHttpClient();

    public async Task LoadAppIconAsync(DeviceApp app, CancellationToken cancellationToken = default)
    {
        if (app.Thumbnail is not null) return;
        var cacheDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KouAppleManager", "Cache", "Icons");
        Directory.CreateDirectory(cacheDirectory);
        var fileName = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(app.BundleId))) + ".img";
        var cachePath = Path.Combine(cacheDirectory, fileName);
        if (File.Exists(cachePath) && new FileInfo(cachePath).Length > 0)
        {
            app.Thumbnail = LoadBitmap(cachePath);
            if (app.Thumbnail is not null) return;
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            string? artworkUrl = null;
            foreach (var country in new[] { "cn", "us" })
            {
                var lookup = $"https://itunes.apple.com/lookup?bundleId={Uri.EscapeDataString(app.BundleId)}&country={country}";
                using var document = JsonDocument.Parse(await Http.GetStringAsync(lookup, timeout.Token));
                if (!document.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0) continue;
                var result = results[0];
                artworkUrl = GetJsonString(result, "artworkUrl512") ?? GetJsonString(result, "artworkUrl100") ?? GetJsonString(result, "artworkUrl60");
                if (!string.IsNullOrWhiteSpace(artworkUrl)) break;
            }
            if (string.IsNullOrWhiteSpace(artworkUrl)) return;
            var bytes = await Http.GetByteArrayAsync(artworkUrl, timeout.Token);
            if (bytes.Length == 0) return;
            await File.WriteAllBytesAsync(cachePath, bytes, timeout.Token);
            app.Thumbnail = LoadBitmap(cachePath);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        catch (HttpRequestException) { }
        catch (JsonException) { }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public ImageSource? LoadLocalThumbnail(string localPath, MediaKind kind)
    {
        if (!File.Exists(localPath)) return null;
        var extension = Path.GetExtension(localPath).ToLowerInvariant();
        try
        {
            if (extension is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp" or ".tif" or ".tiff")
                return LoadBitmap(localPath);
            if (extension == ".epub") return LoadEpubCover(localPath) ?? LoadShellThumbnail(localPath);
            return LoadShellThumbnail(localPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or COMException or ArgumentException)
        {
            return null;
        }
    }

    private static BitmapSource? LoadBitmap(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            using var stream = new MemoryStream(bytes, writable: false);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.DecodePixelWidth = 512;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static BitmapSource? LoadEpubCover(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var containerEntry = archive.GetEntry("META-INF/container.xml");
        if (containerEntry is null) return null;
        XDocument container;
        using (var stream = containerEntry.Open()) container = XDocument.Load(stream);
        var rootFile = container.Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile")?.Attribute("full-path")?.Value;
        if (string.IsNullOrWhiteSpace(rootFile)) return null;
        var packageEntry = archive.GetEntry(rootFile);
        if (packageEntry is null) return null;
        XDocument package;
        using (var stream = packageEntry.Open()) package = XDocument.Load(stream);

        string? coverPath = null;
        var manifestItems = package.Descendants().Where(e => e.Name.LocalName == "item").ToList();
        var coverItem = manifestItems.FirstOrDefault(item => item.Attribute("properties")?.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("cover-image") == true);
        if (coverItem is not null) coverPath = coverItem.Attribute("href")?.Value;
        if (string.IsNullOrWhiteSpace(coverPath))
        {
            var coverId = package.Descendants().FirstOrDefault(e => e.Name.LocalName == "meta" && e.Attribute("name")?.Value == "cover")?.Attribute("content")?.Value;
            coverPath = manifestItems.FirstOrDefault(item => item.Attribute("id")?.Value == coverId)?.Attribute("href")?.Value;
        }
        if (string.IsNullOrWhiteSpace(coverPath)) return null;
        var baseDirectory = Path.GetDirectoryName(rootFile)?.Replace('\\', '/');
        var entryPath = Uri.UnescapeDataString(string.IsNullOrWhiteSpace(baseDirectory) ? coverPath : $"{baseDirectory}/{coverPath}");
        entryPath = entryPath.Replace("\\", "/").TrimStart('/');
        while (entryPath.Contains("../", StringComparison.Ordinal))
        {
            var marker = entryPath.IndexOf("../", StringComparison.Ordinal);
            var previousSlash = entryPath.LastIndexOf('/', Math.Max(0, marker - 2));
            entryPath = previousSlash >= 0 ? entryPath.Remove(previousSlash, marker + 3 - previousSlash) : entryPath.Replace("../", string.Empty);
        }
        var cover = archive.GetEntry(entryPath);
        if (cover is null) return null;
        using var coverStream = cover.Open();
        using var memory = new MemoryStream();
        coverStream.CopyTo(memory);
        memory.Position = 0;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = memory;
        bitmap.DecodePixelWidth = 512;
        bitmap.EndInit();
        bitmap.Freeze();
        return bitmap;
    }

    private static BitmapSource? LoadShellThumbnail(string path)
    {
        var factory = (IShellItemImageFactory?)null;
        var bitmapHandle = IntPtr.Zero;
        try
        {
            var shellItemGuid = typeof(IShellItemImageFactory).GUID;
            var result = SHCreateItemFromParsingName(path, IntPtr.Zero, ref shellItemGuid, out factory);
            if (result != 0 || factory is null) return null;
            var size = new NativeSize(256, 256);
            result = factory.GetImage(size, SIIGBF.SIIGBF_RESIZETOFIT | SIIGBF.SIIGBF_BIGGERSIZEOK, out bitmapHandle);
            if (result != 0 || bitmapHandle == IntPtr.Zero) return null;
            var bitmap = Imaging.CreateBitmapSourceFromHBitmap(bitmapHandle, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            return bitmap;
        }
        finally
        {
            if (bitmapHandle != IntPtr.Zero) DeleteObject(bitmapHandle);
            if (factory is not null) Marshal.ReleaseComObject(factory);
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("KouAppleManager/1.0");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json, image/*, */*");
        return client;
    }

    private static string? GetJsonString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindingContext, ref Guid riid, out IShellItemImageFactory? shellItem);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr value);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct NativeSize(int width, int height)
    {
        public readonly int Width = width;
        public readonly int Height = height;
    }

    [Flags]
    private enum SIIGBF
    {
        SIIGBF_RESIZETOFIT = 0x0,
        SIIGBF_BIGGERSIZEOK = 0x1,
        SIIGBF_MEMORYONLY = 0x2,
        SIIGBF_ICONONLY = 0x4,
        SIIGBF_THUMBNAILONLY = 0x8
    }

    [ComImport]
    [Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(NativeSize size, SIIGBF flags, out IntPtr bitmapHandle);
    }
}
