# Arquitetura do File Crispr

O File Crispr é um editor hexadecimal de disco para Linux e Windows. Ele abre o disco inteiro, lê e grava setores brutos por LBA e interpreta as tabelas MBR, EBR e GPT com um parser próprio em C. Também edita arquivos e mostra em que setor do disco está cada byte do arquivo.

- **No Linux** a interface mostra os discos locais (`/dev/nvme0n1`, `/dev/sda`…), as partições com seus pontos de montagem e os arquivos de cada partição. Tudo abre para gravação. O que exige root passa por um auxiliar iniciado com `pkexec` ou `sudo`.
- **No Windows** a mesma interface mostra arquivos e discos físicos. A edição por LBA vale para os discos que o Windows abre com permissão de gravação (em geral, executando como administrador).

## Componentes

| Componente | Responsabilidade |
| --- | --- |
| [Program e Avalonia](Program.cs) e [App](App.axaml.cs) | Iniciam o aplicativo .NET 10 e associam a janela ao `MainViewModel`. Com `--elevated-helper`, o mesmo executável vira o auxiliar root, sem interface. |
| [MainViewModel](ViewModels/MainViewModel.cs), [edição](ViewModels/MainViewModel.Editing.cs) e [HexViewport](Controls/HexViewport.cs) | O modelo guarda a fonte ativa (arquivo ou disco), o tamanho do setor, o offset selecionado, os bytes visíveis e a localização no disco do byte de um arquivo. Ele também prepara a prévia e aplica a gravação de um byte. O controle desenha o hexadecimal e o ASCII e comunica a seleção. |
| [DiskScanner](Services/DiskScanner.cs), [diskengine](Native/diskengine.h) e [PhysicalDisk](Services/PhysicalDisk.cs) | Descobrem e interpretam discos físicos. A biblioteca em C (`libdiskengine.so` ou `diskengine.dll`) é chamada por P/Invoke e devolve os discos e as partições por callbacks. O editor lê e grava setores inteiros pelo descritor do dispositivo (`/dev/...` ou handle Win32). |
| [parser.c](Native/parser.c), [linux.c](Native/linux.c) e [windows.c](Native/windows.c) | O parser é o mesmo nas duas plataformas e lê os setores por uma função recebida como parâmetro. Cada plataforma tem seu arquivo de enumeração. No Linux, `linux.c` também obtém os extents de um arquivo (`FIEMAP`) e traduz endereços do btrfs. |
| [VolumeLookup](Services/VolumeLookup.cs) e [DiskMapPanel](Views/Components/DiskMapPanel.axaml.cs) | Associam cada partição ao ponto de montagem (`/proc/self/mountinfo` no Linux, letras de unidade no Windows) e montam a árvore de discos, partições, pastas e arquivos. |
| [ElevatedAccess](Services/ElevatedAccess.cs) e [ElevationPrompt](Views/ElevationPrompt.cs) | Linux. Pedem permissão num modal, iniciam o auxiliar root com `pkexec` (ou `sudo` com senha) e recebem dele descritores já abertos por um socket Unix. |
| [FileLocator](Services/FileLocator.cs) e [DataInspectorPanel](Views/Components/DataInspectorPanel.axaml) | Linux. Convertem o offset dentro de um arquivo no offset absoluto e no LBA do disco e oferecem **Ir para o setor no disco**. |

```mermaid
flowchart LR
    UI["Avalonia · HexViewport"] --> Model["MainViewModel"]
    Model --> File["Arquivo local · leitura e gravação"]
    Model --> Host["Disco físico do host · /dev ou PhysicalDrive"]
    Model --> Locator["FileLocator · arquivo → setor"]
    Locator -->|FIEMAP| Engine["libdiskengine · C"]
    Model --> Root["ElevatedAccess"]
    Root -->|pkexec ou sudo| Helper["Auxiliar root · --elevated-helper"]
    Helper -->|descritor por SCM_RIGHTS| Model
```

## Camadas

Cada pedido da interface desce por cinco camadas. A interface nunca toca o disco diretamente.

| Camada | Arquivos | Papel |
| --- | --- | --- |
| Interface | `Views/`, `Controls/HexViewport.cs`, `Styles/` | Desenha e repassa cliques. |
| Estado | `ViewModels/` | Sabe o que está aberto e decide se dá para editar. |
| Serviços C# | `Services/` | Acesso a disco, detecção, montagens, auxiliar root, mapeamento arquivo → setor. |
| Motor nativo C | `Native/` | Enumeração de discos, tabelas de partição, extents e btrfs. |
| Kernel | — | `open`, `pread`, `pwrite`, `fsync`, `ioctl`, `/sys/block`, `/proc/self/mountinfo` (ou as APIs Win32). |

## Discos locais no Linux

**Detecção.** Ao abrir, o aplicativo pergunta como detectar os discos: como root, como o próprio usuário ou não detectar. `de_scan` em [linux.c](Native/linux.c) percorre `/sys/block`, abre `/dev/<disco>` somente para leitura e consulta `BLKGETSIZE64` (capacidade) e `BLKSSZGET` (setor lógico). Em seguida passa as leituras ao mesmo [parser](Native/parser.c) usado no Windows. Quando o usuário não tem acesso ao dispositivo, o disco aparece com o erro e com o tamanho lido em `/sys/block/<disco>/size`. Se o root estiver liberado, o [DiskScanner](Services/DiskScanner.cs) reabre o disco pelo auxiliar e interpreta a tabela por `de_parse`.

**Partições e montagens.** O [VolumeLookup](Services/VolumeLookup.cs) lê o início de cada partição em `/sys/block/<disco>/<partição>/start` (em unidades de 512 bytes) e cruza o dispositivo com a origem de cada montagem em `/proc/self/mountinfo`. Assim a árvore mostra, por exemplo, `/dev/nvme0n1p3 — Linux · /, /home`. Cada ponto de montagem abre como pasta.

**Gravação.** O [PhysicalDisk](Services/PhysicalDisk.cs) abre o `/dev` inteiro com `O_RDWR`. A edição de um byte relê o setor, compara com a prévia, grava o setor inteiro com `pwrite`, chama `fsync` e relê para conferir. O kernel pode recusar escrita em partição montada quando `CONFIG_BLK_DEV_WRITE_MOUNTED` está desligado. Gravar setores de uma partição montada passa por fora do sistema de arquivos e pode corrompê-lo.

**Arquivos.** Arquivos abrem com `FileAccess.ReadWrite`. A edição grava só o byte alterado com `RandomAccess.Write`, força o disco com `Flush(true)` (`fsync`) e relê para conferir.

**Build.** O [projeto .NET](DiskEditor.App.csproj) compila `parser.c` e `linux.c` com o `cc` do sistema em `native/build/linux/libdiskengine.so` antes do C# e copia a biblioteca para a pasta de saída. Sem compilador, o build emite um aviso e a detecção de discos fica indisponível.

## Auxiliar root no Linux

Rodar a janela inteira como root costuma falhar no GNOME/Wayland. Por isso só um processo pequeno roda como root, e a interface continua como o usuário.

1. Uma abertura negada (`EACCES`/`EPERM`) gera `ElevationRequiredException`. O [ElevationPrompt](Views/ElevationPrompt.cs) pergunta se pode editar tudo como root. A mesma ação fica em **Ferramentas → Editar tudo como root…** e no modal de abertura.
2. O [ElevatedAccess](Services/ElevatedAccess.cs) cria um socket `SOCK_SEQPACKET` em `$XDG_RUNTIME_DIR` (pasta `0700` do usuário) e executa `pkexec <dotnet> DiskEditor.App.dll --elevated-helper <socket>`. Sem `pkexec`, ou se ele não tiver agente de autenticação, usa `sudo -S` com a senha digitada num modal.
3. O auxiliar conecta no socket e atende três operações em JSON: `open` (arquivo ou dispositivo), `list` (pasta protegida, em pacotes de 200 entradas) e `btrfsmap` (endereço lógico do btrfs → offset no dispositivo).
4. Em `open`, o auxiliar abre o caminho com `O_RDWR` (ou só leitura, se for o caso) e devolve o descritor com `sendmsg` e `SCM_RIGHTS`. A interface recebe com `recvmsg` e passa a ler e gravar diretamente por ele.
5. O auxiliar encerra quando o socket fecha, junto com o aplicativo. A senha é pedida uma vez por sessão.

```mermaid
sequenceDiagram
    participant UI as Interface (usuário)
    participant PK as pkexec / sudo
    participant H as Auxiliar (root)
    UI->>UI: socket em $XDG_RUNTIME_DIR
    UI->>PK: dotnet DiskEditor.App.dll --elevated-helper socket
    PK->>H: senha confirmada, inicia como root
    H->>UI: conecta no socket
    UI->>H: {"op":"open","path":"/etc/fstab"}
    H-->>UI: {"ok":true} + descritor (SCM_RIGHTS)
    UI->>UI: pread / pwrite / fsync no descritor
```

## Do offset no arquivo ao setor no disco (Linux)

Com um arquivo aberto, o inspetor mostra o disco, o offset absoluto, o LBA, a partição e o extent do byte selecionado. **Ir para o setor no disco** abre o disco já nesse byte.

1. `de_file_info_get` informa o dispositivo (`major:minor`) e o tipo do sistema de arquivos (`statfs`).
2. `de_file_extents` pede os extents com `FS_IOC_FIEMAP` e `FIEMAP_FLAG_SYNC`. O [FileLocator](Services/FileLocator.cs) acha o extent que contém o offset.
3. Em ext4, vfat e xfs, `fe_physical` já é o offset dentro da partição. A partição e o disco vêm de `/sys/dev/block/<major>:<minor>`.
4. No btrfs, `fe_physical` é um endereço lógico. `de_btrfs_map` busca o `CHUNK_ITEM` que o contém na árvore de chunks (`BTRFS_IOC_TREE_SEARCH`, exige root e passa pelo auxiliar) e calcula `offset = stripe.offset + (lógico − início do chunk)`. `BTRFS_IOC_DEV_INFO` dá o dispositivo. Os perfis single, DUP e RAID1 são suportados; RAID0, 10, 5 e 6 não.
5. `offset no disco = início da partição + offset na partição` e `LBA = offset no disco / setor lógico do disco`.

```text
/boot/config-6.19.10-300.fc44.x86_64, byte 0 (ext4 em /dev/nvme0n1p2)
offset na partição = 208.752.640
início da partição = 1.230.848 × 512 = 630.194.176
offset no disco    = 838.946.816
LBA                = 838.946.816 / 512 = 1.638.568
```

O inspetor avisa quando o byte não tem um setor direto ou quando o setor não mostra o mesmo conteúdo do arquivo:

- **Comprimido** (`FIEMAP_EXTENT_ENCODED`): o Fedora monta o btrfs com `compress=zstd`, e o setor guarda bytes comprimidos.
- **Inline**: arquivos pequenos ficam dentro dos metadados, sem setor próprio.
- **Pré-alocado** ou **buraco** de arquivo esparso.
- **btrfs**: cada bloco tem soma de verificação, então alterar o setor direto faz a leitura do arquivo falhar com erro de E/S. Cada gravação pelo arquivo move o bloco (copy-on-write), por isso a localização é recalculada depois de cada edição.

## Leitura de arquivos e discos físicos no Windows

- Para um arquivo comum, a fonte é um `FileStream` aberto com `FileAccess.ReadWrite` quando o Windows permite, ou somente leitura.
- Na detecção de discos físicos, a DLL usa SetupAPI para encontrar dispositivos. A capacidade e o tamanho lógico do setor vêm de consultas ao Windows. O código nativo lê os setores para interpretar **MBR**, a cadeia de **EBR** das partições lógicas e **GPT**. No GPT, valida os CRCs do cabeçalho primário e da tabela de partições. [Enumeração no Windows](Native/windows.c), [parser de partições](Native/parser.c)
- O mapa usa a identificação do disco e o início da partição para navegar. Os endereços no editor são absolutos em relação ao início do disco. O `PhysicalDisk` alinha a leitura a setores completos e mantém o mesmo handle entre prévia e gravação. A gravação respeita os limites impostos pelo Windows a volumes montados.
- O build do .NET aciona CMake e MSVC x64 para gerar `diskengine.dll` e copiar a DLL para a pasta de saída. [Projeto .NET](DiskEditor.App.csproj), [CMake](Native/CMakeLists.txt)

## Perguntas prováveis na apresentação

| Pergunta | Resposta curta |
| --- | --- |
| É um editor de disco ou de arquivo? | De disco: abre o `/dev` inteiro e grava setores brutos por LBA, com parser próprio de MBR, EBR e GPT. Também edita arquivos, e o inspetor mostra em que setor do disco cada byte do arquivo está. |
| Por que o parser não usa as partições que o Linux já conhece? | Para interpretar a tabela a partir dos bytes do disco. O sysfs só é usado para saber onde cada partição está montada. |
| Por que um auxiliar root em vez de rodar tudo com `sudo`? | A janela gráfica como root costuma falhar no Wayland. O auxiliar só abre o recurso e devolve o descritor; a interface continua como o usuário. |
| Como o descritor passa de um processo para outro? | Por um socket Unix, com `sendmsg` e mensagem de controle `SCM_RIGHTS`. O kernel duplica o descritor no processo que recebe. |
| Como se acha o setor de um arquivo no Linux? | `FIEMAP` lista os extents. Em ext4 o endereço já é físico; no btrfs ele é lógico e é traduzido pela árvore de chunks. Soma-se o início da partição. |
| Por que o setor de um arquivo da home não bate com o arquivo? | O btrfs do Fedora comprime os dados com zstd. Arquivos de `/boot` (ext4) batem byte a byte. |
| Onde entra a biblioteca em C? | Na detecção de discos, na interpretação das tabelas de partição, nos extents dos arquivos (`FIEMAP`) e na tradução de endereços do btrfs. O parser recebe os setores por uma função de leitura, então serve para o disco local e para o descritor vindo do auxiliar root. |

## Estado da verificação em 3 de dezembro de 2026

Linux (Fedora 44). O build com o `cc` do sistema gerou `libdiskengine.so` sem avisos. `de_scan` encontrou `/dev/nvme0n1` (512.110.190.592 bytes, setor de 512) e `/dev/zram0`. Sem root, os dois aparecem com erro de permissão, como esperado. O `VolumeLookup` associou as três partições (`p1` em 1.048.576, `p2` em 630.194.176 e `p3` em 2.777.677.824 bytes) aos pontos de montagem. O auxiliar, executado como usuário num teste, abriu um arquivo, entregou o descritor por `SCM_RIGHTS`, gravou `41 42 43 → 41 5A 43`, listou as 2.551 entradas de `/usr/bin` e encerrou ao fechar o socket. O `FileLocator` mapeou `/boot/config-6.19.10-300.fc44.x86_64` ao LBA 1.638.568 de `/dev/nvme0n1`. Falta confirmar com a senha de root a abertura pelo `pkexec`, a conversão de endereços do btrfs e a conferência dos bytes no setor mapeado.
