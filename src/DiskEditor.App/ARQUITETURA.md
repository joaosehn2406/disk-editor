# Arquitetura do File Crispr

O File Crispr é um editor hexadecimal que roda no Windows principal. A mesma interface mostra arquivos, discos físicos do host e o disco de inicialização de uma VM Windows 10. A edição por LBA é habilitada para o disco virtual da sessão e para discos físicos que o Windows abre com permissão de gravação. Dentro da VM, um utilitário separado localiza um arquivo NTFS pelo nome e confere o byte lido pelo Windows convidado.

## Componentes

| Componente | Responsabilidade |
| --- | --- |
| [Program e Avalonia](Program.cs) e [App](App.axaml.cs) | Iniciam o aplicativo .NET 10 e associam a janela ao `MainViewModel`. |
| [MainViewModel](ViewModels/MainViewModel.cs), [sessão da VM na interface](ViewModels/MainViewModel.VirtualMachine.cs) e [HexViewport](Controls/HexViewport.cs) | O modelo guarda a fonte ativa, o tamanho do setor, o offset selecionado e os bytes visíveis. O controle desenha o hexadecimal e o ASCII e comunica a seleção. A interface reaproveita os comandos de navegação para as três fontes. |
| [DiskScanner](Services/DiskScanner.cs), [diskengine](Native/diskengine.h) e [PhysicalDisk](Services/PhysicalDisk.cs) | Descobrem e interpretam discos físicos. A DLL em C é chamada por P/Invoke e devolve os discos e as partições por callbacks. O editor usa um handle Win32 para ler setores e gravá-los quando permitido. |
| [QemuVmSession](Services/QemuVmSession.cs), [QmpClient](Services/QmpClient.cs) e [NbdClient](Services/NbdClient.cs) | Iniciam o QEMU, identificam o disco de boot e abrem uma conexão local para ler e gravar os setores desse disco. São serviços .NET separados da DLL nativa. |
| [FileCrisprGuest](../../tools/guest/FileCrisprGuest.c) | Executável C dentro do Windows 10. Cria o arquivo de prova, calcula o LBA pelo nome do arquivo e mostra o byte relido pelo convidado. |
| [GuestFileClient](Services/GuestFileClient.cs) e [auxiliar de navegação](../../tools/guest/FileCrisprFiles.ps1) | Consultam os volumes, listam pastas e leem arquivos do convidado por uma porta serial emulada pelo QEMU. |

```mermaid
flowchart LR
    UI["Avalonia · HexViewport"] --> VM["MainViewModel"]
    VM --> File["Arquivo local · leitura"]
    VM --> Host["Disco físico do host · acesso conforme o Windows"]
    VM --> Session["QemuVmSession"]
    Session -->|QMP · controle| QEMU["Processo QEMU"]
    Session -->|NBD · leitura, escrita e flush| Disk["Nó QCOW2 do disco de boot"]
    QEMU --> Disk
    Guest["Windows 10 convidado · C:"] -->|Controlador IDE virtual| Disk
    VM -->|Serial · diretórios e arquivos| Browser["Auxiliar de navegação da VM"]
    Browser --> Guest
    Helper["FileCrisprGuest"] -->|Arquivo NTFS pelo nome| Guest
    Disk --> Base["Imagem base Windows 10"]
```

## Leitura de arquivos e discos físicos

- Para um arquivo comum, a fonte é um `FileStream` aberto com `FileAccess.Read`.
- Na detecção de discos físicos, a DLL usa SetupAPI para encontrar dispositivos. A capacidade e o tamanho lógico do setor vêm de consultas ao Windows. O código nativo lê os setores para interpretar **MBR**, a cadeia de **EBR** das partições lógicas e **GPT**. No GPT, valida os CRCs do cabeçalho primário e da tabela de partições. [Enumeração no Windows](Native/windows.c), [parser de partições](Native/parser.c)
- O mapa usa a identificação do disco e o início da partição para navegar. Os endereços no editor são absolutos em relação ao início do disco. O `PhysicalDisk` alinha a leitura a setores completos e mantém o mesmo handle entre prévia e gravação. A gravação respeita os limites impostos pelo Windows a volumes montados.
- O build do .NET aciona CMake e MSVC x64 para gerar `diskengine.dll` e copiar a DLL para a pasta de saída. [Projeto .NET](DiskEditor.App.csproj), [CMake](Native/CMakeLists.txt)

## Disco da VM e gravação por LBA

**A imagem base é a instalação pronta.** O QEMU abre um overlay QCOW2 exclusivo para cada sessão. Um bloco que já mudou é lido do overlay. Os demais vêm da base. Isso permite iniciar outra sessão com o mesmo conteúdo original, inclusive com o arquivo de prova.

**QMP controla a sessão.** É o protocolo JSON do monitor do QEMU. O aplicativo identifica o disco IDE de boot, confirma o nó lógico `os`, inicia o servidor NBD e registra uma exportação gravável. `share-rw=on` permite que o dispositivo do convidado compartilhe a permissão de escrita com a exportação. QMP e NBD são acessados por TCP em `127.0.0.1`.

**NBD carrega os bytes.** O cliente negocia capacidade, tamanho de bloco e suporte a escrita e flush. O perfil da VM apresenta setores lógicos de 512 bytes. Assim, `offset = LBA × 512 + posição no setor`. Por exemplo, o byte 3 do LBA 20 começa no offset 10.243. O tamanho lógico do setor é a unidade que o dispositivo apresenta ao convidado. O tamanho de cluster do NTFS corresponde à unidade de alocação do sistema de arquivos.

**O painel esquerdo combina duas fontes.** A DLL em C interpreta a tabela de partições do disco virtual com leituras NBD. O auxiliar do convidado informa as letras e os offsets dos seus volumes e enumera o conteúdo de uma pasta quando ela é expandida. O host associa cada volume à partição pelo offset. Os arquivos abrem em somente leitura, com blocos buscados conforme a área hexadecimal navega. A comunicação serial termina em loopback no host e em COM1 no convidado.

Quando a pessoa confirma **Editar byte**, o app segue esta ordem:

1. Relê o setor completo e compara os bytes com a prévia. Se houver diferença, pede que a pessoa reabra a edição.
2. Confirma o estado `running` pelo QMP, troca o byte no buffer e grava o setor inteiro pelo NBD.
3. Envia `FLUSH`, relê e confere o setor inteiro. Depois atualiza o hexadecimal, o ASCII e o inspetor.
4. Se a conexão cair depois do envio, informa que o resultado é indeterminado e relê o setor na reconexão antes de liberar outra gravação.

O editor serializa suas operações de disco. O Windows convidado continua concorrendo pelo mesmo disco, então é possível uma gravação do convidado acontecer depois da comparação da prévia. A demo usa um arquivo dedicado sem escritores concorrentes.

## Acesso por nome e prova dentro de C:

O auxiliar abre `C:\Demo\prova.bin` pelo nome e usa `FSCTL_GET_RETRIEVAL_POINTERS` para localizar o primeiro cluster alocado. `FSCTL_GET_RETRIEVAL_POINTER_BASE` fornece a base da área de clusters no volume. `IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS` informa em qual disco fica `C:` e o início e o tamanho do volume. Para o primeiro byte do arquivo de prova:

```text
offset no disco = início de C: em bytes + base dos LCNs em bytes + LCN × bytes por cluster
LBA absoluto    = offset no disco / bytes por setor lógico
```

O operador leva o LBA para a interface do host. Para verificar o efeito, o auxiliar reabre o mesmo arquivo com `FILE_FLAG_NO_BUFFERING` e lê com buffer, comprimento e offset alinhados. A prova mostra o LBA dentro do intervalo de `C:`, o byte `41 → 42` e o tempo de atividade crescente no convidado. O [script de prova](../../tools/Test-FileCrisprVm.ps1) também imprime o PID e o estado `running` antes e depois da gravação.

## Perguntas prováveis na apresentação

| Pergunta | Resposta curta |
| --- | --- |
| Por que usar QMP e NBD? | QMP instrui o QEMU a expor o disco e consulta o estado da VM. NBD transporta as leituras e gravações dos blocos. |
| Por que exportar o nó QCOW2? | O nó entrega a visão lógica do disco que o convidado enxerga. O arquivo QCOW2 no host também contém metadados próprios, como tabelas de alocação. |
| Onde entra a DLL em C? | Na detecção de discos físicos e na interpretação das tabelas dos discos físicos e virtuais. Na VM, o parser recebe os setores do cliente NBD em C#. |
| Por que o arquivo de prova tem 64 KiB? | Queremos um conteúdo NTFS não residente, com clusters alocados que possam ser mapeados até o setor do disco. O auxiliar valida que o primeiro extent existe. |
| O `FLUSH` invalida o cache do arquivo no Windows? | O flush atua sobre o caminho de gravação do disco virtual. A releitura do arquivo pelo Windows usa `FILE_FLAG_NO_BUFFERING` para evitar o cache de dados do sistema de arquivos. |
| Por que a VM demora mais em TCG? | TCG traduz instruções em software. WHPX usa a plataforma de hipervisor do Windows para aceleração por hardware. A preparação atual da VM está rodando em TCG. |
| Como mostrar que o setor pertence a `C:`? | Exibir o início e o tamanho do volume, o LBA mapeado pelo nome e o mesmo byte relido pelo Windows enquanto o tempo de atividade continua subindo. |

## Estado da verificação em 3 de dezembro de 2026

O build da interface e o do auxiliar passaram. A prova de transporte com `qemu-io` gravou, executou flush e releu setores de uma imagem descartável com WHPX e TCG. O controle com `share-rw=off` produziu o conflito de permissão esperado.

Na prova com Windows 10 em TCG, o script de terminal gravou o byte zero do **LBA 2048768** em um overlay do disco de boot. O offset **1.048.969.216** estava dentro do intervalo de `C:`, de **53.477.376** a **68.133.864.448** bytes, com limite superior exclusivo. O QEMU permaneceu em `running` com PID **10340**. O auxiliar reabriu `C:\Demo\prova.bin` pelo nome e retornou **`41` (A) → `42` (B)** no mesmo LBA. O tempo de atividade do convidado aumentou de **418.906** para **496.937 ms**. A leitura da imagem base ainda retornou `41`.

A prova ao vivo foi executada pelo script de terminal com o convidado no Modo de Auditoria. Na tentativa de abrir a interface, o Windows bloqueou o carregamento de `Avalonia.Themes.Simple.dll` pela política de Controle de Aplicativo (evento 3077). A prova pela interface depende da liberação autorizada das dependências neste host. [Roteiro de preparação e demonstração](../../README.md)
