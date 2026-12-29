using System;
using System.IO;

namespace FibezIntelligenceMod
{
    public static class Logger
    {
        private static readonly string LogFilePath = "FibezIntelligence.log";

        public static void Log(string message)
        {
            try
            {
                if (File.Exists(LogFilePath))
                {
                    FileInfo fi = new FileInfo(LogFilePath);
                    if (fi.Length > 2 * 1024 * 1024) // 2 MB cap
                    {
                        File.Delete(LogFilePath);
                    }
                }
                string timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                File.AppendAllText(LogFilePath, string.Format("[{0}] {1}\n", timestamp, message));
            }
            catch
            {
                // Ignore if we can't write to the log (e.g. permissions issue)
            }
        }

        public static void LogError(Exception ex, string context = "")
        {
            Log(string.Format("[ERROR] {0}: {1}\n{2}", context, ex.Message, ex.StackTrace));
        }
    }
}
