using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;

namespace DiskEditor.App.ViewModels;

/// <summary>Presentation state for the editor shell. File data will be supplied by the application layer.</summary>
public sealed partial class MainViewModel : ViewModelBase
{
    public string DocumentName { get; } = "Nenhum arquivo aberto";
    public string MapDescription { get; } = "Nenhum arquivo aberto.";
    public string StatusText { get; } = "Nenhum arquivo aberto.";
    public string FileSummaryText { get; } = "Nenhum arquivo";
    public string SectorSummaryText { get; } = "Sem setores";
    public string ModeText { get; } = "SOMENTE LEITURA";
    public string SelectionOffsetText { get; } = "—";
    public string SelectionLbaText { get; } = "—";
    public string SelectedValueText { get; } = "—";
    public bool HasDocument { get; } = false;
    public bool IsEditMode { get; } = false;
    public long DocumentLength { get; } = 0;
    [ObservableProperty] public partial long SelectedOffset { get; set; }
    [ObservableProperty] public partial long ViewportStartOffset { get; set; }
    public int LogicalSectorSize { get; } = 512;
    public int PendingChangeCount { get; } = 0;
    public IReadOnlySet<long> ModifiedOffsets { get; } = new HashSet<long>();
    public byte[] VisibleBytes { get; } = [];
}
