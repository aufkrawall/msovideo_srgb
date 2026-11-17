using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace msovideo_srgb
{
    /// <summary>
    /// Minimal append-only diagnostics log (msovideo_srgb.log next to the exe).
    /// Never throws; logging failures are silently ignored.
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

        public static string Format(Matrix m)
        {
            if (m == null) return "null";
            var rows = Enumerable.Range(0, m.Rows)
                .Select(r => string.Join(" ", Enumerable.Range(0, m.Cols).Select(c => m[r, c].ToString("0.#####"))));
            return "[" + string.Join("; ", rows) + "]";
        }

        public static string Format(ToneCurve[] curves)
        {
            if (curves == null) return "null";
            var xs = new[] { 0.0, 0.1, 0.25, 0.5, 0.75, 1.0 };
            return string.Join(" | ", curves.Select((c, i) => "RGB"[i] + ": " +
                string.Join(" ", xs.Select(x => c.SampleAt(x).ToString("0.####")))));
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
                        level + " " + message + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch
            {
                // diagnostics must never break the app
            }
        }
    }
}
