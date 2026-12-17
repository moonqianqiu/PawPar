using PawPar.Services;

namespace PawPar.Tests;

public class CreatePlanResolverTests
{
    [Fact]
    public void CountSourceBlocks_RoundsUpNonEmptyFiles()
    {
        long[] sizes = [0, 1, 4096, 4097];

        Assert.Equal(4, CreatePlanResolver.CountSourceBlocks(sizes, 4096));
        Assert.Equal(0, CreatePlanResolver.CountSourceBlocks(sizes, 0));
        Assert.Equal(0, CreatePlanResolver.CountSourceBlocks([], 4096));
    }

    [Fact]
    public void ResolveAutoBlockSize_EmptyInputReturnsMinimum()
    {
        Assert.Equal(4, CreatePlanResolver.ResolveAutoBlockSize([], 0, 0));
    }

    [Fact]
    public void ResolveAutoBlockSize_SingleLargeFile_MatchesExpectedPlan()
    {
        const long size = 100L * 1024 * 1024;

        var blockSize = CreatePlanResolver.ResolveAutoBlockSize([size], size, size);

        // sqrt(total)/10 = 1024 target blocks -> 100 MiB / 1024 blocks = 100 KiB blocks.
        Assert.Equal(102400, blockSize);
        Assert.Equal(0, blockSize % 4);
        Assert.Equal(1024, CreatePlanResolver.CountSourceBlocks([size], blockSize));
    }

    [Fact]
    public void ResolveAutoBlockSize_RespectsPar2LimitsForMixedInput()
    {
        var sizes = new List<long> { 8L * 1024 * 1024 * 1024 };
        for (var i = 0; i < 2000; i++)
        {
            sizes.Add(1024 + i);
        }

        var total = sizes.Sum();
        var max = sizes.Max();
        var blockSize = CreatePlanResolver.ResolveAutoBlockSize(sizes, total, max);

        Assert.True(blockSize >= 4);
        Assert.Equal(0, blockSize % 4);
        Assert.True(blockSize <= max + 3);
        Assert.InRange(CreatePlanResolver.CountSourceBlocks(sizes, blockSize), 1, CreatePlanResolver.MaxSourceBlocks);
    }

    [Fact]
    public void ResolveAutoRecoveryFileCount_NeedsAtLeastEightBlocksPerVolume()
    {
        Assert.Equal(1, CreatePlanResolver.ResolveAutoRecoveryFileCount(1L << 30, 1024, 7, 1 << 20, 1));
        Assert.Equal(1, CreatePlanResolver.ResolveAutoRecoveryFileCount(1L << 30, 1024, 15, 1 << 20, 1));
        Assert.InRange(CreatePlanResolver.ResolveAutoRecoveryFileCount(1L << 30, 1024, 16, 1 << 20, 1), 1, 2);
    }

    [Fact]
    public void ResolveAutoRecoveryFileCount_SplitsWhenOverheadIsSmall()
    {
        var count = CreatePlanResolver.ResolveAutoRecoveryFileCount(1L << 30, 1024, 100, 1 << 20, 1);

        Assert.Equal(4, count);
    }

    [Fact]
    public void ResolveAutoRecoveryFileCount_WithinEfficiencyBudget()
    {
        long totalSource = 512L * 1024 * 1024;
        long sourceBlocks = 512;
        int recoveryBlocks = 64;
        long blockSize = 1L << 20;

        var count = CreatePlanResolver.ResolveAutoRecoveryFileCount(
            totalSource, sourceBlocks, recoveryBlocks, blockSize, fileCount: 400);

        Assert.InRange(count, 1, CreatePlanResolver.MaxAutoRecoveryFiles);
        if (count >= 2)
        {
            var baseline = CreatePlanResolver.EstimateEfficiency(totalSource, sourceBlocks, recoveryBlocks, blockSize, 400, 1);
            var actual = CreatePlanResolver.EstimateEfficiency(totalSource, sourceBlocks, recoveryBlocks, blockSize, 400, count);
            Assert.True(actual >= baseline - CreatePlanResolver.MaxAutoVolumeEfficiencyLoss - 1e-9);
        }
    }

    [Fact]
    public void EstimateEfficiency_HandlesInvalidInputsAndReturnsPercent()
    {
        Assert.Equal(0, CreatePlanResolver.EstimateEfficiency(0, 10, 10, 4096, 1, 1));
        Assert.Equal(0, CreatePlanResolver.EstimateEfficiency(1000, 0, 10, 4096, 1, 1));
        Assert.Equal(0, CreatePlanResolver.EstimateEfficiency(1000, 10, 0, 4096, 1, 1));
        Assert.Equal(0, CreatePlanResolver.EstimateEfficiency(1000, 10, 10, 0, 1, 1));

        var efficiency = CreatePlanResolver.EstimateEfficiency(100L * 1024 * 1024, 1024, 100, 102400, 3, 2);
        Assert.InRange(efficiency, 0.01, 100);
    }
}