# Vego PrintLink

[English (en-US)](README.en-US.md) · [Baixar versão para Windows](https://github.com/vegosolutions/VegoPrintLink/releases/latest)

Compartilhe impressoras Windows pela rede local via IPP, inclusive quando o compartilhamento nativo do Windows apresenta problemas. O computador host mantém o driver da impressora física e recebe trabalhos enviados pelas filas IPP dos clientes.

Se você está investigando erros de conexão de impressora compartilhada como `0x0000011b` ou `0x00000709` no Windows 10/11, o PrintLink oferece um caminho alternativo via IPP. Ele não corrige a causa desses códigos e não garante resolver todos os casos. O aplicativo não exige alterar manualmente políticas RPC ou o Registro para contornar esses erros.

![Símbolo Vego PrintLink](src/Vego.Print.Desktop/Assets/PrintLink.png)

## Como funciona

- O host seleciona uma impressora instalada e inicia o compartilhamento.
- Os clientes descobrem o host pela rede ou pelo IPv4 cadastrado e instalam uma fila IPP no Windows.
- Word, Excel, navegadores e leitores de PDF podem imprimir pela fila instalada.
- Um proxy local mantém a fila associada ao host quando seu endereço muda e a descoberta volta a funcionar.

## Interface

As imagens abaixo são demonstrações renderizadas da interface com nomes, endereços e chave fictícios.

| Host compartilhando | Cliente instalando |
| --- | --- |
| ![Host com impressora de exemplo compartilhada](docs/images/host-exemplo.png) | ![Cliente com fila de exemplo descoberta](docs/images/cliente-exemplo.png) |

## Comparação com outras opções

| Característica | Windows nativo (RPC/SMB) | RAW TCP (porta 9100) | Vego PrintLink |
| --- | --- | --- | --- |
| Caminho de impressão | Compartilhamento Windows | Envio de dados à porta RAW | Fila IPP com renderização no host |
| Driver específico no cliente | Depende do driver e da configuração | Geralmente necessário para gerar dados compatíveis | Driver IPP do Windows; driver físico no host |
| Descoberta | Recursos e políticas do Windows | Depende do dispositivo e da configuração | Descoberta UDP ou IP cadastrado |
| Mudança de IP | Depende da resolução de nome e da configuração | Porta por IP pode precisar de ajuste | Proxy atualiza o destino após redescoberta |
| Segurança | Depende das políticas e do transporte Windows | RAW normalmente não oferece criptografia | Controle autenticado; IPP sem TLS nesta versão |

O PrintLink usa o aplicativo nos PCs e requer rede confiável. As alternativas podem funcionar melhor conforme a infraestrutura. Consulte também as [mudanças de RPC na impressão do Windows 11](https://learn.microsoft.com/pt-br/troubleshoot/windows-client/printing/windows-11-rpc-connection-updates-for-print) e a [descrição do monitor TCP/IP da Microsoft](https://learn.microsoft.com/en-us/troubleshoot/windows-server/printing/standard-port-monitor-for-tcpip).

## Requisitos

Para instalar, baixe `install.exe` na [release mais recente](https://github.com/vegosolutions/VegoPrintLink/releases/latest). O instalador inclui o runtime .NET.

- Windows 10 ou 11 x64, com a fila de impressão local funcionando no host.
- Aplicativo ativo nos dois PCs e a mesma chave de rede.
- Permissão administrativa para cadastrar uma nova fila IPP no Windows.
- .NET 10 Desktop Runtime para executar uma compilação dependente do framework. O instalador gerado pelo projeto inclui o runtime.

## Uso

1. Abra o Vego PrintLink nos PCs e inicie a rede com a mesma chave.
2. No host, selecione a impressora física e clique em **Compartilhar**.
3. No cliente, selecione a impressora descoberta ou adicione o IPv4 do host.
4. Clique em **Instalar no Windows** e autorize a instalação.
5. No aplicativo de origem, selecione a fila Vego PrintLink.

A descoberta usa UDP 49173. O controle autenticado usa TCP 49172 e o IPP usa TCP 49175 no host. Permita essas portas somente na rede privada confiável.

## Limitações e segurança

Esta é uma versão experimental. O caminho IPP atual aceita PWG Raster em cinza, A4 e uma face. Recursos como cor, bandejas e frente e verso ainda precisam de implementação e validação em equipamentos reais.

**O tráfego IPP usa HTTP sem TLS.** A chave autentica o canal de controle e o host libera temporariamente o IP do cliente. Documentos IPP podem ser observados na rede. Use somente em rede local confiável e nunca exponha as portas à internet. Para relatar uma vulnerabilidade, entre em contato com a Vego Solutions pelo [site](https://vegosolutions.com.br/).

Se a descoberta por broadcast estiver bloqueada e o IP do host mudar, atualize o endereço cadastrado. A confirmação de envio à fila não comprova a saída física do papel.

## Compilar

Instale o SDK .NET 10 no Windows. Na raiz do projeto:

```powershell
dotnet restore src/Vego.Print.Desktop/Vego.Print.Desktop.csproj --configfile NuGet.Config
dotnet build src/Vego.Print.Desktop/Vego.Print.Desktop.csproj -c Release --no-restore
```

Para gerar o instalador x64 com runtime incluído, é necessário acesso ao NuGet e ao compilador C# do .NET Framework fornecido com o Windows.

```powershell
dotnet restore src/Vego.Print.Desktop/Vego.Print.Desktop.csproj -r win-x64 -p:SelfContained=true --source https://api.nuget.org/v3/index.json
python installer/build-installer.py
```

O instalador e o ZIP portátil são gravados em `artifacts/Vego-PrintLink-v1.2/`. Os binários gerados ficam fora do Git.

## Testes

```powershell
dotnet run --project tests/Vego.Print.Core.Tests
dotnet run --project tests/Vego.Print.Discovery.Tests
dotnet run --project tests/Vego.Print.Layout.Tests
powershell -NoProfile -ExecutionPolicy Bypass -File tests/Test-IppQueueSelection.ps1
```

Os testes automatizados usam destinos simulados. A instalação de filas e a impressão física exigem validação em PCs reais.

Para regenerar as imagens ilustrativas, execute `dotnet run --project tools/PrintLink.DocShots` na raiz do projeto no Windows.

## Estrutura

- `src/Vego.Print.Core` — protocolo e processamento de raster.
- `src/Vego.Print.Desktop` — interface Windows, descoberta, IPP e integração com a fila.
- `installer` — código e geração do instalador.
- `design` — identidade visual vetorial e geração dos ícones.
- `tests` — testes automatizados.
- [SPEC.md](SPEC.md) — requisitos e histórico técnico.

## Licença

Código distribuído sob a [licença MIT](LICENSE). Os nomes e marcas Vego permanecem de seus respectivos titulares.
