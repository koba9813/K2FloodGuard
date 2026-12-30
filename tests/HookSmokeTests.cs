using System;
using System.Threading;
using System.Windows.Forms;
using K2FloodGuard;

internal static class HookSmokeTests
{
    [STAThread]
    public static int Main()
    {
        try
        {
            Exception callbackError = null;
            using (KeyboardHook hook = new KeyboardHook())
            {
                // このテストでは一切の入力を抑止しない。
                hook.KeyDown += delegate(uint scanCode, uint flags) { return false; };
                hook.Error += delegate(Exception ex) { callbackError = ex; };
                hook.Start();

                DateTime end = DateTime.UtcNow.AddMilliseconds(300);
                while (DateTime.UtcNow < end)
                {
                    Application.DoEvents();
                    Thread.Sleep(10);
                }

                hook.Stop();
            }

            if (callbackError != null)
                throw new InvalidOperationException("Hook callback error: " + callbackError.Message);

            Console.WriteLine("Keyboard hook start/stop: OK (no input suppressed)");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL: " + ex.Message);
            return 1;
        }
    }
}
