# Vego PrintLink

[Português (pt-BR)](README.md) · [Download for Windows](https://github.com/vegosolutions/VegoPrintLink/releases/latest)

Share Windows printers over a local network using IPP when native Windows printer sharing is unreliable. The host keeps the physical printer's driver and receives jobs from the clients' IPP queues.

For Windows printer-sharing connection errors such as `0x0000011b` and `0x00000709`, PrintLink offers an alternative IPP path. It does not fix the underlying cause of these codes or guarantee a solution for every case. It does not require manual registry or RPC policy changes to work around them.

![Vego PrintLink icon](src/Vego.Print.Desktop/Assets/PrintLink.png)

## How it works

- The host selects an installed printer and starts sharing it.
- Clients discover the host over the LAN or through a manually registered IPv4 address, then install a Windows IPP queue.
- Word, Excel, browsers and PDF readers can print through the installed queue.
- A local proxy keeps the queue connected to the host when its address changes and discovery resumes.

## Interface

These views are rendered from the app UI using fictional names, addresses and a sample key.

| Sharing host | Installing client |
| --- | --- |
| ![Example host sharing a printer](docs/images/host-exemplo.png) | ![Example client discovering a queue](docs/images/cliente-exemplo.png) |

## Comparison

| Feature | Native Windows (RPC/SMB) | RAW TCP (port 9100) | Vego PrintLink |
| --- | --- | --- | --- |
| Print path | Windows sharing | Sends data to a RAW port | IPP queue rendered on the host |
| Vendor driver on client | Depends on driver and configuration | Usually needed to generate compatible data | Windows IPP driver; physical driver on host |
| Discovery | Windows features and policies | Depends on device and configuration | UDP discovery or registered IP |
| Host IP changes | Depends on name resolution and configuration | IP-based port may need updating | Proxy updates after rediscovery |
| Security | Depends on Windows policies and transport | RAW typically has no encryption | Authenticated control; IPP has no TLS in this version |

PrintLink requires the app on the PCs and a trusted LAN. The best option depends on the environment. See [Microsoft's Windows 11 print RPC changes](https://learn.microsoft.com/en-us/troubleshoot/windows-client/printing/windows-11-rpc-connection-updates-for-print) and [TCP/IP port monitor documentation](https://learn.microsoft.com/en-us/troubleshoot/windows-server/printing/standard-port-monitor-for-tcpip).

## Requirements

- Windows 10 or 11 x64, with a working local printer queue on the host.
- The app must be running on both PCs, using the same network key.
- Administrator permission to install a new Windows IPP queue.
- .NET 10 Desktop Runtime for framework-dependent builds. The released installer includes the runtime.

## Installation and use

1. Download `install.exe` from the [latest release](https://github.com/vegosolutions/VegoPrintLink/releases/latest), or extract the full portable ZIP.
2. Start Vego PrintLink on both PCs and use the same network key.
3. On the host, select the physical printer and click **Compartilhar** (Share).
4. On the client, discover the host or add its IPv4 address. Select the printer and click **Instalar no Windows** (Install on Windows).
5. Select the Vego PrintLink queue in your application’s print dialog.

Discovery uses UDP 49173. Authenticated control uses TCP 49172, and the host's IPP endpoint uses TCP 49175. Allow these ports only on a trusted private network.

## Limitations and security

This is an experimental project. The current IPP path accepts grayscale PWG Raster, A4 and single-sided printing. Color, trays and duplex printing still require implementation and hardware validation.

**IPP traffic uses HTTP without TLS.** The shared key authenticates the control channel, and the host temporarily allows the client's IP address. IPP documents can be observed on the network. Use only on a trusted LAN and never expose the ports to the internet. Report vulnerabilities through [Vego Solutions](https://vegosolutions.com.br/).

If broadcast discovery is blocked and the host's IP changes, update the registered address. Sending a job to the host's Windows queue does not confirm physical output.

## Build

Install the .NET 10 SDK on Windows. From the repository root:

```powershell
dotnet restore src/Vego.Print.Desktop/Vego.Print.Desktop.csproj --configfile NuGet.Config
dotnet build src/Vego.Print.Desktop/Vego.Print.Desktop.csproj -c Release --no-restore
```

To build the self-contained x64 installer, you also need Python and the .NET Framework C# compiler included with Windows.

```powershell
dotnet restore src/Vego.Print.Desktop/Vego.Print.Desktop.csproj -r win-x64 -p:SelfContained=true --source https://api.nuget.org/v3/index.json
python installer/build-installer.py
```

The installer and portable ZIP are written to `artifacts/Vego-PrintLink-v1.2/`. Generated binaries are excluded from Git.

## Tests

```powershell
dotnet run --project tests/Vego.Print.Core.Tests
dotnet run --project tests/Vego.Print.Discovery.Tests
dotnet run --project tests/Vego.Print.Layout.Tests
powershell -NoProfile -ExecutionPolicy Bypass -File tests/Test-IppQueueSelection.ps1
```

Automated tests use simulated destinations. Windows queue installation and physical printing require validation on real PCs.

## Repository layout

- `src/Vego.Print.Core` — protocol and raster processing.
- `src/Vego.Print.Desktop` — Windows UI, discovery, IPP and print queue integration.
- `installer` — installer source and build script.
- `design` — vector identity and icon generation.
- `tests` — automated tests.
- [SPEC.md](SPEC.md) — requirements and technical history in Portuguese.

## License

The code is available under the [MIT License](LICENSE). Vego names and trademarks remain the property of their respective owners.
