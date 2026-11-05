# Disk Editor

Interface do Console de Setores em Avalonia 12 e .NET 10, organizada como um utilitário desktop clássico da era Windows XP.

## Abrir no Rider

Selecione `DiskEditor.sln` na raiz do projeto. O aplicativo está em `src/DiskEditor.App`.

## Executar

```bash
dotnet run --project src/DiskEditor.App
```

Esta etapa contém somente a interface visual. A janela inicia sem arquivo aberto; os comandos de arquivo e edição ficam desabilitados até a integração com o motor de dados. O controle HEX recebe tamanho, posição inicial e bytes visíveis por propriedades, sem criar conteúdo por conta própria.

Consulte [DESIGN.md](DESIGN.md) para a organização dos componentes. A fonte Liberation Mono está em `src/DiskEditor.App/Assets/Fonts`, com sua licença OFL.
