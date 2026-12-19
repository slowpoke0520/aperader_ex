using Newtonsoft.Json.Linq;
using System;
using System.IO;
using System.Buffers.Binary;
using System.Text;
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
        internal const int MaxArenaHeaderBytes = 4 * 1024 * 1024;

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
            using FileStream stream = new(filename, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            try
            {
                int first = stream.ReadByte();
                stream.Position = 0;
                if (first == 0x12)
                {
                    // Replay lengths count UTF-8 bytes. The remaining binary blocks can be many megabytes.
                    Span<byte> header = stackalloc byte[12];
                    stream.ReadExactly(header);
                    int length = BinaryPrimitives.ReadInt32LittleEndian(header[8..]);
                    if (!header[..4].SequenceEqual(new byte[] { 0x12, 0x32, 0x34, 0x11 }) ||
                        length <= 1 || length > MaxArenaHeaderBytes || length > stream.Length - header.Length)
                        throw new FileFormatException("FileFormatIncorrect");

                    byte[] metadata = new byte[length];
                    stream.ReadExactly(metadata);
                    return JObject.Parse(Encoding.UTF8.GetString(metadata));
                }

                using StreamReader reader = new(stream);
                while (reader.Peek() >= 0 && char.IsWhiteSpace((char)reader.Peek())) reader.Read();
                if (reader.Peek() != '{') throw new FileFormatException("FileFormatIncorrect");
                return JObject.Parse(reader.ReadToEnd());
            }
            catch (Exception ex) when (ex is Newtonsoft.Json.JsonException or EndOfStreamException)
            {
                throw new FileFormatException("FileFormatIncorrect", ex);
            }
        }
    }
}
