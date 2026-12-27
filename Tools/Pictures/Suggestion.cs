using MetaApp.Core;

namespace MetaApp.Tools.Pictures;

/// <summary>How a version would run on this PC.</summary>
/// <param name="Slower">About how many times longer a picture takes than with a model that fits. 1 when it fits.</param>
internal sealed record Choice(ModelVersion Version, Fit Fit, double Slower);

/// <summary>Works out from the measured hardware what runs best. Nothing here knows any card by name.</summary>
internal static class Suggestion
{
    private const long GB = 1L << 30, MB = 1L << 20;
    /// <summary>What the engine needs beside the model: room for the picture, and what it leaves free for others. Measured with the engine's own report.</summary>
    public const long WorkRoom = 1150 * MB;
    /// <summary>Smaller cards get no useful part of the model.</summary>
    private const long LeastCard = 2300 * MB;
    /// <summary>For Windows and other programs.</summary>
    private const long KeepMemory = 3 * GB;
    /// <summary>A version that takes this many times longer is not suggested when there is a faster one.</summary>
    private const double MostSlower = 1.5;

    /// <summary>The graphics card has room for the whole text encoder. In pieces, a large one made the card stop later, in the middle of the picture.</summary>
    public static bool CardHoldsText(long card, long size) => card >= size + 4 * GB;
    /// <summary>The processor can read the prompt with it. With 28 GB of memory for a text encoder of 16 GB, that worked only sometimes.</summary>
    public static bool MemoryHoldsText(long memory, long size) => memory >= size + 12 * GB;

    /// <summary>What the graphics card has for the model.</summary>
    public static long Room(PcHardware pc) =>
        pc.Card is not { Memory: var all } || !pc.HasVulkan || all < LeastCard ? 0 : all - Math.Clamp(pc.CardMemoryUsed, 300 * MB, UsualUse(all)) - WorkRoom;

    /// <summary>A model is kept for a long time, so a game that happens to be open now must not decide about it.</summary>
    private static long UsualUse(long all) => Math.Max(300 * MB, Math.Min(all / 4, 1200 * MB));

    /// <summary>Other programs use so much of the graphics card now that pictures would take longer.</summary>
    public static bool IsCardBusy(PcHardware pc) => Room(pc) > 0 && pc.CardMemoryUsed > UsualUse(pc.Card!.Memory);

    public static Choice Check(PcHardware pc, ModelVersion version, long textSize)
    {
        var (fit, slower) = Check(pc, version.File.Size, textSize);
        return new(version, fit, slower);
    }

    public static (Fit Fit, double Slower) Check(PcHardware pc, long size, long textSize)
    {
        // The prompt is read first and the picture made after it, so only the larger model counts.
        var memory = pc.Memory - KeepMemory;
        var room = Room(pc);
        if (room <= 0) return memory >= Math.Max(size, textSize) ? (Fit.Processor, 1) : (Fit.No, 1);
        if (textSize > Math.Max(room, memory)) return (Fit.No, 1);
        if (size <= room) return (Fit.Whole, 1);
        // The part that doesn't fit is brought in again for every step. Measured: 16% missing takes 2 times as long, 35% takes 4 times.
        return memory >= size ? (Fit.Pieces, 1 + 8.0 * (size - room) / size) : (Fit.No, 1);
    }

    /// <summary>The most exact version that runs at full speed. When none does, the fastest one.</summary>
    /// <param name="choices">The smallest first.</param>
    public static Choice? Best(IReadOnlyList<Choice> choices) =>
        choices.LastOrDefault(c => c.Fit == Fit.Whole)
        ?? choices.LastOrDefault(c => c.Fit == Fit.Pieces && c.Slower <= MostSlower)
        ?? choices.FirstOrDefault(c => c.Fit is Fit.Pieces or Fit.Processor);
}
