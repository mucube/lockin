using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.ServiceProcess;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace LockIn
{
    // Sets up and removes the background service. Needs administrator rights.
    static class Installer
    {
        public const string ServiceName = "LockInGuard";
        const string HostKey = @"SOFTWARE\Mozilla\NativeMessagingHosts\" + FirefoxHost.Name;
        const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\LockInGuard";

        public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LockIn");
        static string Exe => Path.Combine(Folder, "LockIn.exe");
        static string HostManifest => Path.Combine(Folder, "firefox-host.json");
        static string Shortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "Lock In.lnk");

        public static bool IsInstalled => ServiceController.GetServices().Any(service => service.ServiceName == ServiceName);

        public static bool IsAdmin => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

        // Runs this program again with administrator rights and waits for it.
        public static bool RunElevated(string argument)
        {
            var start = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, argument) { UseShellExecute = true, Verb = "runas" };
            using (var process = Process.Start(start))
            {
                process.WaitForExit();
                return process.ExitCode == 0;
            }
        }

        public static void Install()
        {
            var source = Assembly.GetExecutingAssembly().Location;
            if (IsInstalled) StopService();
            Directory.CreateDirectory(Folder);
            if (!string.Equals(source, Exe, StringComparison.OrdinalIgnoreCase))
            {
                if (File.Exists(Exe)) Discard(Exe); // Firefox may still be using the old one
                File.Copy(source, Exe);
            }

            File.WriteAllText(HostManifest, new JavaScriptSerializer().Serialize(new
            {
                name = FirefoxHost.Name,
                description = "Connects the Lock In extension to the Lock In app",
                path = Exe,
                type = "stdio",
                allowed_extensions = new[] { FirefoxHost.ExtensionId },
            }));
            using (var key = Registry.LocalMachine.CreateSubKey(HostKey)) key.SetValue("", HostManifest);

            if (!IsInstalled) Sc($"create {ServiceName} binPath= \"\\\"{Exe}\\\" --service\" start= auto DisplayName= \"Lock In\"");
            Sc($"description {ServiceName} \"Keeps Discord closed during Lock In sessions.\"");
            // Restart one second after being killed, every time.
            Sc($"failure {ServiceName} reset= 0 actions= restart/1000/restart/1000/restart/1000");

            using (var key = Registry.LocalMachine.CreateSubKey(UninstallKey))
            {
                key.SetValue("DisplayName", "Lock In");
                key.SetValue("DisplayIcon", Exe);
                key.SetValue("UninstallString", $"\"{Exe}\" --uninstall");
                key.SetValue("NoModify", 1);
                key.SetValue("NoRepair", 1);
            }
            CreateShortcut();

            using (var service = new ServiceController(ServiceName))
            {
                service.Start();
                service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(20));
            }
        }

        public static void Uninstall()
        {
            if (IsInstalled)
            {
                StopService();
                Sc($"delete {ServiceName}");
            }
            Registry.LocalMachine.DeleteSubKeyTree(HostKey, false);
            Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, false);
            foreach (var file in new[] { Shortcut, HostManifest, Path.Combine(Folder, "session.txt") }) File.Delete(file);
            if (File.Exists(Exe)) Discard(Exe);
            // The extension's enforce\install.ps1 keeps its files here too.
            if (Directory.Exists(Folder) && !Directory.EnumerateFileSystemEntries(Folder).Any()) Directory.Delete(Folder);
        }

        static void StopService()
        {
            if (Link.Status()?.Remaining > 0) throw new InvalidOperationException("A session is running. Try again when it ends.");
            using (var service = new ServiceController(ServiceName))
            {
                if (service.Status == ServiceControllerStatus.Stopped) return;
                service.Stop();
                service.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20));
            }
        }

        static void Sc(string arguments)
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), arguments)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            };
            using (var process = Process.Start(start))
            {
                var output = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                if (process.ExitCode != 0) throw new InvalidOperationException("Couldn't set up the service. " + output.Trim());
            }
        }

        static void CreateShortcut()
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic link = shell.CreateShortcut(Shortcut);
            link.TargetPath = Exe;
            link.Save();
        }

        // A running program can't be deleted, but it can be moved. Windows deletes it at the next restart.
        static void Discard(string file)
        {
            var moved = Path.Combine(Path.GetTempPath(), $"LockIn-{Guid.NewGuid():N}.old");
            File.Move(file, moved);
            MoveFileEx(moved, null, 4);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileEx(string from, string to, int flags);
    }
}
