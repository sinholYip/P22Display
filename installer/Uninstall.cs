using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("P22 Display 卸载程序")]
[assembly: AssemblyProduct("P22 Display")]
[assembly: AssemblyVersion("2.2.2.0")]
[assembly: AssemblyFileVersion("2.2.2.0")]

namespace P22Uninstall
{
    static class Program
    {
        private const string RegKeyPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\P22Display";
        private const string TaskName = "MSI_P22_CustomDisplay";

        [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
        [DllImport("shell32.dll")] private static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

        [STAThread]
        static void Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool silent = false;
            foreach (string a in args)
                if (a.Equals("/S", StringComparison.OrdinalIgnoreCase) || a.Equals("--silent", StringComparison.OrdinalIgnoreCase))
                    silent = true;

            string installDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            string userDataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "P22Display");

            bool removeUserData = false;
            if (!silent)
            {
                var confirm = MessageBox.Show(
                    "确定要卸载 P22 Display 吗？\n\n将自动停止后台运行、移除开机自启任务及桌面/开始菜单快捷方式。",
                    "卸载 P22 Display",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);
                if (confirm != DialogResult.Yes) return;

                if (Directory.Exists(userDataDir))
                {
                    var delData = MessageBox.Show(
                        "是否同时删除已保存的个人配置与方案库？\n(" + userDataDir + ")\n\n选择「否」可在以后重装时保留你的方案。",
                        "清理个人数据",
                        MessageBoxButtons.YesNo,
                        MessageBoxIcon.Question);
                    removeUserData = (delData == DialogResult.Yes);
                }
            }

            try
            {
                // 1. Stop running P22Display processes
                foreach (string procName in new[] { "P22Display", "P22Display.old" })
                {
                    Process[] procs = Process.GetProcessesByName(procName);
                    foreach (var p in procs)
                    {
                        try { p.Kill(); p.WaitForExit(3000); } catch { }
                        finally { p.Dispose(); }
                    }
                }
                Thread.Sleep(350);

                // 2. Delete Scheduled Task
                try
                {
                    var psi = new ProcessStartInfo("schtasks.exe", "/Delete /TN \"" + TaskName + "\" /F")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false
                    };
                    using (var p = Process.Start(psi)) { if (p != null) p.WaitForExit(5000); }
                }
                catch { }

                // 3. Remove Desktop & Start Menu shortcuts
                TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "P22 Display.lnk"));
                TryDeleteFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "P22 Display.lnk"));
                TryDeleteDir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "P22 Display"));
                TryDeleteDir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "P22 Display"));

                // 4. Remove Uninstall registry entry (64-bit view)
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                        baseKey.DeleteSubKeyTree(RegKeyPath, false);
                }
                catch { }
                try
                {
                    using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
                        baseKey.DeleteSubKeyTree(RegKeyPath, false);
                }
                catch { }

                // 5. Optionally remove user data
                if (removeUserData)
                    TryDeleteDir(userDataDir);

                // 6. Delete app files we can remove immediately
                foreach (string f in new[] { "P22Display.exe", "HWiNFO64.dll", "app.ico", "P22Display.old.exe", "p22_status.log" })
                    TryDeleteFile(Path.Combine(installDir, f));

                // Flush Windows Shell icon cache so removed shortcuts/icons clear cleanly
                try { SHChangeNotify(0x08000000, 0x0000, IntPtr.Zero, IntPtr.Zero); } catch { }

                // 7. Schedule delayed self-deletion of Uninstall.exe, and remove installDir ONLY if completely empty
                //    (NEVER use rmdir /s /q — protects unrelated user files in custom install directories!)
                string fullInstallDir = Path.GetFullPath(installDir);
                string rootDir = Path.GetPathRoot(fullInstallDir);
                bool canRemoveDir = !string.IsNullOrEmpty(fullInstallDir) &&
                                    !string.Equals(fullInstallDir.TrimEnd('\\'), (rootDir ?? "").TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

                string selfBat = "/C ping 127.0.0.1 -n 3 > nul & del /f /q \"" + Application.ExecutablePath + "\"";
                if (canRemoveDir)
                    selfBat += " & rd \"" + fullInstallDir + "\" 2>nul";

                Process.Start(new ProcessStartInfo("cmd.exe", selfBat)
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    WindowStyle = ProcessWindowStyle.Hidden
                });

                if (!silent)
                {
                    MessageBox.Show("P22 Display 已成功卸载。", "卸载完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                if (!silent)
                    MessageBox.Show("卸载过程中出现错误：" + ex.Message, "卸载错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private static void TryDeleteFile(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static void TryDeleteDir(string dir)
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }
}
