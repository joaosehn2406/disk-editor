# Disk Editor — identidade visual

## Referência

A interface segue a linguagem visual Windows XP Luna dos utilitários desktop da época (aproximadamente 2002–2006), especialmente editores hexadecimais. A referência inclui moldura azul, barra de título brilhante, botões azuis de janela, botão vermelho de fechar, menus e barras de ferramentas bege, bordas em relevo e alta densidade de informação. A moldura é desenhada pelo Avalonia para preservar a mesma identidade em Linux e Windows, sem copiar marcas ou ícones proprietários.

## Composição

- Barra de título File Crispr com ícone próprio, arraste, duplo clique para maximizar/restaurar e botões funcionais de minimizar, maximizar/restaurar e fechar.
- Moldura azul com redimensionamento pelas oito bordas/cantos.
- Menu principal de uma linha, com grupos Arquivo, Editar, Exibir, Navegar, Ferramentas e Ajuda.
- Barra de ferramentas estreita, com ícones de 16 pixels, ações agrupadas e divisórias em relevo.
- Área de trabalho contígua: mapa de disco à esquerda, editor HEX dominante no centro e inspetor de dados à direita.
- Cabeçalhos claros nos três painéis, alinhados na mesma altura; no editor, o cabeçalho contém os nomes das colunas. Molduras de um pixel e sem cartões flutuantes.
- Barra de status horizontal, com campos pequenos separados por linhas finas.
- Em janelas estreitas, o inspetor é ocultado para preservar as 16 colunas HEX e a coluna ASCII.

## Paleta

Os recursos semânticos ficam em `Styles/Colors.axaml` e são aplicados pelas views e por `Styles/ClassicControls.axaml`.

| Uso | Cor |
| --- | --- |
| Superfície de controles | `#ECE9D8` |
| Área de trabalho | `#FFFFFF` |
| Superfície secundária | `#F1F0E8` |
| Texto | `#000000` |
| Texto secundário | `#4C4C4C` |
| Texto desabilitado | `#858585` |
| Borda | `#ACA899` |
| Sombra de relevo | `#716F64` |
| Realce de relevo | `#FFFFFF` |
| Seleção | `#316AC5` com texto branco |
| Texto de cabeçalho | `#0A246A` |
| Moldura | `#0755D6` |
| Barra de título | Gradiente vertical `#3C91F6` → `#074BBE` |
| Botão Fechar | Gradiente vermelho `#FFB08F` → `#C82D16` |
| Cabeçalhos dos painéis | Gradiente claro `#FAF9F4` → `#D6D2C0` |
| Byte alterado | `#B65C00` |

O azul saturado aparece apenas na moldura, na barra de título e nos botões da janela. O espaço de trabalho é branco; menu, toolbar, cabeçalhos internos e status usam tons de bege claro. Os controles de edição mantêm bordas retas, enquanto os três botões da janela têm o pequeno arredondamento da era XP.

## Tipografia e densidade

Os controles e rótulos usam Tahoma quando disponível, com Liberation Sans e Arial como alternativas. A fonte monoespaçada Liberation Mono incluída no projeto é exclusiva do editor e dos valores técnicos. Textos de interface têm aproximadamente 12 pixels. A grade usa 16 bytes por linha, fonte de 12 pixels e linhas de 18 pixels; offsets, HEX e ASCII compartilham a mesma geometria para desenho e hit-testing. A mensagem de estado vazio começa na área HEX, após a divisória do offset.

## Componentes

- `WindowChromeView`: título, ícone e controles de janela.
- `HeaderView`: menu e barra de ferramentas. Ações sem implementação permanecem desabilitadas.
- `MapView`: área preparada para a futura árvore de estruturas, sem nós inventados.
- `HexViewport`: renderização paginada, seleção, navegação por teclado, clique e roda do mouse.
- `InspectorView`: offset, LBA, valor e interpretação em uma tabela compacta.
- `StatusBarView`: estado, documento, posição, setor e modo.
- `MainWindow`: moldura, redimensionamento, composição dos painéis e adaptação à largura da janela.

## Restrições para futuras alterações

Manter proporções compactas, divisórias finas, botões retangulares e dados técnicos alinhados. Não substituir menu e toolbar por um cabeçalho de apresentação, nem converter os painéis em cartões de dashboard. A janela começa sem arquivo aberto; não preencher a grade ou o mapa com dados fictícios. Funcionalidades de leitura e escrita pertencem a outra etapa.
