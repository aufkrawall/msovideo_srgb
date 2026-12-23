using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace msovideo_srgb
{
    /// <summary>
    /// Minimal append-only diagnostics log (msovideo_srgb.log next to the exe).
    /// Never throws; logging failures are silently ignored. Users attach this file to public
    /// issues, so the user profile path is masked and callers must not log personal data.
    /// </summary>
    public static class Logger
    {
        private const long MaxSize = 2 * 1024 * 1024;

        private static readonly object Lock = new object();
        private static readonly string LogPath = AppDomain.CurrentDomain.BaseDirectory + "msovideo_srgb.log";
        private static bool _rotated;

        public static void Info(string message)
        {
            Write("INFO ", message);
        }

        public static void Error(string context, Exception e)
        {
            Write("ERROR", context + ": " + e);
        }

        /// <summary>Vendor and device ID only; the full adapter path identifies the individual machine.</summary>
        public static string AdapterId(string adapterPath)
        {
            Match match = Regex.Match(adapterPath ?? string.Empty, "ven_[0-9a-f]{4}&dev_[0-9a-f]{4}", RegexOptions.IgnoreCase);
            return match.Success ? match.Value : "unknown";
        }

        public static string Redact(string message)
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(profile)) return message;
            return Regex.Replace(message, Regex.Escape(profile), "%USERPROFILE%", RegexOptions.IgnoreCase);
        }

        public static string Format(Matrix m)
        {
            if (m == null) return "null";
            var rows = Enumerable.Range(0, m.Rows)
                .Select(r => string.Join(" ", Enumerable.Range(0, m.Cols).Select(c => m[r, c].ToString("0.#####", CultureInfo.InvariantCulture))));
            return "[" + string.Join("; ", rows) + "]";
        }

        public static string Format(float[] values)
        {
            return "[" + string.Join(" ", values.Select(v => v.ToString("0.######", CultureInfo.InvariantCulture))) + "]";
        }

        public static string Format(ToneCurve[] curves)
        {
            if (curves == null) return "null";
            var xs = new[] { 0.0, 0.1, 0.25, 0.5, 0.75, 1.0 };
            return string.Join(" | ", curves.Select((c, i) => "RGB"[i] + ": " +
                string.Join(" ", xs.Select(x => c.SampleAt(x).ToString("0.####", CultureInfo.InvariantCulture)))));
        }

        private static void Write(string level, string message)
        {
            try
            {
                lock (Lock)
                {
                    if (!_rotated)
                    {
                        _rotated = true;
                        var info = new FileInfo(LogPath);
                        if (info.Exists && info.Length > MaxSize)
                        {
                            string old = Path.ChangeExtension(LogPath, ".old.log");
                            File.Delete(old);
                            File.Move(LogPath, old);
                        }
                    }

                    File.AppendAllText(LogPath,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " [" + Thread.CurrentThread.ManagedThreadId + "] " +
                        level + " " + Redact(message) + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch
            {
                // diagnostics must never break the app
            }
        }
    }
}
