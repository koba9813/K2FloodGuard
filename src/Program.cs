using System;
using System.Threading;
using System.Windows.Forms;

namespace K2FloodGuard
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            bool createdNew;
            using (Mutex mutex = new Mutex(true, @"Local\K2FloodGuard-1.0", out createdNew))
            {
                if (!createdNew)
                {
                    MessageBox.Show(
                        "K2 Flood Guard はすでに起動しています。タスクトレイのアイコンを確認してください。",
                        "K2 Flood Guard",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information);
                    return;
                }

                try
                {
                    Application.EnableVisualStyles();
                    Application.SetCompatibleTextRenderingDefault(false);
                    Application.Run(new GuardApplicationContext());
                }
                finally
                {
                    try { mutex.ReleaseMutex(); }
                    catch { }
                }
            }
        }
    }
}
