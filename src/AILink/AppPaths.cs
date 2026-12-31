using System;
using System.IO;
using System.Reflection;

namespace AILink
{
    public static class AppPaths
    {
        public static string ExeDir
        {
            get { return Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location); }
        }

        public static string DataDir
        {
            get
            {
                var env = Environment.GetEnvironmentVariable("AILINK_DATA");
                if (!string.IsNullOrEmpty(env)) return env;
                var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(local, "AILink");
            }
        }

        public static string ConfigFile { get { return Path.Combine(DataDir, "config.json"); } }
        public static string CoreDir { get { return Path.Combine(ExeDir, "core"); } }
        public static string MihomoExe { get { return Path.Combine(CoreDir, "mihomo.exe"); } }
        public static string GuardExe { get { return Path.Combine(ExeDir, "AILink.Guard.exe"); } }
        public static string GitDir { get { return Path.Combine(ExeDir, "git"); } }
        public static string GitExe { get { return Path.Combine(GitDir, "cmd", "git.exe"); } }
        public static string CoreConfigFile { get { return Path.Combine(DataDir, "core", "config.yaml"); } }
        public static string DownloadDir
        {
            get
            {
                var d = Path.Combine(DataDir, "downloads");
                Directory.CreateDirectory(d);
                return d;
            }
        }
        public static string BrowserDir
        {
            get
            {
                var d = Path.Combine(DataDir, "browser");
                Directory.CreateDirectory(d);
                return d;
            }
        }
        public static void EnsureDataDir() { Directory.CreateDirectory(DataDir); Directory.CreateDirectory(Path.Combine(DataDir, "core")); }
    }
}
