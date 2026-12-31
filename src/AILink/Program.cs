using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace AILink
{
    public static class ConsoleIo
    {
        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);

        public static void Init()
        {
            try
            {
                AttachConsole(-1);
                var stdout = Console.OpenStandardOutput();
                if (stdout != null && stdout != Stream.Null)
                {
                    var w = new StreamWriter(stdout, new UTF8Encoding(false));
                    w.AutoFlush = true;
                    Console.SetOut(w);
                }
                var stderr = Console.OpenStandardError();
                if (stderr != null && stderr != Stream.Null)
                {
                    var w2 = new StreamWriter(stderr, new UTF8Encoding(false));
                    w2.AutoFlush = true;
                    Console.SetError(w2);
                }
            }
            catch { }
        }
    }

    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.Tls12 | System.Net.SecurityProtocolType.Tls11 | System.Net.SecurityProtocolType.Tls;
            }
            catch { }
            if (args.Length > 0)
            {
                var a0 = args[0].ToLowerInvariant();
                if (a0 == "cli")
                {
                    ConsoleIo.Init();
                    return Cli.Run(args.Skip(1).ToArray());
                }
                if (a0 == "mcp")
                {
                    return Mcp.Run();
                }
                if (a0 == "--version" || a0 == "-v")
                {
                    ConsoleIo.Init();
                    Console.WriteLine("AILink V14");
                    return 0;
                }
            }

            bool createdNew;
            using (var mutex = new Mutex(true, "AILink.SingleInstance.v1", out createdNew))
            {
                if (!createdNew) return 0;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                ConfigStore.Load();
                bool minimized = args.Any(a => a.ToLowerInvariant() == "--minimized");
                Application.Run(new MainForm(minimized));
                return 0;
            }
        }
    }
}
