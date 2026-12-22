using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Vego PrintLink")]
[assembly: AssemblyProduct("Vego PrintLink")]
[assembly: AssemblyCompany("Vego Solutions")]
[assembly: AssemblyVersion("1.2.0.0")]

internal static class Setup
{
    internal const string Product = "Vego PrintLink";
    internal const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\VegoPrintLink";
    internal static string Folder { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Vego PrintLink"); } }
    internal static string Exe { get { return Path.Combine(Folder, "VegoPrintLink.exe"); } }
    internal static string Marker { get { return Path.Combine(Folder, ".vego-printlink-install"); } }
    internal static string StartShortcut { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Product + ".lnk"); } }
    internal static string DesktopShortcut { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Product + ".lnk"); } }

    [STAThread]
    private static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
#if UNINSTALLER
        if (args.Length >= 2 && args[0] == "--remove")
        {
            try
            {
                try { Process.GetProcessById(int.Parse(args[1])).WaitForExit(10000); } catch (ArgumentException) { }
                Remove();
            }
            catch (Exception e) { MessageBox.Show(e.Message, Product, MessageBoxButtons.OK, MessageBoxIcon.Error); }
            finally { DeleteTemporarySelf(); }
            return;
        }
        Application.Run(new SetupForm(true));
#else
        Application.Run(new SetupForm(false));
#endif
    }

    internal static void EnsureClosed()
    {
        foreach (string name in new[] { "VegoPrintLink", "ImpressoraNaRede" })
            foreach (Process p in Process.GetProcessesByName(name))
                using (p) { throw new InvalidOperationException("Encerre o aplicativo pela bandeja do Windows e tente novamente."); }
    }

    internal static void Shortcut(string path)
    {
        Type t = Type.GetTypeFromProgID("WScript.Shell");
        dynamic shell = Activator.CreateInstance(t);
        dynamic link = shell.CreateShortcut(path);
        link.TargetPath = Exe;
        link.WorkingDirectory = Folder;
        link.IconLocation = Exe + ",0";
        link.Description = "Vego PrintLink - impressão em rede";
        link.Save();
    }

    internal static void Install(bool desktop, bool startup)
    {
        EnsureClosed();
        string parent = Path.GetDirectoryName(Folder);
        Directory.CreateDirectory(parent);
        if (Directory.Exists(Folder) && !File.Exists(Marker))
            throw new IOException("A pasta de destino ja existe e nao pertence ao instalador Vego PrintLink.");
        string stage = Path.Combine(parent, "VegoPrintLink-stage-" + Guid.NewGuid().ToString("N"));
        string backup = Path.Combine(parent, "VegoPrintLink-backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        bool movedOld = false;
        try
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Vego.Payload.zip"))
            using (ZipArchive zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                string prefix = Path.GetFullPath(stage) + Path.DirectorySeparatorChar;
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    string target = Path.GetFullPath(Path.Combine(stage, entry.FullName));
                    if (!target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new IOException("Arquivo de instalacao invalido.");
                    if (entry.FullName.EndsWith("/")) { Directory.CreateDirectory(target); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    using (Stream input = entry.Open())
                    using (FileStream output = File.Create(target)) input.CopyTo(output);
                }
            }
            if (!File.Exists(Path.Combine(stage, "VegoPrintLink.exe"))) throw new IOException("Aplicativo ausente no pacote.");
            File.WriteAllText(Path.Combine(stage, ".vego-printlink-install"), "Vego PrintLink");
            if (Directory.Exists(Folder)) { Directory.Move(Folder, backup); movedOld = true; }
            try { Directory.Move(stage, Folder); }
            catch { if (movedOld) Directory.Move(backup, Folder); throw; }
            if (movedOld) Directory.Delete(backup, true);
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
        Shortcut(StartShortcut);
        if (desktop) Shortcut(DesktopShortcut);
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(UninstallKey))
        {
            key.SetValue("DisplayName", Product);
            key.SetValue("DisplayVersion", "1.2.0");
            key.SetValue("Publisher", "Vego Solutions");
            key.SetValue("DisplayIcon", Exe);
            key.SetValue("InstallLocation", Folder);
            key.SetValue("UninstallString", "\"" + Path.Combine(Folder, "uninstall.exe") + "\"");
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        using (RegistryKey run = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (startup) run.SetValue("VegoImpressoraNaRede", "\"" + Exe + "\" --tray");
            else run.DeleteValue("VegoImpressoraNaRede", false);
        }
    }

    internal static void Remove()
    {
        EnsureClosed();
        if (!File.Exists(Marker)) throw new IOException("Pasta de instalacao nao reconhecida.");
        foreach (string shortcut in new[] { StartShortcut, DesktopShortcut })
            if (File.Exists(shortcut)) File.Delete(shortcut);
        using (RegistryKey run = Registry.CurrentUser.OpenSubKey(RunKey, true))
        {
            string value = run == null ? null : run.GetValue("VegoImpressoraNaRede") as string;
            if (value != null && value.IndexOf(Exe, StringComparison.OrdinalIgnoreCase) >= 0) run.DeleteValue("VegoImpressoraNaRede", false);
        }
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        Directory.Delete(Folder, true);
        MessageBox.Show("Vego PrintLink removido. As configuracoes e filas do Windows foram preservadas.", Product);
    }

    internal static void DeleteTemporarySelf()
    {
        string self = Assembly.GetExecutingAssembly().Location;
        if (!Path.GetFileName(self).StartsWith("VegoPrintLink-remove-", StringComparison.Ordinal)) return;
        string script = "Start-Sleep -Seconds 2; Remove-Item -LiteralPath '" + self.Replace("'", "''") + "' -Force";
        ProcessStartInfo p = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        p.WindowStyle = ProcessWindowStyle.Hidden; p.CreateNoWindow = true; p.UseShellExecute = false;
        Process.Start(p);
    }
}

internal sealed class SetupForm : Form
{
    private readonly bool uninstall;
    private readonly CheckBox desktop = new CheckBox();
    private readonly CheckBox startup = new CheckBox();
    private readonly CheckBox launch = new CheckBox();
    private readonly Button action = new Button();
    private readonly Label status = new Label();
    private bool busy;
    internal SetupForm(bool uninstall)
    {
        this.uninstall = uninstall;
        Text = Setup.Product + (uninstall ? " - Desinstalação" : " - Instalação");
        ClientSize = new Size(480, 310);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false; MinimizeBox = false; StartPosition = FormStartPosition.CenterScreen;
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
        Font = new Font("Segoe UI", 10);
        Panel header = new Panel { Dock = DockStyle.Top, Height = 70, BackColor = Color.FromArgb(16, 44, 100) };
        header.Controls.Add(new PictureBox { Image = Icon.ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom,
            BackColor = Color.White, Size = new Size(48, 48), Location = new Point(18, 11) });
        header.Controls.Add(new Label { Text = Setup.Product, ForeColor = Color.White, Font = new Font("Segoe UI", 21, FontStyle.Bold), AutoSize = true, Location = new Point(78, 15) });
        Controls.Add(header);
        Label intro = new Label { Text = uninstall ? "Remover o aplicativo deste usuário." : "Instalação por usuário · Windows x64", AutoSize = true, Location = new Point(20, 88) };
        Controls.Add(intro);
        desktop.Text = "Criar atalho na área de trabalho"; desktop.Checked = true; desktop.Location = new Point(20, 120); desktop.AutoSize = true;
        startup.Text = "Iniciar ao entrar no Windows"; startup.Location = new Point(20, 148); startup.AutoSize = true;
        using (RegistryKey run = Registry.CurrentUser.OpenSubKey(Setup.RunKey)) startup.Checked = run != null && run.GetValue("VegoImpressoraNaRede") != null;
        launch.Text = "Abrir Vego PrintLink ao concluir"; launch.Checked = true; launch.Location = new Point(20, 176); launch.AutoSize = true;
        if (!uninstall) { Controls.Add(desktop); Controls.Add(startup); Controls.Add(launch); }
        status.Location = new Point(20, 205); status.Size = new Size(430, 35); Controls.Add(status);
        action.Text = uninstall ? "Desinstalar" : "Instalar"; action.Location = new Point(20, 250); action.Size = new Size(130, 38);
        action.BackColor = Color.FromArgb(5, 117, 230); action.ForeColor = Color.White; action.FlatStyle = FlatStyle.Flat;
        action.Click += Execute; Controls.Add(action); AcceptButton = action;
        Button cancel = new Button { Text = "Fechar", Location = new Point(160, 250), Size = new Size(100, 38) };
        cancel.Click += delegate { Close(); }; Controls.Add(cancel);
        FormClosing += delegate(object sender, FormClosingEventArgs e) { if (busy) e.Cancel = true; };
    }
    private void Execute(object sender, EventArgs e)
    {
        action.Enabled = false;
        try
        {
            if (uninstall)
            {
                Setup.EnsureClosed();
                string temp = Path.Combine(Path.GetTempPath(), "VegoPrintLink-remove-" + Guid.NewGuid().ToString("N") + ".exe");
                File.Copy(Assembly.GetExecutingAssembly().Location, temp);
                Process.Start(temp, "--remove " + Process.GetCurrentProcess().Id);
                Close(); return;
            }
            status.Text = "Instalando. Aguarde..."; Refresh();
            busy = true;
            bool d = desktop.Checked, s = startup.Checked, l = launch.Checked;
            Thread worker = new Thread(delegate()
            {
                try
                {
                    Setup.Install(d, s);
                    BeginInvoke((Action)delegate
                    {
                        busy = false;
                        if (l)
                        {
                            try { Process.Start(Setup.Exe); }
                            catch (Exception ex) { MessageBox.Show(ex.Message, Setup.Product, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                        }
                        status.Text = "Instalação concluída.";
                        action.Text = "Concluído"; action.Enabled = true; action.Click -= Execute;
                        action.Click += delegate { Close(); };
                    });
                }
                catch (Exception ex) { BeginInvoke((Action)delegate { busy = false; status.Text = "Falha na instalação."; action.Enabled = true; MessageBox.Show(ex.Message, Setup.Product, MessageBoxButtons.OK, MessageBoxIcon.Error); }); }
            });
            worker.IsBackground = true; worker.SetApartmentState(ApartmentState.STA); worker.Start();
        }
        catch (Exception ex) { action.Enabled = true; MessageBox.Show(ex.Message, Setup.Product, MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }
}
