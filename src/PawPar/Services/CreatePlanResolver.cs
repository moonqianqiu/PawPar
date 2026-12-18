using System.Text;

namespace PawPar.Services;

public enum VolumeSizingMode
{
    Variable = 0,
    Uniform = 1,
    Limited = 2
}

public enum LimitedVolumePlanError
{
    None = 0,
    LimitTooSmall = 1,
    TooManyVolumes = 2
}

public sealed record LimitedVolumePlan(
    int[] VolumeBlocks,
    bool UsesUniformLayout,
    int RequiredVolumes,
    LimitedVolumePlanError Error);

/// <summary>
/// Pure planning helpers for automatic block size and recovery-volume selection.
/// </summary>
public static class CreatePlanResolver
{
    public const int MaxSourceBlocks = 32768;
    public const int MaxRecoveryBlocks = 32768;
    public const int MaxAutoRecoveryFiles = 4;
    public const int MinBlocksPerAutoVolume = 16;
    public const int MaxUniformRecoveryFiles = 31;
    public const double MaxAutoVolumeEfficiencyLoss = 3.0;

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

    /// <summary>
    /// Sums the padded byte length of each stored source file name. PAR2 stores one
    /// null-terminated UTF-8 description name per source file, padded to 4 bytes.
    /// </summary>
    public static long EstimatePaddedFileNameBytes(IEnumerable<string> relativeFileNames)
    {
        long total = 0;
        foreach (var name in relativeFileNames)
        {
            var bytes = Encoding.UTF8.GetByteCount(name) + 1L;
            total += (bytes + 3) & ~3L;
        }

        return total;
    }

    /// <summary>
    /// Sums the extra Unicode filename packet bytes par2cmdline writes for non-ASCII names.
    /// </summary>
    public static long EstimateUnicodeFileNameBytes(IEnumerable<string> relativeFileNames)
    {
        long total = 0;
        foreach (var name in relativeFileNames)
        {
            if (IsAscii(name))
            {
                continue;
            }

            var utf16Bytes = Encoding.Unicode.GetByteCount(name);
            total += 80 + ((utf16Bytes + 3) & ~3L);
        }

        return total;
    }

    private static bool IsAscii(string value)
    {
        foreach (var ch in value)
        {
            if (ch > 0x7F)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Estimates the on-disk size of one recovery volume, including recovery slice headers,
    /// repeated critical packets, Unicode filename packets, and a 64-byte safety margin over the creator packet.
    /// </summary>
    public static long EstimateVolumeFileBytes(
        int blocksInVolume,
        long blockSize,
        int sourceBlocks,
        IReadOnlyList<string> relativeFileNames)
    {
        return EstimateVolumeFileBytesCore(
            blocksInVolume,
            blockSize,
            sourceBlocks,
            Math.Max(1, relativeFileNames.Count),
            EstimatePaddedFileNameBytes(relativeFileNames),
            EstimateUnicodeFileNameBytes(relativeFileNames));
    }

    private static long EstimateVolumeFileBytesCore(
        int blocksInVolume,
        long blockSize,
        int sourceBlocks,
        int fileCount,
        long paddedFileNameBytes,
        long unicodeFileNameBytes)
    {
        if (blocksInVolume <= 0 || blockSize <= 0 || sourceBlocks <= 0)
        {
            return 0;
        }

        var files = Math.Max(1, fileCount);
        var criticalBytes = (76.0 + 16.0 * files)
            + (120.0 * files + paddedFileNameBytes + unicodeFileNameBytes)
            + (80.0 * files + sourceBlocks * 20.0);
        var copies = 0;
        for (var blocks = blocksInVolume; blocks > 0; blocks >>= 1)
        {
            copies++;
        }

        var bytes = blocksInVolume * (blockSize + 68.0)
            + 168.0
            + criticalBytes * copies;
        return (long)Math.Ceiling(bytes);
    }

    /// <summary>Largest number of recovery blocks that fits a volume under the byte cap.</summary>
    public static int ResolveMaxBlocksPerVolume(
        long maxVolumeBytes,
        long blockSize,
        int sourceBlocks,
        IReadOnlyList<string> relativeFileNames,
        int upperBound)
    {
        var files = Math.Max(1, relativeFileNames.Count);
        return ResolveMaxBlocksPerVolumeCore(
            maxVolumeBytes,
            blockSize,
            sourceBlocks,
            files,
            EstimatePaddedFileNameBytes(relativeFileNames),
            EstimateUnicodeFileNameBytes(relativeFileNames),
            upperBound);
    }

    private static int ResolveMaxBlocksPerVolumeCore(
        long maxVolumeBytes,
        long blockSize,
        int sourceBlocks,
        int fileCount,
        long paddedFileNameBytes,
        long unicodeFileNameBytes,
        int upperBound)
    {
        if (maxVolumeBytes <= 0 || blockSize <= 0 || sourceBlocks <= 0 || upperBound <= 0)
        {
            return 0;
        }

        if (EstimateVolumeFileBytesCore(
                1, blockSize, sourceBlocks, fileCount, paddedFileNameBytes, unicodeFileNameBytes) > maxVolumeBytes)
        {
            return 0;
        }

        var low = 1;
        var high = upperBound;
        while (low < high)
        {
            var mid = low + (high - low + 1) / 2;
            if (EstimateVolumeFileBytesCore(
                    mid, blockSize, sourceBlocks, fileCount, paddedFileNameBytes, unicodeFileNameBytes) <= maxVolumeBytes)
            {
                low = mid;
            }
            else
            {
                high = mid - 1;
            }
        }

        return low;
    }

    /// <summary>
    /// Plans the limited scheme for an explicit byte cap. The cap keeps par2's native -l layout
    /// when it already fits; otherwise it falls back to uniform -u -n volumes sized within the cap.
    /// </summary>
    public static LimitedVolumePlan ResolveLimitedVolumePlan(
        int recoveryBlocks,
        int largestSourceBlocks,
        long blockSize,
        int sourceBlocks,
        IReadOnlyList<string> relativeFileNames,
        long maxVolumeBytes)
    {
        var blocks = Math.Max(1, recoveryBlocks);
        if (maxVolumeBytes <= 0 || blockSize <= 0 || sourceBlocks <= 0)
        {
            return new LimitedVolumePlan([], false, 0, LimitedVolumePlanError.LimitTooSmall);
        }

        var files = Math.Max(1, relativeFileNames.Count);
        var paddedNameBytes = EstimatePaddedFileNameBytes(relativeFileNames);
        var unicodeNameBytes = EstimateUnicodeFileNameBytes(relativeFileNames);
        var limited = GetLimitedVolumeBlocks(blocks, Math.Max(1, largestSourceBlocks));
        var limitedMaxBytes = EstimateVolumeFileBytesCore(
            limited.Max(), blockSize, sourceBlocks, files, paddedNameBytes, unicodeNameBytes);
        if (limitedMaxBytes <= maxVolumeBytes)
        {
            return new LimitedVolumePlan(limited, false, limited.Length, LimitedVolumePlanError.None);
        }

        var maxBlocks = ResolveMaxBlocksPerVolumeCore(
            maxVolumeBytes, blockSize, sourceBlocks, files, paddedNameBytes, unicodeNameBytes, blocks);
        if (maxBlocks <= 0)
        {
            return new LimitedVolumePlan([], true, 0, LimitedVolumePlanError.LimitTooSmall);
        }

        var requiredVolumes = (int)CeilDiv(blocks, maxBlocks);
        if (requiredVolumes > MaxUniformRecoveryFiles)
        {
            return new LimitedVolumePlan([], true, requiredVolumes, LimitedVolumePlanError.TooManyVolumes);
        }

        var uniform = GetUniformVolumeBlocks(blocks, requiredVolumes);
        return new LimitedVolumePlan(uniform, true, uniform.Length, LimitedVolumePlanError.None);
    }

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
    /// Picks the deterministic auto block size: a 4-byte aligned size close to
    /// sqrt(total size) / 10 source blocks, matching MultiPar's balance between
    /// packet overhead and repair granularity. Efficiency does not grow the block
    /// size because that would reduce the number of source and recovery blocks.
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
    /// sixteen recovery blocks, and splitting may not lower estimated efficiency by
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