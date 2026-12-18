using PawPar.Services;

namespace PawPar.Tests;

public class CreatePlanResolverTests
{
    private static readonly long[] SmallSizes = [18 * 1024, 96 * 1024, 125 * 1024, 172 * 1024, 45 * 1024, 9 * 1024];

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
        Assert.Equal(4, CreatePlanResolver.ResolveAutoBlockSize([], 0, 0, 10, null, VolumeSizingMode.Uniform, 0));
    }

    [Fact]
    public void ResolveBaselineAutoBlockSize_SingleLargeFile_MatchesExpectedPlan()
    {
        const long size = 100L * 1024 * 1024;

        var blockSize = CreatePlanResolver.ResolveBaselineAutoBlockSize([size], size, size);

        // sqrt(total)/10 = 1024 target blocks -> 100 MiB / 1024 blocks = 100 KiB blocks.
        Assert.Equal(102400, blockSize);
        Assert.Equal(0, blockSize % 4);
        Assert.Equal(1024, CreatePlanResolver.CountSourceBlocks([size], blockSize));
    }

    [Fact]
    public void ResolveAutoBlockSize_SmallMultiFileSet_PicksEfficientUniformPlan()
    {
        var total = SmallSizes.Sum();
        var max = SmallSizes.Max();

        var baseline = CreatePlanResolver.ResolveBaselineAutoBlockSize(SmallSizes, total, max);
        var blockSize = CreatePlanResolver.ResolveAutoBlockSize(
            SmallSizes, total, max, 10, null, VolumeSizingMode.Uniform, 0);

        Assert.Equal(16384, blockSize);
        Assert.True(blockSize > baseline);
        var sourceBlocks = (int)CreatePlanResolver.CountSourceBlocks(SmallSizes, blockSize);
        var recoveryBlocks = CreatePlanResolver.ComputeRedundancyRecoveryBlocks(sourceBlocks, 10);
        var recoveryFiles = CreatePlanResolver.ResolveAutoRecoveryFileCount(
            total, sourceBlocks, recoveryBlocks, blockSize, SmallSizes.Length);
        Assert.Equal(1, recoveryFiles);
        var efficiency = CreatePlanResolver.EstimateEfficiencyWithVolumes(
            total, sourceBlocks, recoveryBlocks, blockSize, SmallSizes.Length,
            CreatePlanResolver.GetUniformVolumeBlocks(recoveryBlocks, recoveryFiles));
        Assert.True(efficiency >= 82.0, $"efficiency={efficiency:0.0}%");
    }

    [Fact]
    public void ResolveAutoBlockSize_SmallSet_KeepsRecoveryOvershootBounded()
    {
        var total = SmallSizes.Sum();
        var max = SmallSizes.Max();

        var blockSize = CreatePlanResolver.ResolveAutoBlockSize(
            SmallSizes, total, max, 10, null, VolumeSizingMode.Variable, 0);
        var sourceBlocks = (int)CreatePlanResolver.CountSourceBlocks(SmallSizes, blockSize);
        var recoveryBlocks = CreatePlanResolver.ComputeRedundancyRecoveryBlocks(sourceBlocks, 10);
        var targetBytes = total * 0.10;

        Assert.True(recoveryBlocks * blockSize <= targetBytes * CreatePlanResolver.MaxAutoRecoveryOvershoot + 1);
    }

    [Fact]
    public void ResolveAutoBlockSize_FixedRecoveryBlocks_UsesEfficientBlockSize()
    {
        var total = SmallSizes.Sum();
        var max = SmallSizes.Max();

        var blockSize = CreatePlanResolver.ResolveAutoBlockSize(
            SmallSizes, total, max, null, 10, VolumeSizingMode.Uniform, 0);

        Assert.Equal(16384, blockSize);
        Assert.Equal(0, blockSize % 4);
        var sourceBlocks = (int)CreatePlanResolver.CountSourceBlocks(SmallSizes, blockSize);
        Assert.Equal(31, sourceBlocks);
        var efficiency = CreatePlanResolver.EstimateEfficiencyWithVolumes(
            total, sourceBlocks, 10, blockSize, SmallSizes.Length,
            CreatePlanResolver.GetUniformVolumeBlocks(10, 1));
        Assert.True(efficiency >= 85.0, $"efficiency={efficiency:0.0}%");
    }

    [Fact]
    public void ResolveAutoBlockSize_ManualUniformFileCount_KeepsRequestedVolumeCount()
    {
        var total = SmallSizes.Sum();
        var max = SmallSizes.Max();

        var blockSize = CreatePlanResolver.ResolveAutoBlockSize(
            SmallSizes, total, max, 10, null, VolumeSizingMode.Uniform, 4);
        var sourceBlocks = (int)CreatePlanResolver.CountSourceBlocks(SmallSizes, blockSize);
        var recoveryBlocks = CreatePlanResolver.ComputeRedundancyRecoveryBlocks(sourceBlocks, 10);

        Assert.True(recoveryBlocks >= 4, $"recoveryBlocks={recoveryBlocks}");
    }

    [Fact]
    public void ResolveAutoBlockSize_LargeFile_ImprovesEfficiencyWithoutTinyBlocks()
    {
        const long size = 100L * 1024 * 1024;
        var baseline = CreatePlanResolver.ResolveBaselineAutoBlockSize([size], size, size);
        var blockSize = CreatePlanResolver.ResolveAutoBlockSize(
            [size], size, size, 10, null, VolumeSizingMode.Uniform, 0);

        Assert.Equal(0, blockSize % 4);
        Assert.True(blockSize >= baseline);
        var sourceBlocks = (int)CreatePlanResolver.CountSourceBlocks([size], blockSize);
        Assert.InRange(sourceBlocks, 100, 1024);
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
        var blockSize = CreatePlanResolver.ResolveAutoBlockSize(
            sizes, total, max, 10, null, VolumeSizingMode.Uniform, 0);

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

    [Theory]
    [InlineData(1, 10, 1)]
    [InlineData(2, 10, 1)]
    [InlineData(4, 10, 1)]
    [InlineData(5, 10, 1)]
    [InlineData(15, 10, 2)]
    [InlineData(25, 10, 3)]
    [InlineData(5, 50, 3)]
    [InlineData(1, 100, 1)]
    [InlineData(3, 33, 1)]
    [InlineData(7, 7, 1)]
    public void ComputeRedundancyRecoveryBlocks_MatchesPar2Rounding(int sourceBlocks, int redundancy, int expected)
    {
        Assert.Equal(expected, CreatePlanResolver.ComputeRedundancyRecoveryBlocks(sourceBlocks, redundancy));
    }

    [Fact]
    public void ComputeRedundancyRecoveryBlocks_ReturnsZeroWithoutSourceBlocks()
    {
        Assert.Equal(0, CreatePlanResolver.ComputeRedundancyRecoveryBlocks(0, 10));
        Assert.Equal(0, CreatePlanResolver.ComputeRedundancyRecoveryBlocks(10, 0));
    }

    [Fact]
    public void RecoveryBlockCount_AllowsPar2LimitOf32768Only()
    {
        Assert.Equal(32768, CreatePlanResolver.MaxRecoveryBlocks);
        Assert.True(CreatePlanResolver.IsValidRecoveryBlockCount(1));
        Assert.True(CreatePlanResolver.IsValidRecoveryBlockCount(32768));
        Assert.False(CreatePlanResolver.IsValidRecoveryBlockCount(32769));
        Assert.False(CreatePlanResolver.IsValidRecoveryBlockCount(0));
        Assert.False(CreatePlanResolver.IsValidRecoveryBlockCount(-1));
    }

    [Fact]
    public void GetVariableVolumeBlocks_MatchesPar2DefaultVariableScheme()
    {
        Assert.Equal([1], CreatePlanResolver.GetVariableVolumeBlocks(1));
        Assert.Equal([1, 1], CreatePlanResolver.GetVariableVolumeBlocks(2));
        Assert.Equal([1, 2], CreatePlanResolver.GetVariableVolumeBlocks(3));
        Assert.Equal([1, 2, 4, 8, 15], CreatePlanResolver.GetVariableVolumeBlocks(30));
        Assert.Equal([1, 2, 4, 8, 16, 9], CreatePlanResolver.GetVariableVolumeBlocks(40));
        Assert.Equal(40, CreatePlanResolver.GetVariableVolumeBlocks(40).Sum());
    }

    [Fact]
    public void GetUniformVolumeBlocks_SplitsEvenly()
    {
        Assert.Equal([14, 13, 13], CreatePlanResolver.GetUniformVolumeBlocks(40, 3));
        Assert.Equal([1, 1, 1, 1, 1], CreatePlanResolver.GetUniformVolumeBlocks(5, 10));
    }

    [Theory]
    [InlineData(5, 10, new[] { 1, 2, 2 })]
    [InlineData(15, 10, new[] { 1, 2, 4, 8 })]
    [InlineData(20, 10, new[] { 1, 2, 4, 3, 10 })]
    [InlineData(25, 10, new[] { 1, 2, 4, 8, 10 })]
    [InlineData(30, 10, new[] { 1, 2, 4, 3, 10, 10 })]
    [InlineData(40, 10, new[] { 1, 2, 4, 3, 10, 10, 10 })]
    public void GetLimitedVolumeBlocks_MatchesPar2LimitedScheme(int blocks, int largest, int[] expected)
    {
        Assert.Equal(expected, CreatePlanResolver.GetLimitedVolumeBlocks(blocks, largest));
        Assert.Equal(blocks, expected.Sum());
    }

    [Fact]
    public void GetLimitedVolumeBlocks_CapsVolumesAtLargestSourceFile()
    {
        var blocks = CreatePlanResolver.GetLimitedVolumeBlocks(40, 4);

        Assert.Equal(12, blocks.Length);
        Assert.Equal([1, 2, 1], blocks[..3]);
        Assert.All(blocks[3..], b => Assert.Equal(4, b));
        Assert.Equal(40, blocks.Sum());
        Assert.Equal(12, CreatePlanResolver.GetLimitedRecoveryFileCount(40, 4));
        Assert.Equal(6, CreatePlanResolver.GetLimitedRecoveryFileCount(30, 10));
    }

    [Fact]
    public void EstimateEfficiencyWithVolumes_UsesActualLimitedLayout()
    {
        const long totalSource = 400L * 4096;
        const long sourceBlocks = 400;
        const double recoveryBlocks = 40;
        const long blockSize = 4096;
        const int fileCount = 100;

        var even = CreatePlanResolver.EstimateEfficiency(totalSource, sourceBlocks, recoveryBlocks, blockSize, fileCount, 6);
        var limited = CreatePlanResolver.EstimateEfficiencyWithVolumes(
            totalSource, sourceBlocks, recoveryBlocks, blockSize, fileCount,
            CreatePlanResolver.GetLimitedVolumeBlocks(40, 4));

        Assert.InRange(even, 20, 23);
        Assert.InRange(limited, 13, 15.5);
        Assert.True(limited < even - 3);
    }
}