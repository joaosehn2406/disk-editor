using System;
using System.Collections.Generic;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;

namespace DiskEditor.App.Controls;

/// <summary>Renders a page of bytes without owning or changing document data.</summary>
public sealed class HexViewport : Control
{
    private const int BytesPerRow = 16;
    private const double FontSize = 13;
    private const double RowHeight = 22;
    private const double LeftPadding = 14;
    private const double TopPadding = 12;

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
        AvaloniaProperty.Register<HexViewport, IBrush>(nameof(TextBrush), Brushes.White);
    public static readonly StyledProperty<IBrush> MutedBrushProperty =
        AvaloniaProperty.Register<HexViewport, IBrush>(nameof(MutedBrush), Brushes.Gray);
    public static readonly StyledProperty<IBrush> AccentBrushProperty =
        AvaloniaProperty.Register<HexViewport, IBrush>(nameof(AccentBrush), Brushes.Cyan);
    public static readonly StyledProperty<IBrush> SelectionBackgroundBrushProperty =
        AvaloniaProperty.Register<HexViewport, IBrush>(nameof(SelectionBackgroundBrush), Brushes.DarkSlateGray);
    public static readonly StyledProperty<IBrush> PendingBrushProperty =
        AvaloniaProperty.Register<HexViewport, IBrush>(nameof(PendingBrush), Brushes.Orange);
    public static readonly StyledProperty<IBrush> GridLineBrushProperty =
        AvaloniaProperty.Register<HexViewport, IBrush>(nameof(GridLineBrush), Brushes.Gray);

    public long DocumentLength { get => GetValue(DocumentLengthProperty); set => SetValue(DocumentLengthProperty, value); }
    public bool HasDocument { get => GetValue(HasDocumentProperty); set => SetValue(HasDocumentProperty, value); }
    public long ViewportStartOffset { get => GetValue(ViewportStartOffsetProperty); set => SetValue(ViewportStartOffsetProperty, value); }
    public byte[] VisibleBytes { get => GetValue(VisibleBytesProperty); set => SetValue(VisibleBytesProperty, value); }
    public long SelectedOffset { get => GetValue(SelectedOffsetProperty); set => SetValue(SelectedOffsetProperty, value); }
    public IReadOnlySet<long>? ModifiedOffsets { get => GetValue(ModifiedOffsetsProperty); set => SetValue(ModifiedOffsetsProperty, value); }
    public IBrush TextBrush { get => GetValue(TextBrushProperty); set => SetValue(TextBrushProperty, value); }
    public IBrush MutedBrush { get => GetValue(MutedBrushProperty); set => SetValue(MutedBrushProperty, value); }
    public IBrush AccentBrush { get => GetValue(AccentBrushProperty); set => SetValue(AccentBrushProperty, value); }
    public IBrush SelectionBackgroundBrush { get => GetValue(SelectionBackgroundBrushProperty); set => SetValue(SelectionBackgroundBrushProperty, value); }
    public IBrush PendingBrush { get => GetValue(PendingBrushProperty); set => SetValue(PendingBrushProperty, value); }
    public IBrush GridLineBrush { get => GetValue(GridLineBrushProperty); set => SetValue(GridLineBrushProperty, value); }

    private readonly FontFamily _fontFamily = new("avares://DiskEditor.App/Assets/Fonts#Liberation Mono");
    private double _characterWidth = 8;

    static HexViewport() => AffectsRender<HexViewport>(DocumentLengthProperty, HasDocumentProperty,
        ViewportStartOffsetProperty, VisibleBytesProperty, SelectedOffsetProperty, ModifiedOffsetsProperty,
        TextBrushProperty, MutedBrushProperty, AccentBrushProperty, SelectionBackgroundBrushProperty,
        PendingBrushProperty, GridLineBrushProperty);

    public HexViewport() => Focusable = true;

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        _characterWidth = CreateText("0", TextBrush).Width;
        double hexStartX = LeftPadding + 11 * _characterWidth;
        double asciiStartX = hexStartX + 50 * _characterWidth;
        context.DrawText(CreateText("OFFSET", AccentBrush), new Point(LeftPadding, TopPadding));
        for (int columnIndex = 0; columnIndex < BytesPerRow; columnIndex++)
            context.DrawText(CreateText(columnIndex.ToString("X2"), AccentBrush),
                new Point(hexStartX + HexColumnPosition(columnIndex), TopPadding));
        context.DrawText(CreateText("ASCII", AccentBrush), new Point(asciiStartX, TopPadding));
        context.DrawLine(new Pen(GridLineBrush, 1), new Point(LeftPadding, TopPadding + 24),
            new Point(Bounds.Width - LeftPadding, TopPadding + 24));

        if (!HasDocument || DocumentLength == 0)
        {
            string message = HasDocument ? "ARQUIVO VAZIO" : "NENHUM ARQUIVO ABERTO";
            context.DrawText(CreateText(message, MutedBrush), new Point(LeftPadding, TopPadding + 44));
            return;
        }

        for (int rowIndex = 0; rowIndex < VisibleRowCount(); rowIndex++)
        {
            long rowStartOffset = ViewportStartOffset + rowIndex * BytesPerRow;
            if (rowStartOffset >= DocumentLength) break;
            double rowY = TopPadding + 33 + rowIndex * RowHeight;
            context.DrawText(CreateText(rowStartOffset.ToString("X8"), MutedBrush), new Point(LeftPadding, rowY));
            for (int columnIndex = 0; columnIndex < BytesPerRow; columnIndex++)
            {
                long byteOffset = rowStartOffset + columnIndex;
                long pageIndex = byteOffset - ViewportStartOffset;
                if (byteOffset >= DocumentLength || pageIndex < 0 || pageIndex >= VisibleBytes.Length) break;
                byte value = VisibleBytes[(int)pageIndex];
                double hexX = hexStartX + HexColumnPosition(columnIndex);
                double asciiX = asciiStartX + columnIndex * _characterWidth;
                bool isSelected = byteOffset == SelectedOffset;
                bool isModified = ModifiedOffsets?.Contains(byteOffset) == true;
                if (isSelected)
                {
                    context.DrawRectangle(SelectionBackgroundBrush, null,
                        new Rect(hexX - 2, rowY - 2, 2 * _characterWidth + 4, RowHeight - 2));
                    context.DrawRectangle(SelectionBackgroundBrush, null,
                        new Rect(asciiX - 2, rowY - 2, _characterWidth + 4, RowHeight - 2));
                }
                IBrush valueBrush = isModified ? PendingBrush : TextBrush;
                context.DrawText(CreateText(value.ToString("X2"), valueBrush), new Point(hexX, rowY));
                context.DrawText(CreateText(ToPrintableCharacter(value).ToString(), valueBrush), new Point(asciiX, rowY));
                if (isModified)
                    context.DrawLine(new Pen(PendingBrush, 1), new Point(hexX, rowY + 16),
                        new Point(hexX + 2 * _characterWidth, rowY + 16));
            }
        }
        if (IsFocused)
            context.DrawRectangle(null, new Pen(AccentBrush, 1), new Rect(0.5, 0.5, Bounds.Width - 1, Bounds.Height - 1));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs args)
    {
        base.OnPointerPressed(args);
        if (!HasDocument || DocumentLength == 0) return;
        Focus();
        Point pointer = args.GetPosition(this);
        int rowIndex = (int)Math.Floor((pointer.Y - TopPadding - 33) / RowHeight);
        if (rowIndex < 0 || rowIndex >= VisibleRowCount()) return;
        double hexStartX = LeftPadding + 11 * _characterWidth;
        double asciiStartX = hexStartX + 50 * _characterWidth;
        int columnIndex;
        if (pointer.X >= asciiStartX && pointer.X < asciiStartX + BytesPerRow * _characterWidth)
            columnIndex = (int)((pointer.X - asciiStartX) / _characterWidth);
        else if (pointer.X >= hexStartX && pointer.X < asciiStartX)
        {
            double characterPosition = (pointer.X - hexStartX) / _characterWidth;
            columnIndex = characterPosition < 24 ? (int)(characterPosition / 3) :
                (int)((characterPosition - 2) / 3);
        }
        else return;
        if (columnIndex is < 0 or >= BytesPerRow) return;
        SelectByte(ViewportStartOffset + rowIndex * BytesPerRow + columnIndex);
        args.Handled = true;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs args)
    {
        base.OnPointerWheelChanged(args);
        if (!HasDocument || DocumentLength == 0) return;
        long finalRowIndex = (DocumentLength - 1) / BytesPerRow;
        long maximumFirstRow = Math.Max(0, finalRowIndex - VisibleRowCount() + 1);
        long firstRow = ViewportStartOffset / BytesPerRow;
        long nextRow = Math.Clamp(firstRow - Math.Sign(args.Delta.Y) * 3L, 0, maximumFirstRow);
        SetCurrentValue(ViewportStartOffsetProperty, nextRow * BytesPerRow);
        args.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs args)
    {
        base.OnKeyDown(args);
        if (!HasDocument || DocumentLength == 0) return;
        long currentOffset = SelectedOffset;
        long nextOffset = args.Key switch
        {
            Key.Left => currentOffset - 1,
            Key.Right => currentOffset + 1,
            Key.Up => currentOffset - BytesPerRow,
            Key.Down => currentOffset + BytesPerRow,
            Key.PageUp => currentOffset - VisibleRowCount() * BytesPerRow,
            Key.PageDown => currentOffset + VisibleRowCount() * BytesPerRow,
            Key.Home when args.KeyModifiers.HasFlag(KeyModifiers.Control) => 0,
            Key.End when args.KeyModifiers.HasFlag(KeyModifiers.Control) => DocumentLength - 1,
            Key.Home => currentOffset / BytesPerRow * BytesPerRow,
            Key.End => Math.Min(DocumentLength - 1, currentOffset / BytesPerRow * BytesPerRow + BytesPerRow - 1),
            _ => currentOffset
        };
        if (nextOffset == currentOffset) return;
        SelectByte(nextOffset);
        args.Handled = true;
    }

    private void SelectByte(long offset)
    {
        long selectedOffset = Math.Clamp(offset, 0, DocumentLength - 1);
        SetCurrentValue(SelectedOffsetProperty, selectedOffset);
        long firstVisibleRow = ViewportStartOffset / BytesPerRow;
        long selectedRow = selectedOffset / BytesPerRow;
        if (selectedRow < firstVisibleRow)
            SetCurrentValue(ViewportStartOffsetProperty, selectedRow * BytesPerRow);
        else if (selectedRow >= firstVisibleRow + VisibleRowCount())
            SetCurrentValue(ViewportStartOffsetProperty, (selectedRow - VisibleRowCount() + 1) * BytesPerRow);
    }

    private FormattedText CreateText(string value, IBrush brush) =>
        new(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(_fontFamily), FontSize, brush);
    private double HexColumnPosition(int columnIndex) =>
        (columnIndex * 3 + (columnIndex >= 8 ? 2 : 0)) * _characterWidth;
    private int VisibleRowCount() => Math.Max(1, (int)Math.Floor((Bounds.Height - TopPadding - 33) / RowHeight));
    private static char ToPrintableCharacter(byte value) => value is >= 32 and <= 126 ? (char)value : '·';
}
