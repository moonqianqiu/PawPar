namespace PawPar.Services;

public enum VolumeSizingMode
{
    Variable = 0,
    Uniform = 1,
    Limited = 2
}

/// <summary>
/// Pure planning helpers for automatic block size and recovery-volume selection.
/// </summary>
public static class CreatePlanResolver
{
    public const int MaxSourceBlocks = 32768;
    public const int MaxRecoveryBlocks = 32768;
    public const int MaxAutoRecoveryFiles = 4;
    public const int MinBlocksPerAutoVolume = 8;
    public const double MaxAutoVolumeEfficiencyLoss = 3.0;
    public const double MaxAutoRecoveryOvershoot = 1.15;
    public const double AutoBlockEfficiencySlack = 0.5;

    public static int ComputeRedundancyRecoveryBlocks(int sourceBlocks, int redundancy)
    {
        if (sourceBlocks <= 0 || redundancy <= 0)
        {
            return 0;
        }

        // par2cmdline uses round-half-up: (sourceBlocks * redundancy + 50) / 100, minimum 1.
        return (int)Math.Max(1, ((long)sourceBlocks * redundancy + 50) / 100);
    }

    public static bool IsValidRecoveryBlockCount(int blocks) =>
        blocks is >= 1 and <= MaxRecoveryBlocks;

    /// <summary>Recovery blocks per volume for par2's default variable scheme (no -n).</summary>
    public static int[] GetVariableVolumeBlocks(int recoveryBlocks)
    {
        var blocks = Math.Max(1, recoveryBlocks);
        var count = (int)Math.Floor(Math.Log2(blocks)) + 1;
        var result = new int[count];
        var remaining = blocks;
        for (var i = 0; i < count; i++)
        {
            var size = Math.Min(1 << i, remaining);
            result[i] = size;
            remaining -= size;
        }

        return result;
    }

    /// <summary>Recovery blocks per volume when par2 receives an explicit file count (-n / -u).</summary>
    public static int[] GetUniformVolumeBlocks(int recoveryBlocks, int recoveryFileCount)
    {
        var blocks = Math.Max(1, recoveryBlocks);
        var count = Math.Min(blocks, Math.Max(1, recoveryFileCount));
        var baseBlocks = blocks / count;
        var remainder = blocks % count;
        var result = new int[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = baseBlocks + (i < remainder ? 1 : 0);
        }

        return result;
    }

    /// <summary>
    /// Recovery blocks per volume for par2's limited scheme (-l): full volumes of the largest source
    /// file size are allocated from the top, and the remaining blocks use the exponential scheme below.
    /// </summary>
    public static int[] GetLimitedVolumeBlocks(int recoveryBlocks, int largestSourceBlocks)
    {
        var blocks = Math.Max(1, recoveryBlocks);
        var largest = Math.Max(1, largestSourceBlocks);

        var fullVolumes = 0;
        if (blocks / largest >= 2)
        {
            fullVolumes = blocks / largest - 1;
        }

        var remaining = blocks - fullVolumes * largest;
        var bottomCount = (int)Math.Floor(Math.Log2(remaining)) + 1;
        var result = new List<int>(bottomCount + fullVolumes);
        for (var i = 0; i < bottomCount; i++)
        {
            var size = Math.Min(1 << i, remaining);
            result.Add(size);
            remaining -= size;
        }

        for (var i = 0; i < fullVolumes; i++)
        {
            result.Add(largest);
        }

        return result.ToArray();
    }

    public static int GetLimitedRecoveryFileCount(int recoveryBlocks, int largestSourceBlocks) =>
        GetLimitedVolumeBlocks(recoveryBlocks, largestSourceBlocks).Length;

    public static long CountSourceBlocks(IReadOnlyList<long> fileSizes, long blockSize)
    {
        if (blockSize <= 0)
        {
            return 0;
        }

        long total = 0;
        foreach (var size in fileSizes)
        {
            if (size > 0)
            {
                total += (size - 1) / blockSize + 1;
            }
        }

        return total;
    }

    /// <summary>
    /// Picks a 4-byte aligned block size close to sqrt(total size) / 10 source blocks,
    /// matching MultiPar's default balance between packet overhead and block padding.
    /// </summary>
    public static long ResolveBaselineAutoBlockSize(
        IReadOnlyList<long> fileSizes,
        long totalSize,
        long maxFileSize)
    {
        if (totalSize <= 0)
        {
            return 4;
        }

        var nonEmptyCount = 0L;
        foreach (var size in fileSizes)
        {
            if (size > 0)
            {
                nonEmptyCount++;
            }
        }

        var target = (long)Math.Round(Math.Sqrt(totalSize) / 10.0, MidpointRounding.AwayFromZero);
        target = Math.Clamp(target, 2L, 3000L);
        target = Math.Max(target, nonEmptyCount);

        var blockSize = AlignUp4(CeilDiv(totalSize, target));
        var maxBlockSize = Math.Max(4L, AlignUp4(maxFileSize));
        blockSize = Math.Clamp(blockSize, 4L, maxBlockSize);

        if (CountSourceBlocks(fileSizes, blockSize) <= MaxSourceBlocks)
        {
            return blockSize;
        }

        // Keep source block count within the PAR2 limit by searching upward while
        // staying at or below one block per file (maxBlockSize yields nonEmptyCount blocks).
        if (CountSourceBlocks(fileSizes, maxBlockSize) > MaxSourceBlocks)
        {
            return maxBlockSize;
        }

        var low = blockSize / 4;
        var high = maxBlockSize / 4;
        while (low < high)
        {
            var mid = low + (high - low) / 2;
            if (CountSourceBlocks(fileSizes, mid * 4) > MaxSourceBlocks)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }

        return low * 4;
    }

    /// <summary>
    /// Picks an efficiency-aware 4-byte aligned block size. Candidates start at the
    /// sqrt-based baseline and grow toward the largest source file. Each candidate is
    /// scored with the actual volume layout and PAR2 packet overhead, preferring the
    /// smallest block within a small efficiency slack so large inputs stay close to
    /// the baseline while small inputs avoid tiny blocks whose overhead dominates.
    /// </summary>
    public static long ResolveAutoBlockSize(
        IReadOnlyList<long> fileSizes,
        long totalSize,
        long maxFileSize,
        int? redundancyPercent,
        int? fixedRecoveryBlocks,
        VolumeSizingMode sizingMode,
        int uniformRecoveryFiles)
    {
        if (totalSize <= 0)
        {
            return 4;
        }

        var baseline = ResolveBaselineAutoBlockSize(fileSizes, totalSize, maxFileSize);
        var hasPercent = redundancyPercent is > 0 and <= 100;
        var hasFixed = fixedRecoveryBlocks is > 0 and <= MaxRecoveryBlocks;
        if (!hasPercent && !hasFixed)
        {
            return baseline;
        }

        var maxBlockSize = Math.Max(4L, AlignUp4(maxFileSize));
        var fileCount = fileSizes.Count;
        var candidates = new List<AutoBlockCandidate>();
        foreach (var blockSize in EnumerateAutoBlockCandidates(baseline, maxBlockSize))
        {
            var sourceBlocksLong = CountSourceBlocks(fileSizes, blockSize);
            if (sourceBlocksLong <= 0 || sourceBlocksLong > MaxSourceBlocks)
            {
                continue;
            }

            var sourceBlocks = (int)sourceBlocksLong;
            var recoveryBlocks = hasPercent
                ? ComputeRedundancyRecoveryBlocks(sourceBlocks, redundancyPercent!.Value)
                : fixedRecoveryBlocks!.Value;
            if (!IsValidRecoveryBlockCount(recoveryBlocks))
            {
                continue;
            }

            var volumeBlocks = BuildVolumeBlocks(
                totalSize, sourceBlocks, recoveryBlocks, blockSize, maxFileSize, fileCount,
                sizingMode, uniformRecoveryFiles);
            var efficiency = EstimateEfficiencyWithVolumes(
                totalSize, sourceBlocks, recoveryBlocks, blockSize, fileCount, volumeBlocks);
            var recoveryBytes = (double)recoveryBlocks * blockSize;
            var targetRecoveryBytes = hasPercent
                ? totalSize * redundancyPercent!.Value / 100.0
                : recoveryBytes;
            var overshoot = targetRecoveryBytes > 0 ? recoveryBytes / targetRecoveryBytes : 1.0;
            candidates.Add(new AutoBlockCandidate(blockSize, efficiency, overshoot, recoveryBlocks));
        }

        if (candidates.Count == 0)
        {
            return baseline;
        }

        var allowed = candidates;
        if (sizingMode == VolumeSizingMode.Uniform && uniformRecoveryFiles > 0)
        {
            var enoughBlocks = candidates.Where(c => c.RecoveryBlocks >= uniformRecoveryFiles).ToList();
            if (enoughBlocks.Count > 0)
            {
                allowed = enoughBlocks;
            }
        }

        if (hasPercent)
        {
            var minOvershoot = allowed.Min(c => c.Overshoot);
            var overshootLimit = Math.Max(MaxAutoRecoveryOvershoot, minOvershoot + 1e-9);
            allowed = allowed.Where(c => c.Overshoot <= overshootLimit + 1e-9).ToList();
        }

        var bestEfficiency = allowed.Max(c => c.Efficiency);
        return allowed
            .Where(c => c.Efficiency >= bestEfficiency - AutoBlockEfficiencySlack)
            .OrderBy(c => c.BlockSize)
            .First()
            .BlockSize;
    }

    private readonly record struct AutoBlockCandidate(
        long BlockSize,
        double Efficiency,
        double Overshoot,
        int RecoveryBlocks);

    private static readonly long[] ManualBlockSizes = [4096, 16384, 65536, 262144, 1048576, 4194304, 16777216];

    private static IEnumerable<long> EnumerateAutoBlockCandidates(long baseline, long maxBlockSize)
    {
        var sizes = new SortedSet<long> { baseline, maxBlockSize };

        for (var value = baseline; value < maxBlockSize;)
        {
            var next = AlignUp4((long)Math.Round(value * 1.25, MidpointRounding.AwayFromZero));
            if (next <= value)
            {
                next = value + 4;
            }

            if (next > maxBlockSize)
            {
                break;
            }

            sizes.Add(next);
            value = next;
        }

        for (var value = baseline; value <= maxBlockSize;)
        {
            sizes.Add(value);
            if (value > maxBlockSize / 2)
            {
                break;
            }

            value *= 2;
        }

        foreach (var manual in ManualBlockSizes)
        {
            if (manual >= baseline && manual <= maxBlockSize)
            {
                sizes.Add(manual);
            }
        }

        return sizes;
    }

    private static int[] BuildVolumeBlocks(
        long totalSourceBytes,
        int sourceBlocks,
        int recoveryBlocks,
        long blockSize,
        long maxFileSize,
        int fileCount,
        VolumeSizingMode sizingMode,
        int uniformRecoveryFiles)
    {
        return sizingMode switch
        {
            VolumeSizingMode.Uniform => GetUniformVolumeBlocks(
                recoveryBlocks,
                uniformRecoveryFiles > 0
                    ? uniformRecoveryFiles
                    : ResolveAutoRecoveryFileCount(
                        totalSourceBytes, sourceBlocks, recoveryBlocks, blockSize, fileCount)),
            VolumeSizingMode.Limited => GetLimitedVolumeBlocks(
                recoveryBlocks,
                maxFileSize > 0
                    ? (int)Math.Min(int.MaxValue, (maxFileSize - 1) / blockSize + 1)
                    : 1),
            _ => GetVariableVolumeBlocks(recoveryBlocks)
        };
    }

    /// <summary>
    /// Splits recovery blocks into at most four volumes. A volume needs at least
    /// eight recovery blocks, and splitting may not lower estimated efficiency by
    /// more than three percentage points compared with a single volume.
    /// </summary>
    public static int ResolveAutoRecoveryFileCount(
        long totalSourceBytes,
        long sourceBlocks,
        int recoveryBlocks,
        long blockSize,
        int fileCount)
    {
        var blocks = Math.Max(1, recoveryBlocks);
        var maxByBlocks = Math.Min(
            MaxAutoRecoveryFiles,
            Math.Max(1, blocks / MinBlocksPerAutoVolume));

        if (maxByBlocks <= 1)
        {
            return 1;
        }

        var baseline = EstimateEfficiency(
            totalSourceBytes, sourceBlocks, blocks, blockSize, fileCount, 1);
        if (baseline <= 0)
        {
            return 1;
        }

        for (var volumeCount = maxByBlocks; volumeCount >= 2; volumeCount--)
        {
            var efficiency = EstimateEfficiency(
                totalSourceBytes, sourceBlocks, blocks, blockSize, fileCount, volumeCount);
            if (efficiency >= baseline - MaxAutoVolumeEfficiencyLoss)
            {
                return volumeCount;
            }
        }

        return 1;
    }

    public static double EstimateEfficiency(
        long totalSourceBytes,
        long sourceBlocks,
        double recoveryBlocks,
        long blockSize,
        int fileCount,
        int recoveryFileCount)
    {
        if (totalSourceBytes <= 0 || sourceBlocks <= 0 || recoveryBlocks <= 0 || blockSize <= 0)
        {
            return 0;
        }

        // par2cmdline stores each critical packet floor(log2(blocksInVolume)) + 1 times in that volume.
        var recoveryBlockInt = Math.Max(1, (int)Math.Round(recoveryBlocks));
        var volumeBlocks = GetUniformVolumeBlocks(recoveryBlockInt, recoveryFileCount);
        return EstimateEfficiencyWithVolumes(
            totalSourceBytes, sourceBlocks, recoveryBlocks, blockSize, fileCount, volumeBlocks);
    }

    /// <summary>
    /// Efficiency estimate using an explicit per-volume recovery block layout, so variable (-n omitted)
    /// and limited (-l) volume schemes are modeled with par2cmdline's actual distribution.
    /// </summary>
    public static double EstimateEfficiencyWithVolumes(
        long totalSourceBytes,
        long sourceBlocks,
        double recoveryBlocks,
        long blockSize,
        int fileCount,
        IReadOnlyList<int> volumeBlockCounts)
    {
        if (totalSourceBytes <= 0 || sourceBlocks <= 0 || recoveryBlocks <= 0 || blockSize <= 0)
        {
            return 0;
        }

        // Effective recoverable data uses actual source bytes per block, accounting for block padding.
        var effectiveRecoverableBytes = recoveryBlocks * totalSourceBytes / sourceBlocks;

        // Approximate PAR2 packet overhead: file description, slice checksums, main packet, creator,
        // recovery slice headers (64 + 4 bytes), and the critical packets bundled in each recovery volume.
        var files = Math.Max(1, fileCount);
        var fileDescriptionBytes = 128.0 * files;
        var sliceChecksumBytes = 80.0 * files + sourceBlocks * 20.0;
        var mainPacketBytes = 76.0 + 16.0 * files;
        var creatorBytes = 108.0;
        var criticalBytes = mainPacketBytes + fileDescriptionBytes + sliceChecksumBytes;
        var mainIndexBytes = criticalBytes + creatorBytes;

        var volumeCount = Math.Max(1, volumeBlockCounts.Count);
        var volumeIndexBytes = creatorBytes * volumeCount;
        foreach (var blocksInVolume in volumeBlockCounts)
        {
            if (blocksInVolume <= 0)
            {
                continue;
            }

            var copies = 0;
            for (var t = blocksInVolume; t > 0; t >>= 1)
            {
                copies++;
            }

            volumeIndexBytes += criticalBytes * copies;
        }

        var totalPar2Bytes = recoveryBlocks * (blockSize + 68.0)
            + mainIndexBytes
            + volumeIndexBytes;

        return totalPar2Bytes > 0
            ? Math.Clamp(effectiveRecoverableBytes / totalPar2Bytes * 100.0, 0, 100)
            : 0;
    }

    private static long CeilDiv(long value, long divisor)
    {
        return value / divisor + (value % divisor == 0 ? 0 : 1);
    }

    private static long AlignUp4(long value)
    {
        if (value <= 4)
        {
            return 4;
        }

        return value > long.MaxValue - 3
            ? long.MaxValue / 4 * 4
            : (value + 3) / 4 * 4;
    }
}