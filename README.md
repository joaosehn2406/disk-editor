# Disk Editor — File Crispr

O **File Crispr** é um editor hexadecimal de disco para Linux e Windows: abre o disco inteiro, lê e grava setores por LBA, interpreta MBR, EBR e GPT com um parser próprio em C e também edita arquivos. A interface busca a aparência de um utilitário clássico do Windows XP, com barras, painéis e controles inspirados nos programas daquela época.

## Objetivo

O projeto pretende oferecer uma forma visual de examinar o conteúdo de um arquivo byte a byte. A pessoa usuária deverá poder navegar por offsets e setores, consultar os valores em hexadecimal e ASCII, interpretar os dados selecionados e editar bytes com controle sobre as alterações.

## Escopo atual

O aplicativo lista os discos locais e suas partições, exibe hexadecimal e ASCII e navega por offset ou LBA. A área HEX permite editar um byte por vez em setores de um disco físico ou em um arquivo, com prévia, gravação forçada no dispositivo e releitura. No Linux, um auxiliar root libera a edição de qualquer arquivo, pasta ou disco, e o inspetor mostra em que setor do disco está cada byte de um arquivo.

## Funcionalidades planejadas

- Editar bytes em lote, acompanhar alterações pendentes e desfazer ou refazer operações.

## Tecnologia e direção

A aplicação usa **C#**, **.NET 10** e **Avalonia 12**, com um motor nativo em C. Roda no Linux e no Windows com a mesma interface, de visual inspirado no Windows XP.

A organização do projeto separa a apresentação visual, o estado da interface e o acesso às fontes de dados.

## Abrir e executar

### Detecção de discos físicos (Windows x64)

A detecção começa após escolher **Ferramentas → Detectar discos físicos** e autorizar a consulta. A enumeração usa interfaces de dispositivos do Windows; a capacidade e o tamanho do setor são consultados no dispositivo e as tabelas MBR, EBR e GPT são interpretadas pela DLL, sem consultar tabelas de partições já interpretadas pelo sistema. Dê duplo clique no disco no mapa ou em uma partição para ir ao seu setor inicial. Os offsets e LBAs são absolutos em relação ao início do disco. Uma tabela ausente resulta em um disco sem partições; erros de acesso e tabelas inválidas são mostrados no painel. O parser valida os CRCs do cabeçalho e da tabela GPT primários, mas não recupera dados do GPT de reserva. Discos híbridos são tratados como GPT. Acesso a alguns dispositivos pode exigir executar o aplicativo como administrador; dispositivos desconectados ou protegidos podem falhar individualmente.

Quando a barra de status mostra **Físico · gravável**, o handle do disco permite solicitar escrita. Navegue ao LBA, selecione um byte, clique em **Editar** e confirme em **Gravar no disco físico**. O Windows pode recusar a gravação bruta em setores dentro de partições montadas, inclusive no `C:` do host. Para ensaiar a escrita física, use um dispositivo descartável com um setor de teste fora dos volumes montados. [Restrições de gravação do Windows](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-writefile)

Instale o SDK do .NET 10, CMake e Visual Studio Build Tools com ferramentas C++ para Windows x64. Na raiz, compile e execute a interface. O build compila automaticamente a DLL nativa para Windows x64:

```powershell
dotnet build DiskEditor.sln
dotnet run --project src/DiskEditor.App
```

O build usa os fontes de `src/DiskEditor.App/Native`, gera `native/build/<Configuration>/diskengine.dll` e copia a DLL para as pastas de execução e publicação. Alterações no código nativo são recompiladas automaticamente. CMake e Visual Studio Build Tools com ferramentas C++ x64 precisam estar instalados. Após instalar, reabra o terminal ou o Rider para atualizar o PATH.

Abra `DiskEditor.sln` no Rider. Para iniciar pelo terminal, execute na raiz do projeto:

```bash
dotnet run --project src/DiskEditor.App
```

Para compilar a solução:

```bash
dotnet build DiskEditor.sln
```

É necessário ter o SDK do .NET 10 instalado. O projeto restaura as dependências do Avalonia e do CommunityToolkit.Mvvm durante a compilação.

### Discos locais no Linux

Ao abrir, o File Crispr vai direto para a detecção dos discos locais. O motor nativo (`Native/linux.c`) lista `/sys/block`, abre cada `/dev/<disco>`, consulta capacidade e tamanho de setor por `ioctl` e passa as tabelas MBR, EBR e GPT pelo mesmo `parser.c`. Cada partição mostra o dispositivo (`/dev/nvme0n1p3`), o tipo e os pontos de montagem, que podem ser expandidos como pastas.

- Duplo clique no disco ou na partição abre os setores em leitura e gravação.
- Duplo clique em um arquivo de uma partição montada (ou **Arquivo → Abrir**) abre o arquivo em leitura e gravação.
- Selecione um byte e clique em **Editar** para gravar. A gravação é relida para conferência.

#### Do offset no arquivo ao setor no disco

Com um arquivo aberto, o inspetor mostra em **Localização no disco** onde o byte selecionado está: disco, offset absoluto, LBA, partição e extent. **Ir para o setor no disco** abre o disco já nesse byte. O motor nativo obtém os extents com `FIEMAP` (`de_file_extents`) e soma o início da partição lido em `/sys/class/block`. Em ext4, vfat e xfs o endereço do `FIEMAP` já é o offset na partição. No btrfs ele é um endereço lógico: `de_btrfs_map` lê a árvore de chunks (`BTRFS_IOC_TREE_SEARCH`, exige root e passa pelo auxiliar) e converte em offset no dispositivo, para os perfis single, DUP e RAID1. O inspetor avisa quando o extent está comprimido (padrão do Fedora com `compress=zstd`), é inline nos metadados, pré-alocado ou num buraco de arquivo esparso. No btrfs, gravar o setor direto invalida a soma de verificação do bloco, e cada gravação pelo arquivo move o bloco por copy-on-write, então a localização é recalculada depois de cada edição.

O build gera `native/build/linux/libdiskengine.so` com o `cc` do sistema:

```bash
sudo dnf install gcc
dotnet build DiskEditor.sln
```

Ao abrir, o File Crispr pergunta como detectar os discos. **Editar tudo como root** chama o `pkexec` (ou o `sudo`, pedindo a senha num modal, se o `pkexec` não existir) uma vez por sessão e inicia um auxiliar root: o próprio aplicativo com `--elevated-helper`. A interface continua rodando como o seu usuário. Quando um arquivo, pasta, partição ou disco é negado, o auxiliar o abre como root e devolve o descritor por um socket Unix (`SCM_RIGHTS`) em `$XDG_RUNTIME_DIR`. A partir daí tudo abre para gravação, inclusive `/etc`, `/root` e os `/dev/*`. Se você recusar no início, o mesmo modal aparece ao abrir algo protegido, e também fica em **Ferramentas → Editar tudo como root…**. O auxiliar encerra junto com o aplicativo. Gravar setores brutos de uma partição montada (inclusive a raiz) pode corromper o sistema de arquivos; em btrfs a alteração quebra as somas de verificação. Prefira editar pelo arquivo quando a partição estiver montada.

### Navegar pelos setores

Após autorizar a detecção, dê duplo clique em um disco ou partição no mapa. Use o campo LBA e o botão Ir para abrir um setor; os botões Setor anterior/seguinte navegam um setor por vez. Offset e LBA aceitam decimal ou hexadecimal com prefixo 0x. O tamanho lógico do setor é consultado no dispositivo, e os endereços são limitados à capacidade do disco. A seleção de uma partição mantém os endereços absolutos do disco. Arquivos abrem para leitura e gravação quando o sistema permite. Se o Windows negar o acesso ao disco físico, execute o aplicativo como administrador.
