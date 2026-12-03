# Disk Editor — File Crispr

O **File Crispr** é um editor hexadecimal para inspecionar arquivos e discos e alterar o disco virtual de uma VM em execução. A interface busca a aparência de um utilitário clássico do Windows XP, com barras, painéis e controles inspirados nos programas daquela época.

## Objetivo

O projeto pretende oferecer uma forma visual de examinar o conteúdo de um arquivo byte a byte. A pessoa usuária deverá poder navegar por offsets e setores, consultar os valores em hexadecimal e ASCII, interpretar os dados selecionados e editar bytes com controle sobre as alterações.

## Escopo atual

O aplicativo abre arquivos em somente leitura, exibe hexadecimal e ASCII e navega por offset ou LBA. A área HEX permite editar um byte por vez no disco virtual de uma VM Windows 10 ou em setores de um disco físico em que o Windows autorize a gravação. O auxiliar executado no convidado mapeia um arquivo NTFS pelo nome e permite conferir a gravação.

## Funcionalidades planejadas

- Exibir o mapa de partições do disco virtual.
- Editar bytes em lote, acompanhar alterações pendentes e desfazer ou refazer operações.

## Tecnologia e direção

A aplicação usa **C#**, **.NET 10** e **Avalonia 12**. O foco inicial é uma aplicação desktop para Windows, com visual inspirado no Windows XP. A escolha do Avalonia permite avaliar suporte a outros sistemas desktop sem mudar a tecnologia da interface.

A organização do projeto separa a apresentação visual, o estado da interface e o acesso às fontes de dados.

## Abrir e executar

### Disco e arquivos da VM

Ao abrir, o File Crispr inicia a VM com TCG e carrega o disco de inicialização. O painel esquerdo mostra as partições. Dê duplo clique no disco ou em uma partição para navegar ao seu setor inicial. Para também expandir as pastas do convidado e abrir seus arquivos em somente leitura, faça a preparação única descrita no [roteiro de apresentação](src/DiskEditor.App/APRESENTACAO.md).

### Detecção de discos físicos (Windows x64)

A detecção começa após escolher **Ferramentas → Detectar discos físicos** e autorizar a consulta. A enumeração usa interfaces de dispositivos do Windows; a capacidade e o tamanho do setor são consultados no dispositivo e as tabelas MBR, EBR e GPT são interpretadas pela DLL, sem consultar tabelas de partições já interpretadas pelo sistema. Dê duplo clique no disco no mapa ou em uma partição para ir ao seu setor inicial. Os offsets e LBAs são absolutos em relação ao início do disco. Uma tabela ausente resulta em um disco sem partições; erros de acesso e tabelas inválidas são mostrados no painel. O parser valida os CRCs do cabeçalho e da tabela GPT primários, mas não recupera dados do GPT de reserva. Discos híbridos são tratados como GPT. Acesso a alguns dispositivos pode exigir executar o aplicativo como administrador; dispositivos desconectados ou protegidos podem falhar individualmente.

Quando a barra de status mostra **Físico · gravável**, o handle do disco permite solicitar escrita. Navegue ao LBA, selecione um byte, clique em **Editar** e confirme em **Gravar no disco físico**. O Windows pode recusar a gravação bruta em setores dentro de partições montadas, inclusive no `C:` do host. Para ensaiar a escrita física, use um dispositivo descartável com um setor de teste fora dos volumes montados. [Restrições de gravação do Windows](https://learn.microsoft.com/en-us/windows/win32/api/fileapi/nf-fileapi-writefile)

Use `--discos-fisicos` na linha de comando para abrir o editor sem iniciar a VM e escolher os discos locais pelo menu **Ferramentas**.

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

### Navegar pelos setores

Após autorizar a detecção, dê duplo clique em um disco ou partição no mapa. Use o campo LBA e o botão Ir para abrir um setor; os botões Setor anterior/seguinte navegam um setor por vez. Offset e LBA aceitam decimal ou hexadecimal com prefixo 0x. O tamanho lógico do setor é consultado no dispositivo, e os endereços são limitados à capacidade do disco. A seleção de uma partição mantém os endereços absolutos do disco. Arquivos comuns são abertos em somente leitura. Se o Windows negar o acesso ao disco físico, execute o aplicativo como administrador.

## Demonstrar a gravação no disco ativo da VM

O perfil de demonstração espera `D:\FileCrispr\qemu\qemu-system-x86_64.exe`, `qemu-img.exe` na mesma pasta e a base `D:\FileCrispr\win10-base.qcow2`. A VM usa BIOS, IDE com setores lógicos de 512 bytes, 2 vCPUs, 4 GiB de RAM e rede desligada. Cada sessão abre um overlay QCOW2 próprio. Confira o SHA-512 do instalador x64 listado pelo QEMU e salve a ISO do Windows 10 22H2 x64 em `D:\FileCrispr\Win10.iso`. [QEMU para Windows](https://www.qemu.org/download/), [Microsoft — Windows 10](https://www.microsoft.com/pt-br/software-download/windows10)

### Preparar uma vez

No host, execute o comando abaixo. Use `-Accelerator tcg` se WHPX não iniciar. Para voltar ao instalador com uma base já criada, use `-Resume -BootInstaller`. Depois de instalar, `-Resume` inicia essa base com a mídia temporária do auxiliar.

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File tools/Prepare-FileCrisprVm.ps1
```

Instale a edição licenciada do Windows 10 na VM. No convidado, localize `FileCrisprGuest.exe` na unidade USB temporária, copie-o para `C:\Demo` e execute os comandos a seguir em PowerShell administrativo. A segunda linha deve mostrar `Byte=41`, o intervalo de `C:` e o LBA do primeiro bloco do arquivo. Desligue o convidado normalmente pelo menu Iniciar para finalizar a base.

```powershell
C:\Demo\FileCrisprGuest.exe init
C:\Demo\FileCrisprGuest.exe C:\Demo\prova.bin
```

### Provar pelo terminal e repetir na interface

1. No host, execute o comando de prova abaixo. Ele inicia um overlay, espera o LBA informado pelo auxiliar e valida o conteúdo integral do setor antes de gravar. Em seguida, altera `41` para `42`, envia flush e compara os 512 bytes relidos. O script registra o PID e o estado da VM antes e depois. A opção `-Smoke` exercita o transporte em uma imagem vazia de 16 MiB e dispensa uma base Windows.

   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File tools/Test-FileCrisprVm.ps1
   ```

2. Com a VM ligada, rode de novo `C:\Demo\FileCrisprGuest.exe C:\Demo\prova.bin`. Confirme `Byte=42`, o mesmo LBA dentro do intervalo de `C:` e o tempo de atividade crescente. O auxiliar reabre o arquivo pelo nome com leitura alinhada sem cache.
3. Para repetir na interface, abra o File Crispr para iniciar a VM automaticamente com TCG. Anote o PID mostrado no host e obtenha o LBA e o byte inicial na nova VM. Use **Ir para setor**, selecione o primeiro byte, abra **Editar byte** e confirme `42`. Confira o novo byte na interface e no convidado. **Desligar VM** encerra a exportação e envia o comando de desligamento ao Windows.

O QEMU expõe QMP e NBD somente em `127.0.0.1`. A escrita ocorre no nó lógico ligado ao dispositivo de boot com `share-rw=on`. Limite os ensaios de gravação ao arquivo criado para o teste. O Windows continua podendo escrever no mesmo disco durante a sessão.
