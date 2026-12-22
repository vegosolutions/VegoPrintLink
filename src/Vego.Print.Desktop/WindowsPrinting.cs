using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Vego.Print.Core;

namespace Vego.Print.Desktop;

public static class WindowsPrinting
{
    [DllImport("winspool.drv", EntryPoint = "OpenPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool OpenPrinter(string name, out IntPtr handle, IntPtr defaults);
    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool ClosePrinter(IntPtr handle);
    [DllImport("winspool.drv", EntryPoint = "GetPrinterW", SetLastError = true)]
    private static extern bool GetPrinter(IntPtr handle, int level, IntPtr buffer, int size, out int needed);
    [DllImport("winspool.drv", EntryPoint = "StartDocPrinterW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int StartDocPrinter(IntPtr handle, int level, ref DocInfo info);
    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool WritePrinter(IntPtr handle, byte[] data, int count, out int written);
    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool EndDocPrinter(IntPtr handle);
    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool StartPagePrinter(IntPtr handle);
    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool EndPagePrinter(IntPtr handle);
    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool AbortPrinter(IntPtr handle);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DocInfo
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string Name;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Output;
        [MarshalAs(UnmanagedType.LPWStr)] public string Type;
    }

    public static string GetDriver(string printer)
    {
        if (!OpenPrinter(printer, out var handle, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            GetPrinter(handle, 2, IntPtr.Zero, 0, out int size);
            if (size <= 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (!GetPrinter(handle, 2, buffer, size, out _)) throw new Win32Exception(Marshal.GetLastWin32Error());
                // pDriverName is the fifth pointer in PRINTER_INFO_2.
                return Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, 4 * IntPtr.Size))
                    ?? throw new InvalidOperationException("Driver não identificado.");
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        finally { ClosePrinter(handle); }
    }

    public static bool QueueExists(string printer)
    {
        if (!OpenPrinter(printer, out var handle, IntPtr.Zero)) return false;
        ClosePrinter(handle);
        return true;
    }

    public static async Task<bool> InstallIpp(string name, string address)
    {
        string data = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new { Name = name, Address = address }));
        static string Resource(string name)
        {
            using var stream = typeof(WindowsPrinting).Assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException("Script de instalação indisponível.");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        string script = Resource("Vego.IppQueueSelection.ps1") + "\n" +
            Resource("Vego.InstallIpp.ps1").Replace("DATA", data, StringComparison.Ordinal);
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        using var process = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -EncodedCommand " + encoded)
        { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden })
            ?? throw new InvalidOperationException("Não foi possível iniciar a instalação IPP.");
        await process.WaitForExitAsync();
        if (process.ExitCode == 29) return false;
        if (process.ExitCode != 0) throw new InvalidOperationException("O Windows recusou a instalação IPP. Consulte a mensagem de instalação.");
        return true;
    }

    public static void SubmitRaw(string printer, string file, string jobId)
    {
        string driver = GetDriver(printer);
        if (PrintFormat.IsVirtualDriver(driver))
            throw new NotSupportedException("Impressora virtual não suportada pelo encaminhamento RAW.");
        string format = PrintFormat.Identify(file);
        if (format is "XPS" or "ZIP/desconhecido" or "vazio")
            throw new NotSupportedException("Formato " + format + " não pode ser enviado por esta fila RAW.");
        if (!OpenPrinter(printer, out var handle, IntPtr.Zero)) throw new Win32Exception(Marshal.GetLastWin32Error());
        bool started = false;
        try
        {
            var info = new DocInfo { Name = "Vego - " + jobId, Type = "RAW" };
            if (StartDocPrinter(handle, 1, ref info) == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            started = true;
            if (!StartPagePrinter(handle)) throw new Win32Exception(Marshal.GetLastWin32Error());
            using var input = File.OpenRead(file);
            byte[] buffer = new byte[65536];
            int n;
            while ((n = input.Read(buffer)) > 0)
                if (!WritePrinter(handle, buffer, n, out int written) || written != n)
                    throw new IOException("Falha ao escrever na fila Windows.", new Win32Exception(Marshal.GetLastWin32Error()));
            if (!EndPagePrinter(handle)) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!EndDocPrinter(handle)) throw new Win32Exception(Marshal.GetLastWin32Error());
            started = false;
        }
        finally
        {
            if (started) AbortPrinter(handle);
            ClosePrinter(handle);
        }
    }

    public static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public static async Task Install(BridgeConfig config, bool repair = false)
    {
        // Only encoded data is interpolated into the elevated command.
        string data = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(config));
        string script = @"
$ErrorActionPreference = 'Stop'
function Show-VegoInstallError($stage, $record) {
  try {
    Add-Type -AssemblyName System.Windows.Forms
    $detail = $stage + [Environment]::NewLine + $record.Exception.Message + [Environment]::NewLine + $record.FullyQualifiedErrorId
    [void][System.Windows.Forms.MessageBox]::Show($detail, 'Diagnóstico de instalação Vego',
      [System.Windows.Forms.MessageBoxButtons]::OK, [System.Windows.Forms.MessageBoxIcon]::Error)
  } catch {}
}
try {
  $c = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('DATA')) | ConvertFrom-Json
  $driver = Get-PrinterDriver | Where-Object { $_.Name -eq $c.Driver } | Select-Object -First 1
  if (-not $driver) { exit 21 }
  $portName = $c.PortName + '_LPR'
  $port = Get-PrinterPort -Name $portName -ErrorAction SilentlyContinue
  if ($port -and $port.PrinterHostAddress -ne '127.0.0.1') { exit 22 }
  $existing = Get-Printer | Where-Object { $_.Name -eq $c.WindowsName } | Select-Object -First 1
  if (REPAIR -and -not $existing) { exit 25 }
  if (-not REPAIR -and $existing) { exit 23 }
  if (-not $port) {
    try { Add-PrinterPort -Name $portName -LprHostAddress '127.0.0.1' -LprQueueName $c.PortName -LprByteCounting -ErrorAction Stop }
    catch {
      $firstError = $_.Exception.Message + ' ' + $_.FullyQualifiedErrorId
      try {
        $root = Join-Path $env:windir 'System32\Printing_Admin_Scripts'
        $script = Get-ChildItem -Path $root -Filter 'prnport.vbs' -Recurse -ErrorAction Stop | Select-Object -First 1
        if (-not $script) { throw 'prnport.vbs não encontrado.' }
        $partial = Get-PrinterPort -Name $portName -ErrorAction SilentlyContinue
        if ($partial) { throw 'A porta já existe após a tentativa inicial. Verifique a configuração.' }
        $cscript = Join-Path $env:windir 'System32\cscript.exe'
        $output = & $cscript //NoLogo $script.FullName -a -r $portName -h '127.0.0.1' -o lpr -q $c.PortName -md -2e 2>&1
        if ($LASTEXITCODE -ne 0) { throw ($output | Out-String) }
        $verified = Get-CimInstance -ClassName Win32_TCPIPPrinterPort -ErrorAction Stop | Where-Object { $_.Name -eq $portName -and $_.Protocol -eq 2 -and $_.Queue -eq $c.PortName }
        if (-not $verified) { throw 'A porta LPR não foi confirmada pelo Windows.' }
      } catch {
        $detail = $firstError + [Environment]::NewLine + 'Alternativa prnport: ' + $_.Exception.Message
        Show-VegoInstallError 'Falha ao criar a porta LPR' ([pscustomobject]@{Exception = [pscustomobject]@{Message = $detail}; FullyQualifiedErrorId = 'LPR-Fallback'})
        exit 26
      }
    }
  }
  try {
    if (REPAIR) { Set-Printer -Name $c.WindowsName -PortName $portName -ErrorAction Stop }
    else { Add-Printer -Name $c.WindowsName -DriverName $c.Driver -PortName $portName -ErrorAction Stop }
  } catch {
    Show-VegoInstallError 'Falha ao criar ou alterar a fila' $_
    exit 27
  }
  $created = Get-Printer | Where-Object { $_.Name -eq $c.WindowsName -and $_.PortName -eq $portName } | Select-Object -First 1
  if (-not $created) { exit 28 }
  exit 0
} catch { Show-VegoInstallError 'Falha na instalação' $_; exit 24 }
".Replace("DATA", data, StringComparison.Ordinal).Replace("REPAIR", repair ? "$true" : "$false", StringComparison.Ordinal);
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var start = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -EncodedCommand " + encoded)
        { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Falha ao iniciar instalação.");
        await process.WaitForExitAsync();
        if (process.ExitCode != 0) throw new InvalidOperationException(process.ExitCode switch
        {
            21 => "Instale no cliente o mesmo driver da impressora do host.",
            22 => "A porta do Windows já existe.",
            23 => "Já existe uma impressora com esse nome.",
            25 => "A fila Windows original não foi encontrada.",
            26 => "O Windows recusou a criação da porta LPR.",
            27 => "O Windows recusou a criação ou alteração da fila. Confira as permissões e o driver.",
            28 => "O Windows não confirmou a fila na porta esperada.",
            _ => "O Windows recusou a criação da fila ou porta."
        });
    }
}
