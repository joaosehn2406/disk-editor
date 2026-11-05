# Disk Editor — Interface

## Identidade visual

- Fundo azul petróleo e painéis com bordas finas.
- Ciano para seleção, âmbar para alterações pendentes e vermelho para erro.
- Grade HEX com 16 bytes por linha, separação após o oitavo byte e coluna ASCII.
- Estado inicial vazio, sem dados ou estruturas de disco presumidas.

## Componentes

- `MainWindow`: composição responsiva das regiões.
- `Views/Components`: cabeçalho, mapa, inspetor e barra de estado.
- `Controls/HexViewport`: apresentação de uma página de bytes e navegação visual.
- `ViewModels/MainViewModel`: estado de apresentação inicial da janela.
- `Styles`: cores, tipografia e controles compartilhados.

O componente HEX recebe bytes visíveis e offsets como entradas. A abertura, interpretação, edição e gravação de arquivos pertencem a uma etapa posterior.
