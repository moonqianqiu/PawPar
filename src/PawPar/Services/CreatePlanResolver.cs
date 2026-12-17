namespace PawPar.Services;

/// <summary>
/// Pure planning helpers for automatic block size and recovery-volume selection.
/// </summary>
public static class CreatePlanResolver
{
    public const int MaxSourceBlocks = 32768;
    public const int MaxAutoRecoveryFiles = 4;
    public const int MinBlocksPerAutoVolume = 8;
    public const double MaxAutoVolumeEfficiencyLoss = 3.0;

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
    public static long ResolveAutoBlockSize(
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

        // par2cmdline evenly splits recovery blocks across volumes, then stores each critical packet
        // floor(log2(blocksInVolume)) + 1 times in that volume.
        var volumeCount = Math.Max(1, recoveryFileCount);
        var recoveryBlockInt = Math.Max(1, (int)Math.Round(recoveryBlocks));
        var baseBlocks = recoveryBlockInt / volumeCount;
        var remainder = recoveryBlockInt % volumeCount;
        var volumeIndexBytes = creatorBytes * volumeCount;
        for (var i = 0; i < volumeCount; i++)
        {
            var blocksInVolume = baseBlocks + (i < remainder ? 1 : 0);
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