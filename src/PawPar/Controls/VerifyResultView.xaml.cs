using System.Windows;
using System.Windows.Controls;
using PawPar.Models;
using PawPar.Services;

namespace PawPar.Controls;

public partial class VerifyResultView : UserControl
{
    // FileListItemStyle keeps rows at 34 (MinHeight) + 2 (vertical margin); the list grows by
    // whole rows so the card never ends in a half-cut row.
    private const double FileRowHeight = 36;
    private const int MaxVisibleFileRows = 4;

    private VerifyReport? _report;

    public VerifyResultView()
    {
        InitializeComponent();
    }

    public void Clear()
    {
        _report = null;
        Visibility = Visibility.Collapsed;
        FilesListView.ItemsSource = null;
        FilesListView.MaxHeight = double.PositiveInfinity;
        EmptyFilesText.Visibility = Visibility.Collapsed;
    }

    public void RefreshLanguage()
    {
        if (_report is not null)
        {
            ShowReport(_report);
        }
    }

    public void ShowReport(VerifyReport report)
    {
        _report = report;
        OkCountText.Text = report.OkCount.ToString();
        DamagedCountText.Text = report.DamagedCount.ToString();
        MissingCountText.Text = report.MissingCount.ToString();

        BlocksAvailableText.Text = report.TotalDataBlocks > 0
            ? $"{report.AvailableDataBlocks} / {report.TotalDataBlocks}"
            : "—";
        RecoveryBlocksText.Text = report.TotalDataBlocks > 0 ||
            report.RecoveryBlocksAvailable > 0 ||
            report.RecoveryBlocksUsed > 0
            ? report.RecoveryBlocksAvailable.ToString()
            : "—";
        if (report.RecoveryBlocksUsed > 0)
        {
            RecoveryUsedText.Text = Loc.T("L.ResRecoveryUsed", report.RecoveryBlocksUsed);
            RecoveryUsedText.Visibility = Visibility.Visible;
        }
        else
        {
            RecoveryUsedText.Text = "";
            RecoveryUsedText.Visibility = Visibility.Collapsed;
        }

        if (report.TotalDataBlocks > 0)
        {
            var percent = report.AvailableRatio * 100;
            BlocksProgress.Value = percent;
            BlockSummaryText.Text = Loc.T("L.ResBlockSummary",
                report.AvailableDataBlocks, report.TotalDataBlocks, percent);
        }
        else
        {
            BlocksProgress.Value = 0;
            BlockSummaryText.Text = Loc.T("L.ResNoBlockStats");
        }

        FilesListView.ItemsSource = null;
        FilesListView.ItemsSource = report.Files;
        // Keep the card as short as its content, then scroll beyond a handful of rows so the
        // queue list above keeps its height. An empty report keeps room for the hint text.
        FilesListView.MaxHeight = report.Files.Count == 0
            ? FileRowHeight * 2
            : Math.Clamp(report.Files.Count, 1, MaxVisibleFileRows) * FileRowHeight;
        EmptyFilesText.Visibility = report.Files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Visibility = Visibility.Visible;
    }
}