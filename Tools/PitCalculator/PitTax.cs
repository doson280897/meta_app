namespace Tooliko.Tools.PitCalculator;

/// <summary>What one payment comes to.</summary>
/// <param name="Income">Before tax.</param>
/// <param name="Pay">What the person gets.</param>
internal readonly record struct PitTax(decimal Income, decimal Tax, decimal Pay)
{
    /// <param name="isNet">The person gets the full amount, and the tax comes on top.</param>
    /// <param name="limit">From this amount on, a payment is taxed.</param>
    /// <param name="rate">In percent.</param>
    /// <param name="total">What is compared with the limit, when that isn't the payment alone.</param>
    public static PitTax Of(decimal amount, bool isNet, decimal limit, decimal rate, decimal? total = null)
    {
        if (amount <= 0 || (total ?? amount) < limit || rate <= 0) return new(amount, 0, amount);
        var kept = 1 - rate / 100;
        if (isNet)
        {
            var income = Whole(amount / kept);
            return new(income, income - amount, amount);
        }
        // Like Fast: what is paid is rounded, and the tax is the rest. Rounding the tax gives 1 đồng more when it ends in .5.
        var pay = Whole(amount * kept);
        return new(amount, amount - pay, pay);
    }

    private static decimal Whole(decimal amount) => Math.Round(amount, 0, MidpointRounding.AwayFromZero);
}
