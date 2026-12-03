# Roteiro da apresentação do File Crispr

**Apresentação em 3 de dezembro de 2026, às 18h30, horário de Brasília.**

## Antes de desligar o computador

Se houver uma VM aberta, desligue o **Windows dentro do QEMU** pelo menu Iniciar e aguarde a janela do QEMU fechar. Depois feche o File Crispr e desligue o Windows principal normalmente. A imagem base está em `D:\FileCrispr\win10-base.qcow2`.

Se o Controle Inteligente de Aplicativos estiver desativado por causa do ensaio, volte à **Segurança do Windows → Controle de aplicativos e do navegador → Configurações do controle inteligente de aplicativos** e selecione **Ativado**.

## Ao religar o computador

### Preparar a listagem de arquivos uma vez

A árvore de **discos e partições** funciona assim que a VM abre. Para que a árvore também expanda **C:** e mostre as pastas no File Crispr, instale o novo auxiliar na imagem base uma vez:

1. Com o File Crispr e o QEMU fechados, rode no **PowerShell do host**:

   ```powershell
   Set-Location 'C:\Users\eduar\Documents\disk-editor'
   powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\tools\Prepare-FileCrisprVm.ps1 -Resume -Accelerator tcg
   ```

2. Dentro da VM, aguarde a área de trabalho e cancele a janela do Sysprep caso apareça. Abra **Este Computador**, localize a unidade virtual de cerca de **500 MB** e execute **InstalarNavegacao.cmd**. Ele registra o auxiliar para iniciar quando essa conta entrar no Windows convidado.
3. Desligue normalmente o **Windows dentro da VM** e aguarde o QEMU fechar. Essa etapa salva o auxiliar na base que as próximas sessões vão usar.

### Abrir o editor

Reserve **10 a 15 minutos de antecedência** para abrir o programa e ter margem para o boot da VM em TCG. No **PowerShell do Windows principal**, rode:

```powershell
Set-Location 'C:\Users\eduar\Documents\disk-editor'
& '.\.build-check\FileCrispr\DiskEditor.App.exe'
```

O File Crispr inicia a VM automaticamente com TCG e seleciona o disco virtual. A abertura da interface pode ser bloqueada novamente se o Controle Inteligente de Aplicativos estiver ativo. Nesse caso, use a configuração da Segurança do Windows para o desligamento temporário autorizado, desde que seja possível reativá-lo neste computador. Se o Windows pedir reinstalação ou redefinição para voltar a ativar, use a alternativa pelo terminal descrita abaixo. [Microsoft — Controle Inteligente de Aplicativos](https://support.microsoft.com/pt-br/windows/security/threat-malware-protection/smart-app-control-frequently-asked-questions)

## Sequência da demonstração pela interface

1. Mostre o **Mapa do disco** no File Crispr. A aplicação exibe o disco da VM e as partições à esquerda. Depois que o convidado entrar no Windows e o auxiliar responder, expanda **C: → Demo**. Abra `prova.bin` com duplo clique para mostrar a leitura pelo nome. Cada nova sessão usa um overlay baseado na instalação pronta.
2. Na **VM**, aguarde a área de trabalho. Se aparecer a **Ferramenta de Preparação do Sistema (Sysprep)**, clique em **Cancelar**. Abra o **Prompt de Comando como administrador**, ainda dentro da VM, e execute:

   ```cmd
   C:\Demo\FileCrisprGuest.exe C:\Demo\prova.bin
   ```

   Mostre o intervalo de `C:`, o **LBA**, o **byte no setor** e o tempo de atividade (`UptimeMs`). Na imagem preparada, o resultado esperado é **LBA 2048768**, **byte 0** e **`Byte=41` (A)**. Use o LBA que o auxiliar mostrar na sessão atual.
3. Volte ao **File Crispr**. Dê duplo clique no **disco virtual** para voltar aos setores do disco. Digite o número no campo **LBA** e clique no **Ir** ao lado dele. Confira que o primeiro byte selecionado é `41` e que a coluna ASCII começa com `A File Crispr`.
4. Clique em **Editar**, escreva **`42`** no campo hexadecimal e clique em **Gravar**. Mostre o byte atualizado na interface. O app releu o setor inteiro, alterou um byte, gravou os 512 bytes, executou flush e verificou a escrita com uma nova leitura.
5. Na mesma janela da **VM**, volte ao Prompt e pressione **↑** e **Enter** para reler o arquivo pelo nome. Mostre **`Byte=42` (B)**, o **mesmo LBA dentro de `C:`** e o **`UptimeMs` maior**. Mantenha o convidado ligado do primeiro passo da leitura até a verificação final.

Uma fala curta para acompanhar a edição:

> O File Crispr usa QMP para controlar o QEMU e NBD para ler e escrever os setores do disco ativo. O auxiliar usa o nome do arquivo para encontrar o LBA em C:. Depois da escrita, o Windows relê o mesmo arquivo sem cache e confirma que A virou B.

Se o auxiliar já mostrar `42` no início, encerre o Windows convidado normalmente, espere a janela do QEMU fechar e volte a **VM → Iniciar ou abrir VM (TCG)** para criar outro overlay.

## Alternativa se a interface não abrir

No **PowerShell do Windows principal**, a partir da pasta do projeto, execute:

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\tools\Test-FileCrisprVm.ps1 -Accelerator tcg
```

1. Aguarde a nova VM e execute o mesmo comando do auxiliar dentro dela. Confira `Byte=41` e copie o LBA.
2. Digite o LBA no PowerShell do **host** quando o script pedir. O script grava `42`, relê o setor e imprime o mesmo PID do QEMU com estado `running` antes e depois.
3. Repita a leitura pelo nome dentro do convidado e mostre `Byte=42`. Apresente esse caminho como a **prova pelo terminal**.

Se precisar mostrar a evidência já salva, abra a [captura do antes e depois](../../.build-check/filecrispr-depois.png) e o [registro da execução no host](../../.build-check/filecrispr-prova.txt). Use o [guia de arquitetura e perguntas do professor](ARQUITETURA.md) para revisar a explicação do projeto.

## Ao terminar

Desligue o Windows convidado pelo menu Iniciar. Se tiver desligado temporariamente o Controle Inteligente de Aplicativos, retorne à Segurança do Windows e selecione **Ativado**.
