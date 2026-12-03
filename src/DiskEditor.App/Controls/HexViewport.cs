using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using DiskEditor.App.Utils;

namespace DiskEditor.App.Controls;

/// <summary>Desenha a área hex (offset, bytes em hex e ASCII) e trata clique, rolagem e teclado. Não altera dados.</summary>
public sealed class HexViewport : Control
{
    private const double FirstRowTop = HexViewportConstants.HeaderHeight + 3;

    public static readonly StyledProperty<long> DocumentLengthProperty =
        AvaloniaProperty.Register<HexViewport, long>(nameof(DocumentLength));
    public static readonly StyledProperty<bool> HasDocumentProperty =
        AvaloniaProperty.Register<HexViewport, bool>(nameof(HasDocument));
    public static readonly StyledProperty<long> ViewportStartOffsetProperty =
        AvaloniaProperty.Register<HexViewport, long>(nameof(ViewportStartOffset), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<byte[]> VisibleBytesProperty =
        AvaloniaProperty.Register<HexViewport, byte[]>(nameof(VisibleBytes), []);
    public static readonly StyledProperty<long> SelectedOffsetProperty =
        AvaloniaProperty.Register<HexViewport, long>(nameof(SelectedOffset), defaultBindingMode: BindingMode.TwoWay);
    public static readonly StyledProperty<IReadOnlySet<long>?> ModifiedOffsetsProperty =
        AvaloniaProperty.Register<HexViewport, IReadOnlySet<long>?>(nameof(ModifiedOffsets));
    public static readonly StyledProperty<IBrush> TextBrushProperty =
        AvaloniaProperty.Register<HexViewport, IBrush>(nameof(TextBrush), Brushes.Black);
    public static readonly StyledProperty<IBrush> MutedBrushProperty =
        AvaloniaProperty.Register<HexViewport, IBrush>(nameof(MutedBrush), Brushes.Gray);
    public static readonly StyledProperty<IBrush> AccentBrushProperty =
        AvaloniaProperty.Register<HexViewport, IBrush>(nameof(AccentBrush), Brushes.Navy);
    public static readonly StyledProperty<IBrush> SelectionBackgroundBrushProperty =
        AvaloniaProperty.Register<HexViewport, IBrush>(nameof(SelectionBackgroundBrush), Brushes.RoyalBlue);
    public static readonly StyledProperty<IBrush> SelectionTextBrushProperty =
        AvaloniaProperty.Register<HexViewport, IBrush>(nameof(SelectionTextBrush), Brushes.White);
    public static readonly StyledProperty<IBrush> HeaderBrushProperty =
        AvaloniaProperty.Register<HexViewport, IBrush>(nameof(HeaderBrush), Brushes.LightGray);
    public static readonly StyledProperty<IBrush> HeaderTextBrushProperty =
        AvaloniaProperty.Register<HexViewport, IBrush>(nameof(HeaderTextBrush), Brushes.Navy);
    public static readonly StyledProperty<IBrush> PendingBrushProperty =
        AvaloniaProperty.Register<HexViewport, IBrush>(nameof(PendingBrush), Brushes.Orange);
    public static readonly StyledProperty<IBrush> GridLineBrushProperty =
        AvaloniaProperty.Register<HexViewport, IBrush>(nameof(GridLineBrush), Brushes.Gray);

    public long DocumentLength
    {
        get => GetValue(DocumentLengthProperty);
        set => SetValue(DocumentLengthProperty, value);
    }

    public bool HasDocument
    {
        get => GetValue(HasDocumentProperty);
        set => SetValue(HasDocumentProperty, value);
    }

    public long ViewportStartOffset
    {
        get => GetValue(ViewportStartOffsetProperty);
        set => SetValue(ViewportStartOffsetProperty, value);
    }

    public byte[] VisibleBytes
    {
        get => GetValue(VisibleBytesProperty);
        set => SetValue(VisibleBytesProperty, value);
    }

    public long SelectedOffset
    {
        get => GetValue(SelectedOffsetProperty);
        set => SetValue(SelectedOffsetProperty, value);
    }

    public IReadOnlySet<long>? ModifiedOffsets
    {
        get => GetValue(ModifiedOffsetsProperty);
        set => SetValue(ModifiedOffsetsProperty, value);
    }

    public IBrush TextBrush
    {
        get => GetValue(TextBrushProperty);
        set => SetValue(TextBrushProperty, value);
    }

    public IBrush MutedBrush
    {
        get => GetValue(MutedBrushProperty);
        set => SetValue(MutedBrushProperty, value);
    }

    public IBrush AccentBrush
    {
        get => GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    public IBrush SelectionBackgroundBrush
    {
        get => GetValue(SelectionBackgroundBrushProperty);
        set => SetValue(SelectionBackgroundBrushProperty, value);
    }

    public IBrush SelectionTextBrush
    {
        get => GetValue(SelectionTextBrushProperty);
        set => SetValue(SelectionTextBrushProperty, value);
    }

    public IBrush HeaderBrush
    {
        get => GetValue(HeaderBrushProperty);
        set => SetValue(HeaderBrushProperty, value);
    }

    public IBrush HeaderTextBrush
    {
        get => GetValue(HeaderTextBrushProperty);
        set => SetValue(HeaderTextBrushProperty, value);
    }

    public IBrush PendingBrush
    {
        get => GetValue(PendingBrushProperty);
        set => SetValue(PendingBrushProperty, value);
    }

    public IBrush GridLineBrush
    {
        get => GetValue(GridLineBrushProperty);
        set => SetValue(GridLineBrushProperty, value);
    }

    private readonly FontFamily _fontFamily = new("avares://DiskEditor.App/Assets/Fonts#Liberation Mono");
    private double _characterWidth = 8;
    private int OffsetColumnWidth => DocumentLength > uint.MaxValue ? 18 : 10;

    /// <summary>Faz a área redesenhar quando bytes, seleção, posição ou cores mudam.</summary>
    static HexViewport()
    {
        AffectsRender<HexViewport>(
            DocumentLengthProperty,
            HasDocumentProperty,
            ViewportStartOffsetProperty,
            VisibleBytesProperty,
            SelectedOffsetProperty,
            ModifiedOffsetsProperty,
            TextBrushProperty,
            MutedBrushProperty,
            AccentBrushProperty,
            SelectionBackgroundBrushProperty,
            SelectionTextBrushProperty,
            HeaderBrushProperty,
            HeaderTextBrushProperty,
            PendingBrushProperty,
            GridLineBrushProperty);
    }

    /// <summary>Permite receber foco para usar o teclado.</summary>
    public HexViewport()
    {
        Focusable = true;
    }

    /// <summary>Desenha o cabeçalho, a coluna Offset, os bytes em hex e o ASCII, destacando a seleção e os bytes alterados.</summary>
    public override void Render(DrawingContext context)
    {
        base.Render(context);
        _characterWidth = CreateText("0", TextBrush).Width;
        double hexStartX = HexViewportConstants.LeftPadding + OffsetColumnWidth * _characterWidth;
        double asciiStartX = hexStartX + HexViewportConstants.AsciiStartInCharacters * _characterWidth;
        context.DrawRectangle(HeaderBrush, null, new Rect(0, 0, Bounds.Width, HexViewportConstants.HeaderHeight));
        context.DrawText(CreateText("Offset", HeaderTextBrush), new Point(HexViewportConstants.LeftPadding, HexViewportConstants.TopPadding));
        for (int columnIndex = 0; columnIndex < HexViewportConstants.BytesPerRow; columnIndex++)
        {
            context.DrawText(CreateText(columnIndex.ToString("X2"), HeaderTextBrush),
                new Point(hexStartX + HexColumnPosition(columnIndex), HexViewportConstants.TopPadding));
        }

        context.DrawText(CreateText("ASCII", HeaderTextBrush), new Point(asciiStartX, HexViewportConstants.TopPadding));
        context.DrawLine(new Pen(GridLineBrush, 1), new Point(0, HexViewportConstants.HeaderHeight - 0.5),
            new Point(Bounds.Width, HexViewportConstants.HeaderHeight - 0.5));
        double offsetDividerX = Math.Round(hexStartX - _characterWidth) + 0.5;
        double asciiDividerX = Math.Round(asciiStartX - _characterWidth) + 0.5;
        context.DrawLine(new Pen(GridLineBrush, 1), new Point(offsetDividerX, 0),
            new Point(offsetDividerX, Bounds.Height));
        context.DrawLine(new Pen(GridLineBrush, 1), new Point(asciiDividerX, 0),
            new Point(asciiDividerX, Bounds.Height));

        if (!HasDocument || DocumentLength == 0)
        {
            string message = HasDocument ? "Arquivo vazio" : "Abra um disco com duplo clique no mapa";
            context.DrawText(CreateText(message, MutedBrush), new Point(hexStartX + 4, FirstRowTop + 4));
            return;
        }

        for (int rowIndex = 0; rowIndex < VisibleRowCount(); rowIndex++)
        {
            long rowStartOffset = ViewportStartOffset + rowIndex * HexViewportConstants.BytesPerRow;
            if (rowStartOffset >= DocumentLength)
            {
                break;
            }

            double rowY = FirstRowTop + rowIndex * HexViewportConstants.RowHeight;
            context.DrawText(CreateText(rowStartOffset.ToString(DocumentLength > uint.MaxValue ? "X16" : "X8"), MutedBrush), new Point(HexViewportConstants.LeftPadding, rowY));
            for (int columnIndex = 0; columnIndex < HexViewportConstants.BytesPerRow; columnIndex++)
            {
                long byteOffset = rowStartOffset + columnIndex;
                long pageIndex = byteOffset - ViewportStartOffset;
                if (byteOffset >= DocumentLength || pageIndex < 0 || pageIndex >= VisibleBytes.Length)
                {
                    break;
                }

                byte value = VisibleBytes[(int)pageIndex];
                double hexX = hexStartX + HexColumnPosition(columnIndex);
                double asciiX = asciiStartX + columnIndex * _characterWidth;
                bool isSelected = byteOffset == SelectedOffset;
                bool isModified = ModifiedOffsets?.Contains(byteOffset) == true;
                if (isSelected)
                {
                    context.DrawRectangle(SelectionBackgroundBrush, null,
                        new Rect(hexX - 2, rowY - 1, 2 * _characterWidth + 4, HexViewportConstants.RowHeight - 1));
                    context.DrawRectangle(SelectionBackgroundBrush, null,
                        new Rect(asciiX - 2, rowY - 1, _characterWidth + 4, HexViewportConstants.RowHeight - 1));
                }
                IBrush valueBrush = isSelected ? SelectionTextBrush : isModified ? PendingBrush : TextBrush;
                context.DrawText(CreateText(value.ToString("X2"), valueBrush), new Point(hexX, rowY));
                context.DrawText(CreateText(ToPrintableCharacter(value).ToString(), valueBrush), new Point(asciiX, rowY));
                if (isModified)
                {
                    context.DrawLine(new Pen(PendingBrush, 1), new Point(hexX, rowY + 14),
                        new Point(hexX + 2 * _characterWidth, rowY + 14));
                }
            }
        }
        if (IsFocused)
        {
            context.DrawRectangle(null, new Pen(AccentBrush, 1), new Rect(0.5, 0.5, Bounds.Width - 1, Bounds.Height - 1));
        }
    }

    /// <summary>Clique: descobre qual byte foi clicado (no hex ou no ASCII) e seleciona.</summary>
    protected override void OnPointerPressed(PointerPressedEventArgs args)
    {
        base.OnPointerPressed(args);
        if (!HasDocument || DocumentLength == 0)
        {
            return;
        }

        Focus();
        Point pointer = args.GetPosition(this);
        int rowIndex = (int)Math.Floor((pointer.Y - FirstRowTop) / HexViewportConstants.RowHeight);
        if (rowIndex < 0 || rowIndex >= VisibleRowCount())
        {
            return;
        }

        double hexStartX = HexViewportConstants.LeftPadding + OffsetColumnWidth * _characterWidth;
        double asciiStartX = hexStartX + HexViewportConstants.AsciiStartInCharacters * _characterWidth;
        int columnIndex;
        if (pointer.X >= asciiStartX && pointer.X < asciiStartX + HexViewportConstants.BytesPerRow * _characterWidth)
        {
            columnIndex = (int)((pointer.X - asciiStartX) / _characterWidth);
        }
        else if (pointer.X >= hexStartX && pointer.X < asciiStartX)
        {
            double characterPosition = (pointer.X - hexStartX) / _characterWidth;
            if (characterPosition is >= 24 and < 26)
            {
                return;
            }

            columnIndex = characterPosition < 24 ? (int)(characterPosition / 3) :
                (int)((characterPosition - 2) / 3);
        }
        else
        {
            return;
        }

        if (columnIndex is < 0 or >= HexViewportConstants.BytesPerRow)
        {
            return;
        }

        SelectByte(ViewportStartOffset + rowIndex * HexViewportConstants.BytesPerRow + columnIndex);
        args.Handled = true;
    }

    /// <summary>Roda do mouse: rola a área hex 3 linhas por vez.</summary>
    protected override void OnPointerWheelChanged(PointerWheelEventArgs args)
    {
        base.OnPointerWheelChanged(args);
        if (!HasDocument || DocumentLength == 0)
        {
            return;
        }

        long finalRowIndex = (DocumentLength - 1) / HexViewportConstants.BytesPerRow;
        long maximumFirstRow = Math.Max(0, finalRowIndex - VisibleRowCount() + 1);
        long firstRow = ViewportStartOffset / HexViewportConstants.BytesPerRow;
        long nextRow = Math.Clamp(firstRow - Math.Sign(args.Delta.Y) * 3L, 0, maximumFirstRow);
        SetCurrentValue(ViewportStartOffsetProperty, nextRow * HexViewportConstants.BytesPerRow);
        args.Handled = true;
    }

    /// <summary>Setas, PageUp/PageDown e Home/End: movem a seleção.</summary>
    protected override void OnKeyDown(KeyEventArgs args)
    {
        base.OnKeyDown(args);
        if (!HasDocument || DocumentLength == 0)
        {
            return;
        }

        long currentOffset = SelectedOffset;
        long nextOffset = args.Key switch
        {
            Key.Left => currentOffset - 1,
            Key.Right => currentOffset + 1,
            Key.Up => currentOffset - HexViewportConstants.BytesPerRow,
            Key.Down => currentOffset + HexViewportConstants.BytesPerRow,
            Key.PageUp => currentOffset - VisibleRowCount() * HexViewportConstants.BytesPerRow,
            Key.PageDown => currentOffset + VisibleRowCount() * HexViewportConstants.BytesPerRow,
            Key.Home when args.KeyModifiers.HasFlag(KeyModifiers.Control) => 0,
            Key.End when args.KeyModifiers.HasFlag(KeyModifiers.Control) => DocumentLength - 1,
            Key.Home => currentOffset / HexViewportConstants.BytesPerRow * HexViewportConstants.BytesPerRow,
            Key.End => Math.Min(
                DocumentLength - 1,
                currentOffset / HexViewportConstants.BytesPerRow * HexViewportConstants.BytesPerRow
                    + HexViewportConstants.BytesPerRow
                    - 1),
            _ => currentOffset
        };
        if (nextOffset == currentOffset)
        {
            return;
        }

        SelectByte(nextOffset);
        args.Handled = true;
    }

    /// <summary>Seleciona um byte e rola a tela se ele estiver fora da área visível.</summary>
    private void SelectByte(long offset)
    {
        long selectedOffset = Math.Clamp(offset, 0, DocumentLength - 1);
        SetCurrentValue(SelectedOffsetProperty, selectedOffset);
        long firstVisibleRow = ViewportStartOffset / HexViewportConstants.BytesPerRow;
        long selectedRow = selectedOffset / HexViewportConstants.BytesPerRow;
        if (selectedRow < firstVisibleRow)
        {
            SetCurrentValue(ViewportStartOffsetProperty, selectedRow * HexViewportConstants.BytesPerRow);
        }
        else if (selectedRow >= firstVisibleRow + VisibleRowCount())
        {
            SetCurrentValue(ViewportStartOffsetProperty, (selectedRow - VisibleRowCount() + 1) * HexViewportConstants.BytesPerRow);
        }
    }

    /// <summary>Prepara um texto na fonte monoespaçada para desenhar.</summary>
    private FormattedText CreateText(string value, IBrush brush)
    {
        return new FormattedText(
            value,
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface(_fontFamily),
            HexViewportConstants.FontSize,
            brush);
    }

    /// <summary>Posição horizontal de um byte na área hex (com o espaço do meio).</summary>
    private double HexColumnPosition(int columnIndex)
    {
        return (columnIndex * 3 + (columnIndex >= 8 ? 2 : 0)) * _characterWidth;
    }

    /// <summary>Quantas linhas cabem na tela.</summary>
    private int VisibleRowCount()
    {
        return Math.Max(
            1,
            (int)Math.Floor((Bounds.Height - FirstRowTop - 2) / HexViewportConstants.RowHeight));
    }

    /// <summary>Byte como caractere ASCII, ou ponto se não for imprimível.</summary>
    private static char ToPrintableCharacter(byte value)
    {
        return value is >= 32 and <= 126 ? (char)value : '·';
    }
}
