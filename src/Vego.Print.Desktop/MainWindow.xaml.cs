using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Drawing.Printing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.ComponentModel;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Vego.Print.Core;

namespace Vego.Print.Desktop;

public partial class MainWindow : Window
{
    private NetworkNode? node;
    private string? shared;
    private readonly string hostId;
    private readonly ObservableCollection<Peer> peers = new();
    private readonly Dictionary<string, DateTime> lastSeen = new();
    private readonly DispatcherTimer expiry = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly List<IPAddress> hostAddresses = new();
    private readonly List<BridgeConfig> bridgeConfigs = new();
    private readonly List<NativeBridge> bridges = new();
    private readonly Dictionary<string, IppProxy> ippProxies = new();
    private LocalLpdServer? lpd;
    private readonly Forms.NotifyIcon tray;
    private string savedKey = "";
    private bool exiting;
    private bool installing;
    private static string AddressesFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Vego", "ImpressoraNaRede", "host-addresses.txt");

    public MainWindow()
    {
        InitializeComponent();
        var workArea = SystemParameters.WorkArea;
        Width = Math.Max(MinWidth, Math.Min(Width, workArea.Width - 32));
        Height = Math.Max(MinHeight, Math.Min(Height, workArea.Height - 32));
        tray = new Forms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? "") ?? System.Drawing.SystemIcons.Application,
            Text = "Vego PrintLink",
            Visible = true
        };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Abrir", null, (_, _) => ShowWindow());
        menu.Items.Add("Sair", null, (_, _) => { exiting = true; Close(); });
        tray.ContextMenuStrip = menu;
        tray.DoubleClick += (_, _) => ShowWindow();
        try
        {
            using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            StartupCheck.IsChecked = run?.GetValue("VegoImpressoraNaRede") is string;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        { Log("Não foi possível consultar a inicialização: " + e.Message); }
        hostId = LoadHostId();
        LoadAddresses();
        ShowLocalAddresses();
        SavedSettings? settings = null;
        try { settings = SettingsStore.Load(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or System.Text.Json.JsonException)
        { Log("Não foi possível carregar as configurações: " + e.Message); }
        if (settings is not null)
        {
            savedKey = settings.Key ?? "";
            KeyBox.Text = savedKey;
            if (settings.Bridges is not null) bridgeConfigs.AddRange(settings.Bridges);
        }
        RemotePrinters.ItemsSource = peers;
        RemotePrinters.SelectionChanged += (_, _) => UpdateButtons();
        LocalPrinters.SelectionChanged += (_, _) => UpdateButtons();
        expiry.Tick += (_, _) => ExpirePeers();
        expiry.Start();
        RefreshPrinters();
        Loaded += (_, _) =>
        {
            if (settings?.NetworkEnabled == true && savedKey.Length >= 16)
            {
                Start_Click(this, new RoutedEventArgs());
                if (node is not null && settings.SharedPrinter is string printer && LocalPrinters.Items.Contains(printer))
                {
                    try
                    {
                        node.Share(printer, WindowsPrinting.GetDriver(printer));
                        shared = printer;
                        ShareStatus.Text = printer;
                        Log("Compartilhamento restaurado: " + printer);
                    }
                    catch (Exception e) { Log("Falha ao restaurar compartilhamento: " + e.Message); }
                    UpdateButtons();
                    SaveSettings();
                }
            }
            if (Environment.GetCommandLineArgs().Contains("--tray") && node is not null) Hide();
        };
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            expiry.Stop();
            StopBridges();
            node?.Dispose();
            tray.Visible = false;
            tray.Dispose();
        };
    }

    private void ShowWindow()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        SaveSettings();
        if (!exiting && node is not null)
        {
            e.Cancel = true;
            Hide();
            tray.ShowBalloonTip(2000, "Impressora na Rede", "O aplicativo continua ativo na bandeja.", Forms.ToolTipIcon.Info);
        }
    }

    private void SaveSettings()
    {
        try
        {
            if (KeyBox.Text.Trim().Length >= 16) savedKey = KeyBox.Text.Trim();
            SettingsStore.Save(new SavedSettings(savedKey, node is not null, shared, bridgeConfigs));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        { Log("Falha ao salvar configurações: " + e.Message); }
    }

    private void StartBridges()
    {
        if (node is null) return;
        foreach (var config in bridgeConfigs)
        {
            if (config.Ipp)
            {
                try { ippProxies[config.WindowsName] = new IppProxy(config.Port, Log); }
                catch (SocketException e) { Log("Falha na porta IPP local de " + config.WindowsName + ": " + e.Message); }
                continue;
            }
            try { AttachBridge(config); }
            catch (Exception e) when (e is SocketException or FormatException or ArgumentException)
            { Log("Falha na porta local de " + config.WindowsName + ": " + e.Message); }
        }
    }

    private void EnsureLpd() => lpd ??= new LocalLpdServer(Log);

    private NativeBridge AttachBridge(BridgeConfig config)
    {
        if (node is null) throw new InvalidOperationException("Rede desligada.");
        if (config.Lpr) EnsureLpd();
        var bridge = new NativeBridge(node, config, Log);
        bridges.Add(bridge);
        if (config.Lpr) lpd!.Register(bridge);
        return bridge;
    }

    private void RemoveBridge(NativeBridge bridge)
    {
        if (bridge.IsLpr) lpd?.Unregister(bridge.QueueName);
        bridges.Remove(bridge);
        bridge.Dispose();
    }

    private void StopBridges()
    {
        foreach (var proxy in ippProxies.Values) proxy.Dispose();
        ippProxies.Clear();
        foreach (var bridge in bridges) bridge.Dispose();
        bridges.Clear();
        lpd?.Dispose();
        lpd = null;
    }

    private static string LoadHostId()
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Vego", "ImpressoraNaRede", "host-id.txt");
        try
        {
            if (File.Exists(path) && Guid.TryParse(File.ReadAllText(path), out var existing))
                return existing.ToString();
            string id = Guid.NewGuid().ToString();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, id);
            return id;
        }
        catch (IOException) { return Guid.NewGuid().ToString(); }
        catch (UnauthorizedAccessException) { return Guid.NewGuid().ToString(); }
    }

    private void Log(string message)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => Log(message))); return; }
        Activity.Items.Insert(0, $"{DateTime.Now:HH:mm:ss}  {message}");
        while (Activity.Items.Count > 100) Activity.Items.RemoveAt(Activity.Items.Count - 1);
    }

    private void RefreshPrinters()
    {
        string? previous = LocalPrinters.SelectedItem as string;
        try
        {
            LocalPrinters.Items.Clear();
            foreach (string printer in PrinterSettings.InstalledPrinters) LocalPrinters.Items.Add(printer);
            if (previous is not null && LocalPrinters.Items.Contains(previous)) LocalPrinters.SelectedItem = previous;
            else if (LocalPrinters.Items.Count > 0) LocalPrinters.SelectedIndex = 0;
            Log($"{LocalPrinters.Items.Count} impressora(s) instalada(s).");
        }
        catch (Exception e) { Log("Falha ao listar impressoras: " + e.Message); }
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        ShareButton.IsEnabled = node is not null && (shared is not null || LocalPrinters.SelectedItem is string);
        TestButton.IsEnabled = node is not null && RemotePrinters.SelectedItem is Peer;
        InstallButton.IsEnabled = node is not null && !installing && RemotePrinters.SelectedItem is Peer p && !string.IsNullOrEmpty(p.Driver);
        DriverStatus.Text = RemotePrinters.SelectedItem is Peer selected
            ? "Driver no host: " + (string.IsNullOrEmpty(selected.Driver) ? "indisponível" : selected.Driver)
            : "Selecione uma impressora para instalar a fila no Windows.";
        ShareButton.Content = shared is null ? "Compartilhar" : "Parar compartilhamento";
    }

    private void Generate_Click(object sender, RoutedEventArgs e)
    {
        KeyBox.Text = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        KeyBox.SelectAll();
        KeyBox.Focus();
    }

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        string key = KeyBox.Text.Trim();
        if (key.Length < 16) { Log("Informe uma chave com pelo menos 16 caracteres."); return; }
        try
        {
            node = new NetworkNode(key, hostId, Log, peer => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (node is not null) Found(peer);
            })));
            foreach (var address in hostAddresses) node.AddSeed(address);
            StartBridges();
            KeyBox.IsEnabled = GenerateButton.IsEnabled = StartButton.IsEnabled = false;
            StopButton.IsEnabled = true;
            NetworkStatus.Text = "Rede ativa";
            Log("Rede iniciada. Descoberta UDP 49173 e impressão TCP 49172.");
            SaveSettings();
        }
        catch (Exception ex) { Log("Não foi possível iniciar a rede: " + ex.Message); }
        UpdateButtons();
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (installing) { Log("Aguarde a instalação terminar."); return; }
        var old = node;
        node = null;
        StopBridges();
        old?.Dispose();
        shared = null;
        peers.Clear();
        lastSeen.Clear();
        KeyBox.IsEnabled = GenerateButton.IsEnabled = StartButton.IsEnabled = true;
        StopButton.IsEnabled = false;
        NetworkStatus.Text = "Desconectado";
        ShareStatus.Text = "Nenhuma compartilhada";
        Log("Rede encerrada.");
        SaveSettings();
        UpdateButtons();
    }

    private void Share_Click(object sender, RoutedEventArgs e)
    {
        if (node is null) return;
        if (shared is not null)
        {
            node.Share(null);
            shared = null;
            ShareStatus.Text = "Nenhuma compartilhada";
            Log("Compartilhamento encerrado.");
        }
        else if (LocalPrinters.SelectedItem is string printer)
        {
            try { node.Share(printer, WindowsPrinting.GetDriver(printer)); }
            catch (Exception ex) { Log("Falha ao identificar o driver: " + ex.Message); return; }
            shared = printer;
            ShareStatus.Text = printer;
            Log("Compartilhando " + printer);
        }
        UpdateButtons();
        SaveSettings();
    }

    private void Found(Peer peer)
    {
        if (node is not null) _ = node.AuthorizeIpp(peer);
        foreach (var config in bridgeConfigs.Where(c => c.Ipp && c.HostId == peer.HostId && c.Printer == peer.Printer))
            if (ippProxies.TryGetValue(config.WindowsName, out var proxy)) proxy.Update(peer.Address);
        string id = peer.HostId + "|" + peer.Printer;
        lastSeen[id] = peer.Seen;
        int index = -1;
        for (int i = 0; i < peers.Count; i++)
            if (peers[i].HostId == peer.HostId && peers[i].Printer == peer.Printer) { index = i; break; }
        if (index < 0) { peers.Add(peer); Log("Encontrada: " + peer.Display); }
        else if (!peers[index].Address.Equals(peer.Address) || peers[index].Driver != peer.Driver) peers[index] = peer;
        foreach (var bridge in bridges) bridge.Update(peer);
        UpdateButtons();
    }

    private void ExpirePeers()
    {
        var cutoff = DateTime.UtcNow.AddSeconds(-15);
        for (int i = peers.Count - 1; i >= 0; i--)
        {
            string id = peers[i].HostId + "|" + peers[i].Printer;
            if (!lastSeen.TryGetValue(id, out var seen) || seen < cutoff)
            {
                foreach (var config in bridgeConfigs.Where(c => c.Ipp && c.HostId == peers[i].HostId && c.Printer == peers[i].Printer))
                    if (ippProxies.TryGetValue(config.WindowsName, out var proxy)) proxy.Update(null);
                Log("Indisponível: " + peers[i].Display);
                peers.RemoveAt(i);
                lastSeen.Remove(id);
            }
        }
        UpdateButtons();
    }

    private async void Test_Click(object sender, RoutedEventArgs e)
    {
        if (node is null || RemotePrinters.SelectedItem is not Peer peer) return;
        TestButton.IsEnabled = false;
        try { Log(await node.SendTest(peer)); }
        catch (Exception ex) { Log("Envio sem confirmação: " + ex.Message + " Verifique a fila antes de repetir."); }
        finally { UpdateButtons(); }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) => RefreshPrinters();

    private async void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (bridges.Count == 0) { Log("Nenhuma fila instalada ativa."); return; }
        if (MessageBox.Show("Confira a fila do host antes de reenviar. Um trabalho sem confirmação pode já ter sido impresso. Reenviar todas as pendências?",
            "Reenviar pendências", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            foreach (var bridge in bridges.ToArray()) await bridge.RetryPending();
            Log("Verificação de pendências concluída.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        { Log("Falha ao consultar pendências: " + ex.Message); }
    }

    private async void Discard_Click(object sender, RoutedEventArgs e)
    {
        if (bridges.Count == 0) { Log("Nenhuma fila instalada ativa."); return; }
        if (MessageBox.Show("Excluir permanentemente todos os trabalhos locais pendentes das filas ativas?",
            "Descartar pendências", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        try
        {
            foreach (var bridge in bridges.ToArray()) await bridge.DiscardPending();
            Log("Pendências locais descartadas.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        { Log("Falha ao descartar pendências: " + ex.Message); }
    }

    private void Startup_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
            if (StartupCheck.IsChecked == true)
            {
                string path = Environment.ProcessPath ?? throw new IOException("Executável não identificado.");
                if (!path.EndsWith("VegoPrintLink.exe", StringComparison.OrdinalIgnoreCase) &&
                    !path.EndsWith("ImpressoraNaRede.exe", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Ative a inicialização pela versão publicada do aplicativo.");
                run.SetValue("VegoImpressoraNaRede", "\"" + path + "\" --tray");
            }
            else run.DeleteValue("VegoImpressoraNaRede", false);
            Log(StartupCheck.IsChecked == true ? "Inicialização automática ativada." : "Inicialização automática desativada.");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            StartupCheck.IsChecked = StartupCheck.IsChecked != true;
            Log("Falha na inicialização automática: " + ex.Message);
        }
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (node is null || RemotePrinters.SelectedItem is not Peer peer || string.IsNullOrEmpty(peer.Driver)) return;
        if (PrintFormat.IsVirtualDriver(peer.Driver))
        {
            ShowInstallMessage("Selecione uma impressora física no host.");
            return;
        }
        var previous = bridgeConfigs.FirstOrDefault(c => c.Ipp && c.HostId == peer.HostId && c.Printer == peer.Printer);
        if (previous is not null && WindowsPrinting.QueueExists(previous.WindowsName))
        {
            ShowInstallMessage("A fila IPP já existe no Windows como " + previous.WindowsName + ".");
            return;
        }
        string name = previous?.WindowsName ?? $"Vego PrintLink - {peer.Printer} ({peer.HostName})";
        if (name.Length > 180) name = name[..180];
        installing = true;
        UpdateButtons();
        IppProxy? newProxy = null;
        try
        {
            if (!await node.AuthorizeIpp(peer))
                throw new IOException("Não foi possível autenticar o host. Verifique a conexão e a chave.");
            IppProxy proxy;
            if (ippProxies.TryGetValue(name, out var existingProxy)) proxy = existingProxy;
            else { newProxy = new IppProxy(previous?.Port ?? 0, Log); proxy = newProxy; }
            proxy.Update(peer.Address);
            string address = $"http://127.0.0.1:{proxy.Port}/ipp/print";
            bool confirmed = await WindowsPrinting.InstallIpp(name, address);
            var config = new BridgeConfig(peer.HostId, peer.Printer, "", peer.Address.ToString(), proxy.Port, "", name, Ipp: true);
            if (previous is null) bridgeConfigs.Add(config);
            else bridgeConfigs[bridgeConfigs.IndexOf(previous)] = config;
            ippProxies[name] = proxy;
            newProxy = null;
            SaveSettings();
            ShowInstallMessage(confirmed ? "Fila IPP instalada no Windows como " + name + "."
                : "O Windows aceitou a solicitação, mas a fila ainda não foi confirmada. O proxy foi mantido ativo. Confira as impressoras do Windows e o diagnóstico exibido.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or SocketException or IOException or UnauthorizedAccessException)
        { ShowInstallMessage("Não foi possível instalar. " + ex.Message); }
        finally { newProxy?.Dispose(); installing = false; UpdateButtons(); }
    }

    private void ShowInstallMessage(string message)
    {
        Log(message);
        MessageBox.Show(message, "Instalar no Windows", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void Repair_Click(object sender, RoutedEventArgs e)
    {
        if (node is null || installing) { Log("Inicie a rede antes de reparar."); return; }
        var legacy = bridgeConfigs.Where(c => !c.Lpr && !c.Ipp).ToArray();
        if (legacy.Length == 0) { Log("Nenhuma fila antiga precisa de reparo."); return; }
        if (MessageBox.Show("A porta das filas antigas será alterada para LPR. Aguarde os trabalhos atuais terminarem. Continuar?",
            "Reparar filas", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        installing = true;
        try
        {
            EnsureLpd();
            foreach (var config in legacy)
            {
                var updated = config with { Lpr = true, Port = 515 };
                await WindowsPrinting.Install(updated, repair: true);
                var old = bridges.FirstOrDefault(b => b.QueueName == config.PortName);
                if (old is not null) RemoveBridge(old);
                if (node is not null) AttachBridge(updated);
                bridgeConfigs[bridgeConfigs.IndexOf(config)] = updated;
                SaveSettings();
                Log("Fila reparada: " + config.WindowsName);
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or SocketException)
        { Log("Falha no reparo: " + ex.Message + " Verifique se a porta local 515 está disponível."); }
        finally { installing = false; UpdateButtons(); }
    }

    private static bool ParseAddress(string text, out IPAddress? address)
    {
        return IPAddress.TryParse(text.Trim(), out address) &&
            address.AddressFamily == AddressFamily.InterNetwork &&
            !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.Broadcast);
    }

    private void LoadAddresses()
    {
        try
        {
            if (!File.Exists(AddressesFile)) return;
            foreach (string line in File.ReadAllLines(AddressesFile).Take(16))
                if (ParseAddress(line, out var ip) && !hostAddresses.Contains(ip!)) hostAddresses.Add(ip!);
            foreach (var ip in hostAddresses) HostIpBox.Items.Add(ip.ToString());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { Log("Não foi possível ler os IPs salvos: " + e.Message); }
    }

    private void SaveAddresses()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(AddressesFile)!);
            File.WriteAllLines(AddressesFile, hostAddresses.Select(ip => ip.ToString()));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { Log("Não foi possível salvar os IPs: " + e.Message); }
    }

    private void ShowLocalAddresses()
    {
        try
        {
            var ips = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.Address.ToString()).Distinct();
            LocalAddresses.Text = "IPs deste PC  ·  " + string.Join("  /  ", ips);
        }
        catch (NetworkInformationException) { LocalAddresses.Text = "Não foi possível listar os IPs locais."; }
    }

    private void AddIp_Click(object sender, RoutedEventArgs e)
    {
        if (!ParseAddress(HostIpBox.Text, out var address)) { Log("Informe um IPv4 válido do host."); return; }
        if (hostAddresses.Contains(address!)) { Log("Esse IP já está cadastrado."); return; }
        if (hostAddresses.Count >= 16) { Log("Limite de 16 IPs cadastrados."); return; }
        hostAddresses.Add(address!);
        HostIpBox.Items.Add(address!.ToString());
        HostIpBox.Text = address.ToString();
        node?.AddSeed(address);
        SaveAddresses();
        Log("IP cadastrado: " + address + ". A conexão será verificada automaticamente.");
    }

    private void RemoveIp_Click(object sender, RoutedEventArgs e)
    {
        if (!ParseAddress(HostIpBox.Text, out var address) || !hostAddresses.Remove(address!))
        { Log("Selecione ou informe um IP cadastrado."); return; }
        node?.RemoveSeed(address!);
        HostIpBox.Items.Remove(address!.ToString());
        HostIpBox.Text = "";
        SaveAddresses();
        Log("IP removido: " + address);
    }
}
