# Impressora na Rede — Especificação do projeto

### Atualização 1.2 · Vego PrintLink

- Nome comercial e identidade visual aplicados à interface, ao executável, à bandeja e aos ícones do Windows.
- Instalador por usuário para Windows x64 com runtime .NET incluído, atalhos opcionais e desinstalação pelo Windows.
- Atualizações preservam configurações e filas existentes. O aplicativo anterior deve ser encerrado antes da instalação.
- Novas filas usam o nome Vego PrintLink. Filas antigas mantêm seus nomes para evitar interrupções.

### Atualização 1.1 IPP Preview

- O instalador consulta as filas após a solicitação, aguarda sua disponibilidade e identifica a fila pela porta IPP ou por uma única fila IPP recém-criada. Quando necessário, usa Rename-Printer para padronizar o nome.
- Se a confirmação falhar após a solicitação, o proxy é mantido e o instalador mostra o diagnóstico. A identificação por nome automático é uma hipótese para o erro relatado, ainda a confirmar na máquina afetada.

### Atualização 1.0 IPP Preview

- O host expõe um endpoint IPP experimental em TCP 49175 enquanto compartilha uma impressora. O cliente instala uma fila IPP do Windows sem exigir o driver específico do fabricante.
- Um proxy local de loopback mantém a URL da fila estável e atualiza o destino quando a descoberta identifica o host novamente. O aplicativo precisa estar ativo nos dois PCs.
- O host decodifica PWG Raster de 8 bits em cinza e renderiza pelo driver Windows local. A impressão inicial limita-se a A4, monocromática e uma face.
- O controle autenticado libera temporariamente o IP do cliente. O transporte IPP usa HTTP sem TLS, adequado somente à rede privada confiável de teste.
- Os trabalhos são serializados no host durante o encaminhamento ao driver. A prévia mantém dados em memória e limita tamanho e concorrência. Não há persistência de trabalhos IPP após falha.
- Filas antigas permanecem cadastradas. A instalação cria uma fila Vego IPP separada. Testes em loopback cobrem descoberta, protocolo, proxy e decodificação sintética. Instalação Windows e impressão física em dois PCs ainda precisam ser validadas.

### Atualização 0.12

Quando Add-PrinterPort falha, o instalador tenta prnport.vbs, se disponível, e verifica a porta LPR via CIM. Falhas mostram os dois diagnósticos.

### Atualização 0.11

O instalador exibe a mensagem original do PowerShell e o identificador do erro quando a criação da porta ou fila falha. A causa da falha LPR relatada ainda depende desse diagnóstico.

### Atualização 0.10

A instalação exibe o resultado em uma janela, verifica a fila existente e diferencia falhas de criação da porta e da fila. Cadastros locais cuja fila Windows foi removida podem ser reinstalados.

### Atualização 0.9

Diagnóstico de formato na fila do host e bloqueio de drivers virtuais conhecidos e de arquivos XPS/ZIP no caminho RAW. A falha relatada em impressoras físicas permanece em investigação. A integração universal requer renderização compatível com o driver do host.

Versão 0.8 · 21/12/2026 · Protótipo de integração Windows

## 1. Objetivo

Criar um aplicativo Windows para compartilhar impressoras locais pela rede, especialmente impressoras antigas cujo compartilhamento nativo do Windows falha. Cada computador pode atuar como host, cliente ou ambos. O usuário deve imprimir pelo menu normal dos programas após a configuração inicial.

## 2. Requisitos definidos

- Comunicação entre Windows 10 e Windows 11 nos dois sentidos, incluindo entre máquinas da mesma versão.
- O host escolhe quais impressoras locais compartilhar.
- Impressoras compartilhadas são descobertas automaticamente na rede e ficam disponíveis no diálogo de impressão do Windows para Word, Excel, navegadores, leitores de PDF e outros aplicativos.
- Após a configuração inicial, a conexão deve ser recuperada automaticamente, inclusive após reinicialização ou queda de rede, sem reconexão manual diária.
- O host recebe trabalhos de vários computadores e os encaminha à fila de impressão local, utilizando a impressora instalada no Windows.
- A fila deve ordenar os trabalhos destinados à mesma impressora e permitir que vários clientes enviem trabalhos simultaneamente.
- A HP LaserJet P1102 é um exemplo de interesse. Não há unidade física disponível para teste no momento.

## 3. Escopo inicial proposto

Windows 10 22H2 e Windows 11 de 64 bits, rede local, impressão em impressoras já instaladas e funcionais no host. A versão inicial deve priorizar a impressão convencional. Digitalização, USB genérico, acesso pela internet e impressão entre redes distintas ficam fora do primeiro escopo proposto.

Não é possível garantir compatibilidade com qualquer impressora sem validar o caminho de renderização e os drivers. A P1102 é descrita pela HP como host-based. A compatibilidade física será confirmada quando houver equipamento disponível.

## 4. Fluxo do usuário

1. Instalar o aplicativo em cada computador.
2. No host, selecionar uma impressora instalada e ativar o compartilhamento.
3. Nos clientes, descobrir o host e cadastrar a impressora no Windows após a autorização inicial.
4. No programa de origem, selecionar a impressora e imprimir normalmente.
5. O host recebe o trabalho, registra sua entrada e o encaminha à fila local.
6. Se o host ficar offline, o cliente mantém o cadastro e recupera a comunicação quando ele voltar.

## 5. Arquitetura proposta

```text
Word / Excel / navegador / PDF
             |
     Fila Windows do cliente
             |
       Transporte pela rede
             |
      Serviço do host
             |
       Fila local Windows
             |
       Driver instalado
             |
         Impressora
```

### Componentes propostos

- **Interface:** lista de impressoras locais e remotas, controle de compartilhamento, estado da conexão e trabalhos.
- **Serviço Windows:** inicia com o sistema, mantém descoberta e reconexão, recebe trabalhos e encaminha à fila local.
- **Descoberta:** anunciar hosts e impressoras na rede local. Usar identificadores persistentes para reconhecer uma impressora mesmo após mudança de IP e evitar duplicatas. Prever cadastro por endereço se a descoberta estiver bloqueada.
- **Fila:** receber trabalhos concorrentes, armazenar temporariamente quando necessário e encaminhar em ordem por impressora. O spooler do Windows controla a saída física.
- **Instalação no cliente:** registrar uma fila utilizável pelos aplicativos Windows e reconciliar seu estado na inicialização.

### Alternativas de integração a validar

| Alternativa | Benefício | Risco ou custo |
|---|---|---|
| IPP com processamento no host | Pode usar o driver IPP do Windows no cliente e o driver original no host | Exige receber formatos suportados e renderizá-los corretamente pelo driver local |
| Driver original no cliente e transporte de dados renderizados | Pode aproveitar o driver específico da impressora | Exige instalação do driver no cliente e integração com a fila ou porta de impressão |

A preferência inicial é validar IPP com processamento no host. O simples envio de PDF, imagem ou dados RAW à fila não garante que o driver aceite o conteúdo. A escolha definitiva depende de um teste de ponta a ponta no Windows 10 e 11.

## 6. Comportamento e confiabilidade

- Identificar cada trabalho com um ID e registrar estados de recebimento, envio à fila, erro e cancelamento.
- Confirmar recebimento apenas depois de armazenar o trabalho com segurança, conforme a política de retenção definida.
- Evitar reenvio automático quando não for possível saber se o Windows já aceitou o trabalho, para reduzir impressões duplicadas. Exibir a situação para decisão do usuário.
- Exibir impressora offline, fila pausada e erros conhecidos. O estado da fila Windows pode não confirmar que o papel foi efetivamente impresso.
- Manter o cadastro da impressora durante indisponibilidades. Não criar uma nova fila a cada descoberta.
- Definir limites de tamanho, espaço em disco e retenção dos documentos antes de liberar a versão de produção.

## 7. Segurança proposta

- Compartilhamento desativado por padrão até escolha do host.
- Autorizar clientes antes de aceitar documentos e proteger o transporte e a identidade do host.
- Restringir a exposição à rede local e configurar o firewall de forma explícita.
- Validar tamanho e formato dos trabalhos, limitar requisições e evitar registrar conteúdo dos documentos em logs.
- Apagar arquivos temporários conforme a política de retenção e executar serviços com o mínimo de privilégios necessário.

## 8. Validação e critérios de aceite

| Host | Cliente | Resultado esperado |
|---|---|---|
| Windows 10 | Windows 10 | Impressão e reconexão |
| Windows 10 | Windows 11 | Impressão e reconexão |
| Windows 11 | Windows 10 | Impressão e reconexão |
| Windows 11 | Windows 11 | Impressão e reconexão |

- Descobrir e cadastrar uma impressora uma única vez; ela aparece no diálogo de impressão.
- Enviar trabalhos do Word, Excel, navegador e leitor de PDF.
- Enviar trabalhos simultâneos de dois clientes e verificar a ordem e a integridade das páginas.
- Reiniciar host e cliente, mudar o IP do host e interromper a rede, verificando recuperação sem filas duplicadas.
- Testar impressora desligada, fila pausada, disco cheio e perda de conexão durante o envio.
- Começar com uma fila de teste ou impressora disponível. Validar a P1102 fisicamente quando estiver acessível.

## 9. Tecnologias propostas

- **C# com .NET 10 LTS:** linguagem e plataforma preferidas para a aplicação Windows.
- **WPF:** interface desktop para configuração e acompanhamento.
- **Worker Service como serviço Windows:** descoberta, comunicação e processamento da fila em segundo plano.
- **APIs de impressão Win32:** avaliar interoperabilidade para consultar filas e encaminhar trabalhos. Validar a renderização e o contexto de execução antes de definir a integração. A Microsoft não oferece suporte a `System.Printing` dentro de serviços Windows.
- **IPP:** protocolo candidato para impressão pela rede, sujeito ao teste de integração descrito na seção 5.
- **SQLite:** candidato para configurações e histórico de trabalhos. Documentos temporários terão política própria de retenção.

### Controle de espaço proposto

- Guardar no histórico apenas metadados necessários, como ID, impressora, origem, datas, estado e código de erro. Não armazenar o conteúdo dos documentos no banco.
- Limites iniciais configuráveis de 30 dias ou 10.000 registros de histórico por host, aplicando o limite atingido primeiro. Excluir os registros finalizados mais antigos em lotes.
- Preservar configurações e trabalhos ativos. Manter registros de trabalhos pendentes separados do histórico e sinalizar acúmulo de pendências.
- Monitorar o tamanho do banco e dos arquivos auxiliares SQLite, incluindo WAL. Usar 50 MB como limiar inicial de manutenção e revisar o crescimento após a limpeza. O limiar não garante um teto rígido para todo o banco.
- Executar checkpoints do WAL e manutenção de espaço quando apropriado, evitando operações pesadas durante a impressão. Se o espaço continuar crescendo, registrar alerta e apresentar o estado na interface.
- Manter documentos temporários fora do banco, com quota inicial proposta de 1 GB e limite por trabalho a definir. Remover arquivos após entrega confirmada à fila do Windows, conforme a política de recuperação. Ao atingir a quota, recusar novos trabalhos com erro claro, preservando os já aceitos.
- Testar limpeza, reinicialização durante manutenção, disco cheio e crescimento sob carga. Permitir ao administrador consultar uso de espaço e ajustar limites.

O .NET 10 é LTS até novembro de 2028. O suporte oficial do .NET a edições do Windows 10 é limitado, conforme a matriz da Microsoft. A execução no Windows 10 22H2 comum exige testes próprios e não implica suporte oficial.

Referências: [política .NET](https://dotnet.microsoft.com/en-us/platform/support/policy), [sistemas suportados](https://learn.microsoft.com/en-us/dotnet/core/install/windows), [serviço Windows](https://learn.microsoft.com/en-us/dotnet/core/extensions/windows-service), [restrições de System.Printing](https://learn.microsoft.com/en-us/dotnet/api/system.printing).

## 10. Decisões pendentes

- Confirmar versões e arquiteturas mínimas do Windows.
- Validar a integração IPP, os formatos recebidos e a renderização pelo driver local. Avaliar a alternativa com driver nos clientes se necessário.
- Confirmar a pilha proposta, o mecanismo de autorização e a distribuição do instalador.
- Definir política para trabalhos offline, cancelamento, retenção e limites de tamanho.
- Identificar recursos avançados a suportar, como bandejas, cópias, orientação e frente e verso.

## 11. Histórico

- **0.1** — Registro dos requisitos discutidos, arquitetura proposta, riscos e plano inicial de testes.
- **0.2** — Proposta de C# e .NET 10 com componentes Windows e ressalvas de suporte.
- **0.3** — Política proposta de retenção, manutenção do SQLite e quota de documentos temporários.
- **0.4** — Primeiro protótipo WPF em C#/.NET 10 com descoberta UDP autenticada, compartilhamento de uma impressora por sessão e envio de página de teste à fila Windows. Atividade limitada a 100 entradas em memória.
- **0.5** — Cadastro persistente de até 16 IPs de hosts, consulta autenticada por TCP e reconexão periódica. A interface mostra os IPv4 locais e registra mudanças no estado da conexão.
- **0.6** — Persistência por usuário com DPAPI, restauração da rede e do compartilhamento, bandeja e inicialização opcional no login. Instalação de fila Windows com driver local correspondente, porta TCP de loopback e encaminhamento criptografado ao host.
- **0.7** — Layout com rolagem vertical, controles adaptáveis e altura mínima para a lista de impressoras. Testes de medição WPF em três tamanhos de janela.
- **0.8** — Filas novas usam LPR local com contagem de bytes. O reparo administrativo altera a porta das filas existentes. Teste simulado verifica entrega sem depender do fechamento da conexão TCP.

### Estado do protótipo

- A comunicação usa chave compartilhada e HMAC. Os dados de impressão RAW usam criptografia autenticada. Metadados de descoberta e controle permanecem visíveis na rede. O protótipo deve ser usado em rede confiável.
- O aplicativo roda na sessão do usuário e pode permanecer na bandeja. Serviço Windows e funcionamento antes do login continuam pendentes.
- O cadastro de fila usa driver instalado no cliente e uma porta TCP de loopback. O host recebe dados RAW e os encaminha ao spooler local. A compatibilidade depende do driver e precisa ser validada com impressão real. IPP e SQLite continuam pendentes.
- A caixa de saída local usa limite de 100 MB por trabalho e 1 GB total. Trabalhos sem confirmação permanecem para reenvio manual após verificação da fila do host. O conteúdo temporário em disco não é criptografado.
- O receptor LPR escuta somente em loopback na porta 515. Drivers virtuais e fluxos XPS exigem integração específica e permanecem fora deste caminho de impressão RAW.
- A fila em memória é limitada a 32 trabalhos. Reinicializações podem perder trabalhos ainda não encaminhados.
- O envio à fila não comprova impressão física. A compatibilidade entre máquinas e com a P1102 requer testes reais.

Este arquivo é a referência do projeto. Atualizar requisitos, decisões e histórico conforme a implementação e os testes avançarem.
