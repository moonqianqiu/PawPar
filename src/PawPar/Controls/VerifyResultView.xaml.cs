using System.Windows;
using System.Windows.Controls;
using PawPar.Models;

namespace PawPar.Controls;

public partial class VerifyResultView : UserControl
{
    public VerifyResultView()
    {
        InitializeComponent();
    }

    public void Clear()
    {
        Visibility = Visibility.Collapsed;
        FilesListView.ItemsSource = null;
        EmptyFilesText.Visibility = Visibility.Collapsed;
    }

    public void ShowReport(VerifyReport report)
    {
        OkCountText.Text = report.OkCount.ToString();
        DamagedCountText.Text = report.DamagedCount.ToString();
        MissingCountText.Text = report.MissingCount.ToString();

        BlocksAvailableText.Text = report.TotalDataBlocks > 0
            ? $"{report.AvailableDataBlocks} / {report.TotalDataBlocks}"
            : "—";

        if (report.TotalDataBlocks > 0)
        {
            var percent = report.AvailableRatio * 100;
            BlocksProgress.Value = percent;
            BlockSummaryText.Text = $"可用数据块 {report.AvailableDataBlocks} / {report.TotalDataBlocks}（{percent:0.#}%）";
        }
        else
        {
            BlocksProgress.Value = 0;
            BlockSummaryText.Text = "未解析到数据块统计";
        }

        var parts = new List<string>();
        if (report.RecoveryBlocksAvailable > 0)
        {
            parts.Add($"可用恢复块 {report.RecoveryBlocksAvailable}");
        }

        if (report.RecoveryBlocksUsed > 0)
        {
            parts.Add($"本次使用 {report.RecoveryBlocksUsed}");
        }

        RecoverySummaryText.Text = string.Join(" · ", parts);

        FilesListView.ItemsSource = report.Files;
        EmptyFilesText.Visibility = report.Files.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Visibility = Visibility.Visible;
    }
}