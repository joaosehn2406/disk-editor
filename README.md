# Disk Editor — File Crispr

O **File Crispr** é um editor hexadecimal de disco para Linux: abre o disco inteiro, lê e grava setores por LBA, interpreta MBR, EBR e GPT com um parser próprio em C e também edita arquivos. A interface busca a aparência de um utilitário clássico do Windows XP, com barras, painéis e controles inspirados nos programas daquela época.

## Objetivo

O projeto pretende oferecer uma forma visual de examinar o conteúdo de um disco ou arquivo byte a byte. A pessoa usuária deverá poder navegar por offsets e setores, consultar os valores em hexadecimal e ASCII, interpretar os dados selecionados e editar bytes com controle sobre as alterações.

## Escopo atual

O aplicativo lista os discos locais e suas partições, exibe hexadecimal e ASCII e navega por offset ou LBA. A área HEX permite editar um byte por vez em setores de um disco ou em um arquivo, com prévia, gravação forçada no dispositivo e releitura. Um auxiliar root libera a edição de qualquer arquivo, pasta ou disco, e o inspetor mostra em que setor do disco está cada byte de um arquivo.

## Funcionalidades planejadas

- Editar bytes em lote, acompanhar alterações pendentes e desfazer ou refazer operações.

## Tecnologia

A aplicação usa **C#**, **.NET 10** e **Avalonia 12**, com um motor nativo em C (`libdiskengine.so`). Roda apenas no Linux.

A organização do projeto separa a apresentação visual, o estado da interface e o acesso às fontes de dados. Os detalhes estão em [ARQUITETURA.md](src/DiskEditor.App/ARQUITETURA.md).

## Compilar e executar

É necessário o SDK do .NET 10 e um compilador C (`gcc`). O build compila `parser.c` e `linux.c` em `native/build/libdiskengine.so`, copia a biblioteca para a pasta de execução e restaura as dependências do Avalonia e do CommunityToolkit.Mvvm. Alterações no código nativo são recompiladas automaticamente.

```bash
sudo dnf install gcc
```

```bash
dotnet build DiskEditor.sln
```

```bash
dotnet run --project src/DiskEditor.App
```

## Discos locais

Ao abrir, o File Crispr pergunta como detectar os discos. O motor nativo (`Native/linux.c`) lista `/sys/block`, abre cada `/dev/<disco>`, consulta capacidade e tamanho de setor por `ioctl` e interpreta as tabelas MBR, EBR e GPT com o `parser.c`, sem consultar as partições já interpretadas pelo sistema. O parser valida os CRCs do cabeçalho e da tabela GPT primários, mas não recupera dados do GPT de reserva. Discos híbridos são tratados como GPT. Cada partição mostra o dispositivo (`/dev/nvme0n1p3`), o tipo e os pontos de montagem, que podem ser expandidos como pastas.

- Duplo clique no disco ou na partição abre os setores em leitura e gravação.
- Duplo clique em um arquivo de uma partição montada (ou **Arquivo → Abrir**) abre o arquivo em leitura e gravação.
- Selecione um byte e clique em **Editar** para gravar. A gravação é relida para conferência.

### Editar tudo como root

**Editar tudo como root** chama o `pkexec` (ou o `sudo`, pedindo a senha num modal, se o `pkexec` não existir) uma vez por sessão e inicia um auxiliar root: o próprio aplicativo com `--elevated-helper`. Após a autenticação e a detecção, se nenhum documento estiver aberto, o setor 0 do primeiro disco por ordem de nome é aberto automaticamente. A interface continua rodando como o seu usuário. Quando um arquivo, pasta, partição ou disco é negado, o auxiliar o abre como root e devolve o descritor por um socket Unix (`SCM_RIGHTS`) em `$XDG_RUNTIME_DIR`. A partir daí tudo abre para gravação, inclusive `/etc`, `/root` e os `/dev/*`. Se você recusar no início, o mesmo modal aparece ao abrir algo protegido, e também fica em **Ferramentas → Editar tudo como root…**. O auxiliar encerra junto com o aplicativo.

Gravar setores brutos de uma partição montada (inclusive a raiz) pode corromper o sistema de arquivos; em btrfs a alteração quebra as somas de verificação. Prefira editar pelo arquivo quando a partição estiver montada, ou ensaie num disco de teste:

```bash
truncate -s 64M /tmp/disco.img && sudo losetup -fP --show /tmp/disco.img
```

### Do offset no arquivo ao setor no disco

Com um arquivo aberto, o inspetor mostra em **Localização no disco** onde o byte selecionado está: disco, offset absoluto, LBA, partição e extent. **Ir para o setor no disco** abre o disco já nesse byte. O motor nativo obtém os extents com `FIEMAP` (`de_file_extents`) e soma o início da partição lido em `/sys/class/block`. Em ext4, vfat e xfs o endereço do `FIEMAP` já é o offset na partição. No btrfs ele é um endereço lógico: `de_btrfs_map` lê a árvore de chunks (`BTRFS_IOC_TREE_SEARCH`, exige root e passa pelo auxiliar) e converte em offset no dispositivo, para os perfis single, DUP e RAID1. O inspetor avisa quando o extent está comprimido (padrão do Fedora com `compress=zstd`), é inline nos metadados, pré-alocado ou num buraco de arquivo esparso. No btrfs, cada gravação pelo arquivo move o bloco por copy-on-write, então a localização é recalculada depois de cada edição.

### Navegar pelos setores

Dê duplo clique no disco no mapa para abrir o **setor 0**. A barra de navegação mostra o setor selecionado, o último setor disponível e o tamanho do setor. Use **Setor anterior** e **Próximo setor** para avançar ou voltar um setor de cada vez, ou informe um número no campo LBA e clique em **Ir**. Para alterar dados, selecione um byte na área hexadecimal e clique em **Editar**; a gravação é imediata. Para arquivos, a navegação usa blocos de 512 bytes, e o último pode ser menor.

O campo LBA aceita decimal ou hexadecimal com prefixo 0x. O campo Offset é sempre hexadecimal, como a coluna Offset (`000000B0`, `0xB2` ou `B2h`), e leva ao primeiro byte da linha que contém o endereço: `0xB2` seleciona `0xB0`. O tamanho lógico do setor é consultado no dispositivo, e os endereços são limitados à capacidade do disco. A seleção de uma partição abre seu primeiro setor e mantém os endereços absolutos do disco; para ir ao setor 0, abra o disco ou informe 0 no campo LBA.
