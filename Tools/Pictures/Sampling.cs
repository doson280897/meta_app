using System.Text.Json.Serialization;

namespace Tooliko.Tools.Pictures;

/// <summary>How a model makes a picture. Every model remembers its own, because what is good for one spoils the pictures of another.</summary>
/// <param name="Guidance">How strictly the picture follows the prompt. 1 is for models that were made to work without it.</param>
/// <param name="Method">The engine's name of the sampler. Empty uses what is usual for the model.</param>
/// <param name="Scheduler">The same for the way the noise gets less.</param>
/// <param name="Snapshot">Looks like an everyday photo. Only for Qwen-Image 2.1.</param>
internal sealed record Sampling(int Steps, double Guidance, string Method = "", string Scheduler = "", bool Snapshot = false)
{
    /// <summary>The names that other programs for Stable Diffusion show. The engine has more, but these are the ones in common use.</summary>
    public static readonly IReadOnlyList<(string Value, string Name)> Methods =
        [("euler", "Euler"), ("euler_a", "Euler a"), ("heun", "Heun"), ("dpm++2m", "DPM++ 2M"), ("dpm++2m_sde", "DPM++ 2M SDE"), ("dpm++2s_a", "DPM++ 2S a"), ("res_multistep", "Res Multistep"), ("lcm", "LCM")];
    public static readonly IReadOnlyList<(string Value, string Name)> Schedulers =
        [("discrete", "Normal"), ("karras", "Karras"), ("exponential", "Exponential"), ("sgm_uniform", "SGM Uniform"), ("simple", "Simple"), ("beta", "Beta")];

    /// <summary>Such as "DPM++ 2M Karras". Empty when both are the usual ones.</summary>
    [JsonIgnore]
    public string Title => string.Join(' ', new[] { Methods.FirstOrDefault(m => m.Value == Method).Name, Schedulers.FirstOrDefault(s => s.Value == Scheduler).Name }.OfType<string>());

    /// <summary>What the engine wants. What isn't chosen is left out, so that it uses what is usual for the model.</summary>
    /// <param name="flux">FLUX takes the guidance as a part of its input, and works without a second pass for each step.</param>
    public Dictionary<string, object> ForEngine(bool flux, double[] sigmas)
    {
        var all = new Dictionary<string, object> { ["sample_steps"] = Steps, ["guidance"] = new { txt_cfg = flux ? 1 : Guidance, distilled_guidance = flux ? Guidance : 3.5 }, ["custom_sigmas"] = sigmas };
        if (Method.Length > 0) all["sample_method"] = Method;
        if (Scheduler.Length > 0) all["scheduler"] = Scheduler;
        return all;
    }
}
