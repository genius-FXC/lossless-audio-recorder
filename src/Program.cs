using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace LosslessRecorder
{
    internal static class Program
    {
        [DllImport("kernel32.dll")]
        private static extern bool AttachConsole(int dwProcessId);

        private const int ATTACH_PARENT_PROCESS = -1;

        [STAThread]
        private static int Main(string[] args)
        {
            // CLI modes for automated end-to-end verification
            if (args != null && args.Length > 0)
            {
                if (string.Equals(args[0], "--play-tone", StringComparison.OrdinalIgnoreCase))
                {
                    double fL = (args.Length > 1) ? double.Parse(args[1], CultureInfo.InvariantCulture) : 440.0;
                    double fR = (args.Length > 2) ? double.Parse(args[2], CultureInfo.InvariantCulture) : 880.0;
                    int dur = (args.Length > 3) ? int.Parse(args[3], CultureInfo.InvariantCulture) : 1000;
                    return SelfTestRunner.RunTonePlayer(fL, fR, dur);
                }

                if (string.Equals(args[0], "--self-test", StringComparison.OrdinalIgnoreCase))
                {
                    if (!Console.IsOutputRedirected)
                    {
                        AttachConsole(ATTACH_PARENT_PROCESS);
                    }
                    string outDir = (args.Length > 1) ? args[1] : null;
                    return SelfTestRunner.RunSelfTest(outDir);
                }
            }

            EnableDpiAwareness();

            bool createdNew;
            using (Mutex singleInstance = new Mutex(true, "Local\\LosslessRecorder_SingleInstance_Mutex_v1", out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show(
                        "无损内录挂件已经在运行中（请查看右下角系统托盘图标，或按 Ctrl+Shift+R 录音）。",
                        "无损内录挂件",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm());
            }
            return 0;
        }

        private static void EnableDpiAwareness()
        {
            try
            {
                // DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = (HANDLE)-4
                if (!WasapiNative.SetProcessDpiAwarenessContext(new IntPtr(-4)))
                {
                    WasapiNative.SetProcessDPIAware();
                }
            }
            catch
            {
                try { WasapiNative.SetProcessDPIAware(); } catch { }
            }
        }
    }
}
