using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class Installer
{
    private static readonly string InstallFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "VolumeEgo");
    private static readonly string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\VolumeEgo";
    private static readonly string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        bool uninstall = Array.IndexOf(args, "--uninstall") >= 0;
        using (var form = new Form())
        {
            form.Text = uninstall ? "Uninstall VolumeEgo" : "Set up VolumeEgo";
            form.ClientSize = new Size(530, 350);
            form.FormBorderStyle = FormBorderStyle.FixedDialog;
            form.MaximizeBox = false; form.MinimizeBox = false;
            form.StartPosition = FormStartPosition.CenterScreen;
            form.BackColor = Color.FromArgb(16, 21, 29); form.ForeColor = Color.FromArgb(243, 245, 248);
            form.Font = new Font("Segoe UI", 10);
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("App.ico")) form.Icon = new Icon(stream);
            var title = new Label { Text = uninstall ? "Remove VolumeEgo?" : "Your sound. One shortcut away.", Font = new Font("Segoe UI", 20, FontStyle.Bold), Location = new Point(28, 28), Size = new Size(480, 68) };
            var description = new Label { Text = uninstall ? "This removes the app, shortcuts, and sign-in entry.\nYour saved device preferences will be kept." : "Switch between your headphones and speakers\nwith a keyboard shortcut. Ready in a few seconds.\n\nInstalls just for you. No administrator access needed.", Location = new Point(30, 103), Size = new Size(465, 100) };
            var desktop = new CheckBox { Text = "Add a desktop shortcut", Checked = true, AutoSize = true, Location = new Point(30, 212), Visible = !uninstall };
            var path = new Label { Text = InstallFolder, ForeColor = Color.FromArgb(158, 170, 187), Location = new Point(30, 246), Size = new Size(465, 35), Font = new Font("Segoe UI", 8), AutoEllipsis = true };
            var action = new Button { Text = uninstall ? "Uninstall" : "Install && open", Location = new Point(335, 291), Size = new Size(165, 38), BackColor = Color.FromArgb(140, 235, 208), ForeColor = Color.FromArgb(18, 55, 45), FlatStyle = FlatStyle.Flat };
            action.FlatAppearance.BorderSize = 0;
            form.Controls.AddRange(new Control[] { title, description, desktop, path, action });
            form.AcceptButton = action;
            action.Click += delegate
            {
                bool owns;
                using (var mutex = new Mutex(true, "Local\\VolumeEgo.Application", out owns))
                {
                    if (!owns) { MessageBox.Show(form, "Please quit VolumeEgo first: right-click its system tray icon and choose Quit VolumeEgo. Then try again.", "VolumeEgo is running", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
                    try
                    {
                        action.Enabled = false;
                        if (uninstall) Uninstall(); else Install(desktop.Checked);
                    }
                    catch (Exception ex) { action.Enabled = true; MessageBox.Show(form, ex.Message, "Setup could not finish", MessageBoxButtons.OK, MessageBoxIcon.Error); return; }
                }
                if (!uninstall) Process.Start(Path.Combine(InstallFolder, "VolumeEgo.exe"));
                form.Close();
            };
            Application.Run(form);
        }
        return 0;
    }

    private static void Install(bool desktop)
    {
        Directory.CreateDirectory(InstallFolder);
        Extract("VolumeEgo.exe", Path.Combine(InstallFolder, "VolumeEgo.exe"));
        Extract("VolumeEgo.exe.config", Path.Combine(InstallFolder, "VolumeEgo.exe.config"));
        string self = Assembly.GetExecutingAssembly().Location;
        string uninstaller = Path.Combine(InstallFolder, "VolumeEgo.Setup.exe");
        if (!string.Equals(self, uninstaller, StringComparison.OrdinalIgnoreCase)) File.Copy(self, uninstaller, true);
        string executable = Path.Combine(InstallFolder, "VolumeEgo.exe");
        CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "VolumeEgo.lnk"), executable);
        if (desktop) CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "VolumeEgo.lnk"), executable);
        using (var key = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", "VolumeEgo"); key.SetValue("DisplayVersion", "1.0.0");
            key.SetValue("Publisher", "VolumeEgo"); key.SetValue("DisplayIcon", executable);
            key.SetValue("InstallLocation", InstallFolder);
            key.SetValue("UninstallString", "\"" + uninstaller + "\" --uninstall");
            key.SetValue("NoModify", 1); key.SetValue("NoRepair", 1);
            key.SetValue("EstimatedSize", (int)(new FileInfo(executable).Length + new FileInfo(uninstaller).Length) / 1024);
        }
        // If a portable copy was already set to start at sign-in, point it to the installed copy.
        using (var key = Registry.CurrentUser.OpenSubKey(RunKey, true))
            if (key != null && key.GetValue("VolumeEgo") != null) key.SetValue("VolumeEgo", "\"" + executable + "\" --background");
    }
    private static void Extract(string resource, string path)
    {
        string pending = path + ".new";
        using (var input = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource))
        using (var output = File.Create(pending)) input.CopyTo(output);
        if (File.Exists(path)) File.Replace(pending, path, null); else File.Move(pending, path);
    }
    private static void CreateShortcut(string path, string target)
    {
        object shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        object link = null;
        try
        {
            dynamic dynamicShell = shell;
            link = dynamicShell.CreateShortcut(path);
            dynamic shortcut = link;
            shortcut.TargetPath = target; shortcut.WorkingDirectory = InstallFolder;
            shortcut.IconLocation = target + ",0";
            shortcut.Description = "Switch your audio output with a shortcut"; shortcut.Save();
        }
        finally { if (link != null) Marshal.ReleaseComObject(link); Marshal.ReleaseComObject(shell); }
    }
    private static void Uninstall()
    {
        string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "VolumeEgo");
        if (!string.Equals(Path.GetFullPath(InstallFolder), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase)) throw new IOException("Unexpected install folder.");
        // Only remove our known files. Never recursively delete the installation directory.
        foreach (string name in new[] { "VolumeEgo.exe", "VolumeEgo.exe.config" })
        {
            string file = Path.Combine(InstallFolder, name);
            if (File.Exists(file)) File.Delete(file);
        }
        foreach (var folder in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory })
        {
            string shortcut = Path.Combine(Environment.GetFolderPath(folder), "VolumeEgo.lnk");
            if (File.Exists(shortcut)) File.Delete(shortcut);
        }
        using (var key = Registry.CurrentUser.OpenSubKey(RunKey, true)) if (key != null) key.DeleteValue("VolumeEgo", false);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        string setup = Path.Combine(InstallFolder, "VolumeEgo.Setup.exe");
        // An external process removes the running uninstaller after it exits. Literal paths, no recursion.
        string script = "Start-Sleep -Seconds 2; Remove-Item -LiteralPath '" + setup.Replace("'", "''") + "' -Force -ErrorAction SilentlyContinue; " +
            "if ((Test-Path -LiteralPath '" + InstallFolder.Replace("'", "''") + "') -and @(Get-ChildItem -LiteralPath '" + InstallFolder.Replace("'", "''") + "' -Force).Count -eq 0) { Remove-Item -LiteralPath '" + InstallFolder.Replace("'", "''") + "' -ErrorAction SilentlyContinue }";
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        Process.Start(new ProcessStartInfo { FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe"), Arguments = "-NoProfile -NonInteractive -WindowStyle Hidden -EncodedCommand " + encoded, UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden });
    }
}
