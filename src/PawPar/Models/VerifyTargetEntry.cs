using System.IO;

namespace PawPar.Models;

/// <summary>
/// A .par2 target listed on the Verify &amp; repair page before it is added to the queue.
/// </summary>
public sealed class VerifyTargetEntry
{
    public string FullPath { get; init; } = "";

    public string Name => Path.GetFileName(FullPath);

    public string Location => Path.GetDirectoryName(FullPath) ?? "";
}