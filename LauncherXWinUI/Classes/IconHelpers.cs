using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Microsoft.UI.Xaml.Media;
using Windows.UI.Popups;
using System.Drawing;
using System.Drawing.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Microsoft.Graphics.Display;
using WinUIEx;
using System.Runtime.CompilerServices;

namespace LauncherXWinUI.Classes
{
    /// <summary>
    /// Class to get the icon of a file, folder, or website
    /// </summary>
    public static class IconHelpers
    {
        // Get a list of all image file extensions
        public static List<string> ImageFileExtensions = ImageCodecInfo.GetImageEncoders()
                                                            .Select(c => c.FilenameExtension)
                                                            .SelectMany(e => e.Split(';'))
                                                            .Select(e => e.Replace("*", "").ToLower())
                                                            .ToList();

        // ICON DISK CACHE (Issue #33/2 performance) --------------------------------------------
        // Extracting shell icons for every item on every launch is the main cause of slow loading
        // when there are many items. We cache each extracted icon as a PNG on disk keyed by a hash
        // of the source path, and reuse it on subsequent launches.

        /// <summary>
        /// Directory where cached icon PNGs are stored.
        /// </summary>
        public static string IconCacheDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LauncherX", "IconCache");

        private static string GetCacheFilePath(string key)
        {
            using (SHA1 sha = SHA1.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(key));
                string name = BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
                return Path.Combine(IconCacheDir, name + ".png");
            }
        }

        /// <summary>
        /// Loads a cached icon PNG for the given key if present. Returns null on miss.
        /// </summary>
        private static BitmapImage TryLoadCachedIcon(string key)
        {
            try
            {
                if (TryGetMemoryIcon(key, out BitmapImage inMemory) != null) return inMemory;
                string cachePath = GetCacheFilePath(key);
                if (File.Exists(cachePath))
                {
                    BitmapImage bmp = new BitmapImage();
                    // Decode at tile size: a 256px jumbo icon decoded at full size costs 4x the
                    // memory of the ~96px the card draws, and every cached icon is kept alive.
                    bmp.DecodePixelWidth = 128;
                    bmp.UriSource = new Uri(cachePath, UriKind.Absolute);
                    RememberIcon(key, bmp);
                    return bmp;
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// Saves a GDI bitmap to the icon cache as a PNG under the given key.
        /// </summary>
        private static void SaveIconToCache(string key, System.Drawing.Bitmap bitmap)
        {
            try
            {
                Directory.CreateDirectory(IconCacheDir);
                string cachePath = GetCacheFilePath(key);
                bitmap.Save(cachePath, System.Drawing.Imaging.ImageFormat.Png);
            }
            catch { }
        }

        /// <summary>
        /// Clears every cached icon so they are re-extracted next time (Issue #33: "re-cache" button).
        /// </summary>
        public static void ClearIconCache()
        {
            try { MemoryCache.Clear(); } catch { }
            try
            {
                if (Directory.Exists(IconCacheDir))
                {
                    Directory.Delete(IconCacheDir, true);
                }
                Directory.CreateDirectory(IconCacheDir);
            }
            catch { }
        }

        // The following 2 functions are modified from WinLaunch
        // The problem is this - when a file does not have a 256x256 icon,
        // WinAPI just retrieves the 48x48 icon and draws it in the top left corner, leading to this bug: https://github.com/Apollo199999999/LauncherX/issues/14

        /// <summary>
        /// Resuzes a Jumbo (256x256) icon with a 48x48 icon on the top left to the specified size, for files that do not have a 256x256 icon
        /// </summary>
        /// <param name="imgToResize">Jumbo icon</param>
        /// <param name="size">Final size to resize it to</param>
        /// <returns>System.Drawing.Bitmap</returns>
        private static System.Drawing.Bitmap ResizeJumbo(System.Drawing.Bitmap imgToResize, System.Drawing.Size size)
        {
            System.Drawing.Bitmap b = new System.Drawing.Bitmap(size.Width, size.Height);
            System.Drawing.Graphics g = System.Drawing.Graphics.FromImage((System.Drawing.Image)b);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.High;

            int sourceWidth = (int)(48 * Shell32.GetDPI(App.MainWindow) / 96);
            int sourceHeight = (int)(48 * Shell32.GetDPI(App.MainWindow) / 96);

            double WidthScale = ((double)size.Width / (double)sourceWidth);
            double HeightScale = ((double)size.Height / (double)sourceHeight);

            g.DrawImage(imgToResize, 0, 0, (int)(256 * WidthScale), (int)(256 * HeightScale));
            g.Dispose();

            return b;
        }

        /// <summary>
        /// Check whether a Jumbo icon is just a 48x48 icon at the top left 
        /// </summary>
        /// <param name="bitmap">Jumbo icon</param>
        /// <returns>Boolean telling you whether a Jumbo icon just contains a 48x48 icon at the top left</returns>
        private static bool IsScaledDown(System.Drawing.Bitmap bitmap)
        {
            System.Drawing.Color empty = System.Drawing.Color.FromArgb(0, 0, 0, 0);

            if (bitmap != null)
            {
                if (bitmap.Width <= 48)
                    return false;

                int checks = 5;
                double SmallImageSize = 48.0 * Shell32.GetDPI(App.MainWindow) / 96 + 1;
                double CheckDistance = (bitmap.Width - SmallImageSize) / (double)(checks + 1);

                for (int x = 0; x < checks + 1; x++)
                {
                    for (int y = 0; y < checks + 1; y++)
                    {
                        int xpos = (int)(SmallImageSize + (double)x * CheckDistance);
                        int ypos = (int)(SmallImageSize + (double)y * CheckDistance);
                        try
                        {
                            if (bitmap.GetPixel(xpos, ypos) != empty)
                            {
                                //not an empty pixel
                                return false;
                            }
                        }
                        catch { }
                    }
                }
            }

            return true;
        }

        // THANK GOD FOR STACKOVERFLOW: https://stackoverflow.com/questions/76640972/convert-system-drawing-icon-to-microsoft-ui-xaml-imagesource
        /// <summary>
        /// Converts System.Drawing.Bitmap to SoftwareBitmapSource
        /// </summary>
        /// <param name="bmp">Bitmap to convert</param>
        /// <returns>BitmapImage for Image Control</returns>
        private static async Task<BitmapImage> GetWinUI3BitmapSourceFromGdiBitmap(System.Drawing.Bitmap bmp)
        {
            if (bmp == null)
                return null;

            // get pixels as an array of bytes
            var data = bmp.LockBits(new System.Drawing.Rectangle(0, 0, bmp.Width, bmp.Height), System.Drawing.Imaging.ImageLockMode.ReadOnly, bmp.PixelFormat);
            var bytes = new byte[data.Stride * data.Height];
            Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            bmp.UnlockBits(data);

            // Create WriteableBitmap from byte array
            WriteableBitmap writableBitmap = new WriteableBitmap(bmp.Width, bmp.Height);
            await writableBitmap.PixelBuffer.AsStream().WriteAsync(bytes, 0, bytes.Length);

            // Convert WriteableBitmap to BitmapImage
            InMemoryRandomAccessStream inMemoryRandomAccessStream = new InMemoryRandomAccessStream();
            BitmapEncoder encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, inMemoryRandomAccessStream);
            Stream pixelStream = writableBitmap.PixelBuffer.AsStream();
            byte[] pixels = new byte[pixelStream.Length];
            // CA2022: Stream.ReadAsync may return fewer bytes than requested even on a
            // MemoryStream over a complete buffer — loop until the buffer is actually full.
            int totalRead = 0;
            while (totalRead < pixels.Length)
            {
                int read = await pixelStream.ReadAsync(pixels.AsMemory(totalRead));
                if (read <= 0) break; // stream exhausted defensively
                totalRead += read;
            }
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, (uint)writableBitmap.PixelWidth, (uint)writableBitmap.PixelHeight, 96.0, 96.0, pixels);
            await encoder.FlushAsync();
            BitmapImage bitmapImage = new BitmapImage();
            bitmapImage.SetSource(inMemoryRandomAccessStream);

            return bitmapImage;
        }

        /// <summary>
        /// IN-MEMORY ICON CACHE (performance pass).
        ///
        /// The disk cache below still re-created a fresh <c>BitmapImage</c>, re-hashed the path
        /// and hit the filesystem for EVERY tile on every load, tab switch and linked-folder
        /// refresh. Most of a launcher's reloads happen in one session, so the cheapest possible
        /// win is to hand back the SAME <c>BitmapImage</c> instance for the same key.
        ///
        /// A <c>BitmapImage</c> with a UriSource is decoded lazily and is safe to share between
        /// several <c>Image</c> controls (WinUI allows one ImageSource per property, not per
        /// control), so no copies are needed.
        /// </summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, BitmapImage> MemoryCache =
            new System.Collections.Concurrent.ConcurrentDictionary<string, BitmapImage>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Number of icons currently held in memory (diagnostics only).</summary>
        public static int MemoryCacheCount => MemoryCache.Count;

        private static BitmapImage TryGetMemoryIcon(string key, out BitmapImage icon)
        {
            icon = null;
            if (string.IsNullOrEmpty(key)) return null;
            return MemoryCache.TryGetValue(key, out icon) ? icon : null;
        }

        private static void RememberIcon(string key, BitmapImage icon)
        {
            if (icon == null || string.IsNullOrEmpty(key)) return;
            // Bounded: an unbounded dictionary of decoded bitmaps is a leak in a long session
            // (linked folders can rotate thousands of paths). Clearing wholesale is cheap and
            // the disk cache still backs every entry.
            if (MemoryCache.Count > 800) MemoryCache.Clear();
            MemoryCache[key] = icon;
        }

        /// <summary>
        /// Method to get the icon of a website
        /// </summary>
        /// <param name="websiteUrl">URL of the website</param>
        /// <returns></returns>
        public static BitmapImage GetWebsiteIcon(string websiteUrl)
        {
            string key = "__web__" + websiteUrl;
            BitmapImage inMemory = TryGetMemoryIcon(key, out BitmapImage remembered);
            if (inMemory != null) return remembered;

            // OFFLINE-FIRST: every launch used to hit Google's favicon service once per website
            // item (extra latency, mobile data, and a placeholder whenever the network was down).
            // The first successful download is written to the icon cache, so later launches never
            // touch the network.
            BitmapImage diskCached = TryLoadCachedIcon(key);
            if (diskCached != null) return diskCached;

            BitmapImage websiteIcon = new BitmapImage();

            // Fallback icon
            Uri defaultImageUri = new Uri(Path.GetFullPath(@"Resources\websitePlaceholder.png"), UriKind.Absolute);
            websiteIcon.ImageFailed += (s, e) =>
            {
                websiteIcon.UriSource = defaultImageUri;
            };
            // Try getting website icon
            Uri iconUri = new Uri("https://www.google.com/s2/favicons?sz=128&domain_url=" + websiteUrl, UriKind.Absolute);
            websiteIcon.UriSource = iconUri;

            RememberIcon(key, websiteIcon);
            _ = CacheWebsiteIconAsync(key, iconUri);
            return websiteIcon;
        }

        /// <summary>Persists a website favicon to the icon cache (fire-and-forget, never throws).</summary>
        private static async Task CacheWebsiteIconAsync(string key, Uri iconUri)
        {
            try
            {
                using (System.Net.Http.HttpClient http = new System.Net.Http.HttpClient
                {
                    Timeout = TimeSpan.FromSeconds(8)
                })
                {
                    byte[] bytes = await http.GetByteArrayAsync(iconUri).ConfigureAwait(false);
                    // Google answers with a tiny default globe when it has nothing: keep that too,
                    // it is still better than a network round trip on every launch.
                    if (bytes == null || bytes.Length < 128) return;
                    Directory.CreateDirectory(IconCacheDir);
                    string cachePath = GetCacheFilePath(key);
                    string tempPath = cachePath + ".tmp";
                    File.WriteAllBytes(tempPath, bytes);
                    File.Move(tempPath, cachePath, true);
                }
            }
            catch { }
        }

        /// <summary>
        /// Method to get the icon of a path, using Win32 methods
        /// </summary>
        /// <param name="path">Path to file/folder</param>
        /// <param name="isDirectory">Whether the path belongs to a folder</param>
        private async static Task<BitmapImage> GetPathIconWin32(string path, bool isDirectory)
        {
            // Check the disk cache first (Issue #33/2). Folders share one generic icon so we key
            // directories by a constant; files are keyed by their full path.
            string cacheKey = isDirectory ? "__folder__" + path : path;
            BitmapImage cached = TryLoadCachedIcon(cacheKey);
            if (cached != null)
            {
                return cached;
            }

            IntPtr hIcon = IntPtr.Zero;
            System.Drawing.Bitmap bitmapIcon = null;

            try
            {
                if (isDirectory)
                {
                    hIcon = Shell32.GetJumboIcon(Shell32.GetFolderIconIndex(path));
                }
                else
                {
                    hIcon = Shell32.GetJumboIcon(Shell32.GetFileIconIndex(path));
                }

                if (hIcon == IntPtr.Zero)
                {
                    // Icon extraction failed — return a placeholder-free null rather than
                    // dereferencing an invalid handle.
                    return null;
                }

                System.Drawing.Icon ico = (System.Drawing.Icon)System.Drawing.Icon.FromHandle(hIcon).Clone();
                bitmapIcon = ico.ToBitmap();
                ico.Dispose();

                // For some files, the 256x256 icon may not be available, and we need to account for that to prevent this bug: https://github.com/Apollo199999999/LauncherX/issues/14
                if (IsScaledDown(bitmapIcon))
                {
                    // Dispose the original oversized bitmap — replacing the reference used to
                    // leak one GDI Bitmap per affected item on every launch.
                    System.Drawing.Bitmap resized = ResizeJumbo(bitmapIcon, new System.Drawing.Size(200, 200));
                    bitmapIcon.Dispose();
                    bitmapIcon = resized;
                }

                // Persist to the disk cache for fast subsequent launches
                SaveIconToCache(cacheKey, bitmapIcon);

                // Convert Bitmap to BitmapImage
                BitmapImage fileIcon = await GetWinUI3BitmapSourceFromGdiBitmap(bitmapIcon);
                RememberIcon(cacheKey, fileIcon);

                return fileIcon;
            }
            finally
            {
                // Clean up even if extraction/conversion throws, so handles can't leak on the
                // error path (previously DestroyIcon/Dispose only ran on the success path).
                if (hIcon != IntPtr.Zero)
                {
                    try { Shell32.DestroyIcon(hIcon); } catch { }
                }
                if (bitmapIcon != null)
                {
                    try { bitmapIcon.Dispose(); } catch { }
                }
            }
        }


        /// <summary>
        /// Method to get the icon of a folder, using WinRT/WASDK APIs
        /// </summary>
        /// <param name="storageFolder">StorageFolder object storing the folder</param>
        /// <returns></returns>
        private async static Task<BitmapImage> GetFolderIconWinRT(StorageFolder storageFolder)
        {
            // Get the thumbnail of the folder
            StorageItemThumbnail thumbnail = await storageFolder.GetThumbnailAsync(ThumbnailMode.SingleItem, 256);
            BitmapImage bitmapImage = new BitmapImage();
            bitmapImage.SetSource(thumbnail);

            return bitmapImage;
        }

        /// <summary>
        /// One unified method that works with all folders, hidden or not, to get the icon of a folder
        /// </summary>
        /// <returns>BitmapImage that can be used directly with an image control</returns>
        public async static Task<BitmapImage> GetFolderIcon(string folderPath)
        {
            // CACHE-FIRST: a folder icon is stable, so the WinRT thumbnail (two async WinRT
            // calls, a handle and a decode) is only worth paying on a miss. It used to be paid
            // on EVERY refresh for EVERY folder tile.
            string key = "__folder__" + folderPath;
            BitmapImage cached = TryLoadCachedIcon(key);
            if (cached != null) return cached;

            try
            {
                StorageFolder folder = await StorageFolder.GetFolderFromPathAsync(folderPath);
                BitmapImage icon = await GetFolderIconWinRT(folder);
                RememberIcon(key, icon);
                return icon;
            }
            catch
            {
                return await GetPathIconWin32(folderPath, true);
            }
        }

        /// <summary>
        /// Method to get the icon of a file, using WinRT/WASDK APIs
        /// </summary>
        /// <param name="storageFile">StorageFile object storing the file</param>
        /// <returns></returns>
        private async static Task<BitmapImage> GetFileIconWinRT(StorageFile storageFile)
        {
            // Get the thumbnail of the folder
            StorageItemThumbnail thumbnail = await storageFile.GetThumbnailAsync(ThumbnailMode.SingleItem, 256);
            BitmapImage bitmapImage = new BitmapImage();
            bitmapImage.SetSource(thumbnail);

            return bitmapImage;
        }


        /// <summary>
        /// One unified method that works with all file types to get the icon of a file
        /// </summary>
        /// <returns>BitmapImage that can be used directly with an image control</returns>
        public async static Task<BitmapImage> GetFileIcon(string filePath)
        {
            // Get the extension of the file
            string ext = Path.GetExtension(filePath);

            // StorageFile is not compatible with files of extension .lnk, .wsh, or .url, thus if our file has those extensions, we must use Win32 methods to retrieve the file icon
            if (ext == ".lnk" || ext == ".url" || ext == ".wsh")
            {
                BitmapImage fileIcon = await GetPathIconWin32(filePath, false);
                return fileIcon;
            }
            else if (ImageFileExtensions.Contains(ext))
            {
                // CACHE-FIRST: decoding a full image for a tile thumbnail is the most expensive
                // icon path in the app, and it used to run on every load for every image tile.
                BitmapImage cached = TryLoadCachedIcon(filePath);
                if (cached != null) return cached;

                try
                {
                    // Use WinRT methods to get the thumbnail of the image
                    StorageFile storageFile = await StorageFile.GetFileFromPathAsync(filePath);
                    BitmapImage fileIcon = await GetFileIconWinRT(storageFile);
                    RememberIcon(filePath, fileIcon);
                    return fileIcon;
                }
                catch
                {
                    // Use Win32 methods
                    BitmapImage fileIcon = await GetPathIconWin32(filePath, false);
                    return fileIcon;
                }
            }
            else
            {
                // Use Win32 methods
                BitmapImage fileIcon = await GetPathIconWin32(filePath, false);
                return fileIcon;
            }
        }
    }
}
