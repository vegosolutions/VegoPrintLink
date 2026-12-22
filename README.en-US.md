# Vego PrintLink

[Português (pt-BR)](README.md) · [Download for Windows](https://github.com/vegosolutions/VegoPrintLink/releases/latest)

Share Windows printers over a local network using IPP when native Windows printer sharing is unreliable. The host keeps the physical printer's driver and receives jobs from the clients' IPP queues.

![Vego PrintLink icon](src/Vego.Print.Desktop/Assets/PrintLink.png)

## How it works

- The host selects an installed printer and starts sharing it.
- Clients discover the host over the LAN or through a manually registered IPv4 address, then install a Windows IPP queue.
- Word, Excel, browsers and PDF readers can print through the installed queue.
- A local proxy keeps the queue connected to the host when its address changes and discovery resumes.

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
