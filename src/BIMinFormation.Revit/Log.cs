using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace BIMinFormation.Revit
{
    /// <summary>
    /// Diagnostic log in <c>%AppData%\BIMinFormation\logs\yyyy-MM-dd.log</c>. Never throws: a logging failure must not
    /// bring Revit down.
    /// </summary>
    internal static class Log
    {
        private static readonly object Gate = new object();

        public static string Folder { get; } = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "BIMinFormation", "logs");

        /// <summary>Days of log kept: older daily files are deleted when Revit starts.</summary>
        public const int KeepDays = 30;

        public static void Info(string message) => Write("INFO", message);

        /// <summary>Deletes the daily logs older than <see cref="KeepDays"/>. Never throws (a file in use stays for next time).</summary>
        public static void Prune()
        {
            try
            {
                if (!Directory.Exists(Folder)) return;
                DateTime limit = DateTime.Today.AddDays(-KeepDays);
                foreach (string file in Directory.EnumerateFiles(Folder, "*.log"))
                {
                    if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(file), "yyyy-MM-dd", CultureInfo.InvariantCulture,
                            DateTimeStyles.None, out var day) && day < limit)
                    {
                        try
                        {
                            File.Delete(file);
                        }
                        catch (Exception)
                        {
                            // another Revit has it open: next start
                        }
                    }
                }
            }
            catch (Exception)
            {
                // no pruning, but Revit starts
            }
        }

        public static void Error(string message, Exception? exception = null) =>
            Write("ERRO", exception == null ? message : message + Environment.NewLine + exception);

        private static void Write(string level, string message)
        {
            try
            {
                lock (Gate)
                {
                    Directory.CreateDirectory(Folder);
                    string file = Path.Combine(Folder, DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".log");
                    string line = DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + level + " " +
                                  message + Environment.NewLine;
                    // shared with the other Revit versions open at the same time: append without locking the file out
                    using var stream = new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    byte[] bytes = new UTF8Encoding(false).GetBytes(line);
                    stream.Write(bytes, 0, bytes.Length);
                }
            }
            catch
            {
                // No log, but the command keeps working.
            }
        }
    }
}
