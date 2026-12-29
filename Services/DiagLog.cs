using System.IO;

namespace KromNod.Services;

/// <summary>Tiny local-only connection log (%APPDATA%\KromNod\kromnod.log, capped at 64 KB). Contains no personal data.</summary>
public static class DiagLog
{
    private static readonly object Gate = new();
    private static readonly string PathName = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KromNod", "kromnod.log");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PathName)!);
                if (File.Exists(PathName) && new FileInfo(PathName).Length > 65536)
                    File.Delete(PathName);
                File.AppendAllText(PathName, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
