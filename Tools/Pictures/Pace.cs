namespace MetaApp.Tools.Pictures;

/// <summary>Tells how long the rest of a picture takes. The first step also loads the model, so it doesn't count as soon as there is another one.</summary>
/// <param name="known">Seconds for a step from an earlier picture, or 0.</param>
internal sealed class Pace(int steps, double known)
{
    private double first, last;

    public int Done { get; private set; }
    /// <summary>Seconds for one step, or 0 when it isn't known yet.</summary>
    public double Step { get; private set; } = known;
    /// <summary>It was measured with this picture.</summary>
    public bool Measured => Done > 1;

    /// <param name="now">Seconds on any clock.</param>
    public void Tell(int done, double now)
    {
        if (last == 0) last = now;
        if (done <= Done) return;
        if (Done == 0) first = now;
        else Step = (now - first) / (done - 1);
        (Done, last) = (done, now);
    }

    /// <summary>How much of the steps is done, with the part of the current one.</summary>
    public double Part(double now) => (Done + (Step > 0 ? Math.Min(0.95, (now - last) / Step) : 0)) / steps;

    /// <summary>Seconds until the last step is done.</summary>
    public double Left(double now) => Step <= 0 ? 0 : Math.Max(0, Step * (steps - Done) - Math.Min(Step, now - last));
}
