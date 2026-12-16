using Newtonsoft.Json.Linq;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace ApeRadar.Utils
{
    // One owner per window. Only the filesystem walk runs off the UI thread.
    internal sealed class ArenaFileSearch
    {
        private readonly Func<string> gamePath;
        private readonly Func<string, Task<(string File, DateTimeOffset Time)>> scan;
        private DateTimeOffset lastWriteTime = DateTimeOffset.MinValue;
        private string lastGamePath = "";
        private bool scanning;
        private long version;

        internal ArenaFileSearch() : this(() => Properties.Settings.Default.GamePath,
            path => Task.Run(() => FileUtils.FindLatestArenaFile(path))) { }

        internal ArenaFileSearch(Func<string> gamePath, Func<string, Task<(string File, DateTimeOffset Time)>> scan)
        {
            this.gamePath = gamePath;
            this.scan = scan;
        }

        internal void Invalidate()
        {
            version++;
            scanning = false;
        }

        internal async Task<string> GetLatestAsync(bool onlyNewer)
        {
            string path = gamePath();
            if (string.IsNullOrEmpty(path) || (onlyNewer && scanning)) return "";

            // A manual refresh takes priority over an older automatic scan.
            long request = ++version;
            scanning = true;
            try
            {
                var latest = await scan(path);
                if (request != version || !string.Equals(path, gamePath(), StringComparison.OrdinalIgnoreCase)) return "";
                bool newer = latest.Time > lastWriteTime || !string.Equals(path, lastGamePath, StringComparison.OrdinalIgnoreCase);
                lastWriteTime = latest.Time;
                lastGamePath = path;
                return !onlyNewer || newer ? latest.File : "";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogUtils.WriteError("Could not scan replay directory.", ex);
                return "";
            }
            finally
            {
                if (request == version) scanning = false;
            }
        }
    }

    static internal class FileUtils
    {
        internal static (string File, DateTimeOffset Time) FindLatestArenaFile(string gamePath)
        {
            DirectoryInfo replays = new(Path.Combine(gamePath, "replays"));
            string latest = "";
            DateTimeOffset time = DateTimeOffset.MinValue;
            if (replays.Exists)
            {
                foreach (FileInfo file in replays.EnumerateFiles("tempArenaInfo.json", SearchOption.AllDirectories))
                {
                    LogUtils.WriteDebug($"tempArenaInfo file path={file.FullName}");
                    if (file.LastWriteTimeUtc <= time) continue;
                    time = file.LastWriteTimeUtc;
                    latest = file.FullName;
                }
            }
            if (latest.Length == 0) LogUtils.WriteDebug("tempArenaInfo file not found. ");
            return (latest, time);
        }

        public static JObject ReadTempArenaInfoFile(string filename)
        {
            string tempArenaInfo;
            using FileStream fs = new(filename, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using StreamReader sr = new(fs);
            byte[] buffer = new byte[4];

            int firstByte = sr.Peek();

            if (firstByte == 0x7B)
            {
                tempArenaInfo = sr.ReadToEnd();
            }
            else if (firstByte == 0x12)
            {
                fs.Seek(0, SeekOrigin.Begin);
                fs.Read(buffer, 0, 4);
                if (Enumerable.SequenceEqual(buffer, new byte[] { 0x12, 0x32, 0x34, 0x11 }))
                {
                    fs.Seek(8, SeekOrigin.Begin);
                    fs.Read(buffer, 0, 4);
                    sr.DiscardBufferedData();
                    tempArenaInfo = sr.ReadToEnd()[..BitConverter.ToInt32(buffer, 0)];
                }
                else
                {
                    throw new FileFormatException("FileFormatIncorrect");
                }
            }
            else
            {
                throw new FileFormatException("FileFormatIncorrect");
            }

            LogUtils.WriteInfo($"tempArenaInfo:{tempArenaInfo}");
            try
            {
                return JsonUtils.Parse(tempArenaInfo);
            }
            catch (Exception ex)
            {
                throw new FileFormatException("FileFormatIncorrect", ex);
            }
        }
    }
}
