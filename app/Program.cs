using System;
using System.ComponentModel;
using System.Linq;
using System.ServiceProcess;
using System.Windows.Forms;

namespace LockIn
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
#if GUARDTEST
            if (args.Length > 0 && args[0].StartsWith("--test-")) return SelfTest.Run(args);
#endif
            // Firefox passes the path of the host manifest, then the extension's id.
            if (args.Contains(FirefoxHost.ExtensionId))
            {
                FirefoxHost.Run();
                return 0;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            switch (args.FirstOrDefault())
            {
                case "--service":
                    ServiceBase.Run(new GuardService());
                    return 0;
                case "--install":
                    return Admin("--install", Installer.Install);
                case "--uninstall":
                    if (!Installer.IsAdmin && MessageBox.Show("Remove Lock In? Discord will no longer be blocked during sessions.",
                        "Lock In", MessageBoxButtons.OKCancel) != DialogResult.OK) return 1;
                    return Admin("--uninstall", Installer.Uninstall);
                default:
                    Application.Run(new MainWindow());
                    return 0;
            }
        }

        static int Admin(string argument, Action work)
        {
            try
            {
                if (!Installer.IsAdmin) return Installer.RunElevated(argument) ? 0 : 1;
                work();
                return 0;
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return 1; } // the prompt was declined
            catch (Exception e)
            {
                MessageBox.Show(e.Message, "Lock In", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }
        }
    }
}
