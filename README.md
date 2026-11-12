# Disk Editor — File Crispr

O **File Crispr** é um editor hexadecimal para inspecionar e alterar arquivos e imagens de disco em baixo nível. A interface busca a aparência de um utilitário clássico do Windows XP, com barras, painéis e controles inspirados nos programas daquela época.

## Objetivo

O projeto pretende oferecer uma forma visual de examinar o conteúdo de um arquivo byte a byte. A pessoa usuária deverá poder navegar por offsets e setores, consultar os valores em hexadecimal e ASCII, interpretar os dados selecionados e editar bytes com controle sobre as alterações.

## Escopo atual

O projeto está na etapa de construção da interface desktop. A janela e seus painéis já apresentam a identidade visual retro e a área HEX desenha o cabeçalho, offsets, bytes, texto ASCII e seleção. A interface ainda não está conectada ao mecanismo de leitura e gravação de arquivos; por isso, os comandos que dependem de um documento permanecem desabilitados.

O desenho da área HEX recebe o estado da aplicação, como os bytes visíveis e o offset selecionado. A interface apresenta esse estado e comunica a seleção feita pela pessoa usuária. A leitura, a edição e a gravação dos dados pertencem à lógica do editor, que será integrada em etapas futuras.

## Funcionalidades planejadas

- Abrir um arquivo ou imagem de disco e navegar pelo conteúdo.
- Exibir bytes em hexadecimal e ASCII, organizados por offset.
- Navegar por offset e por LBA (endereço de bloco lógico).
- Inspecionar o valor selecionado e sua interpretação.
- Editar bytes, acompanhar alterações pendentes e desfazer ou refazer operações.
- Salvar as alterações com controle explícito sobre a gravação.

## Tecnologia e direção

A aplicação usa **C#**, **.NET 10** e **Avalonia 12**. O foco inicial é uma aplicação desktop para Windows, com visual inspirado no Windows XP. A escolha do Avalonia permite avaliar suporte a outros sistemas desktop sem mudar a tecnologia da interface.

A organização do projeto separa a apresentação visual, o estado da interface e a futura lógica de documentos. Essa separação permite desenvolver e ajustar a interface sem colocar a leitura e a edição de arquivos dentro do código responsável por desenhar a tela.

## Abrir e executar

### Detecção de discos (Windows x64)

A detecção é exclusivamente de leitura e começa somente após o consentimento na janela inicial. A enumeração usa interfaces de dispositivos do Windows; a capacidade e o tamanho do setor são consultados no dispositivo e as tabelas MBR, EBR e GPT são interpretadas pela DLL, sem consultar tabelas de partições já interpretadas pelo sistema. A área hexadecimal ainda não abre discos. Uma tabela ausente resulta em um disco sem partições; erros de acesso e tabelas inválidas são mostrados no painel. O parser valida os CRCs do cabeçalho e da tabela GPT primários, mas não recupera dados do GPT de reserva. Discos híbridos são tratados como GPT. Acesso a alguns dispositivos pode exigir executar o aplicativo como administrador; dispositivos desconectados ou protegidos podem falhar individualmente.

Instale o SDK do .NET 10, CMake e Visual Studio Build Tools com ferramentas C++ para Windows x64. Na raiz, compile a DLL antes de compilar a interface:

```powershell
cmake -S native -B native/build -A x64
cmake --build native/build --config Release
dotnet build DiskEditor.sln
dotnet run --project src/DiskEditor.App
```

O projeto copia `native/build/Release/diskengine.dll` para a saída quando ela existe. Recompile a DLL após alterar código nativo. Sem ela, a aplicação permanece aberta e apresenta erro se a detecção for autorizada.

Abra `DiskEditor.sln` no Rider. Para iniciar pelo terminal, execute na raiz do projeto:

```bash
dotnet run --project src/DiskEditor.App
```

Para compilar a solução:

```bash
dotnet build DiskEditor.sln
```

É necessário ter o SDK do .NET 10 instalado. O projeto restaura as dependências do Avalonia e do CommunityToolkit.Mvvm durante a compilação.
