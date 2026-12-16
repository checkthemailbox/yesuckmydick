using SummerSync.Core.World;

namespace SummerSync.Core.Tests.World;

public class SessionRulesTests
{
    [Fact]
    public void Each_till_has_its_own_five_minute_cooldown()
    {
        var tills = new TillCooldown();
        Assert.True(tills.Ready(0, 10, 9f, SessionRules.All));
        tills.Paid(0, 10);
        Assert.False(tills.Ready(0, 309.999, 9f, SessionRules.All));
        Assert.True(tills.Ready(1, 11, 9f, SessionRules.All));
        Assert.True(tills.Ready(0, 310, 9f, SessionRules.All));
    }

    [Theory]
    [InlineData(-1, 0f, SessionRules.All)]
    [InlineData(2, 0f, SessionRules.All)]
    [InlineData(0, 9.001f, SessionRules.All)]
    [InlineData(0, 0f, SessionRules.RunOvers)]
    public void Invalid_distant_or_disabled_tills_cannot_be_robbed(int site, float distanceSquared, SessionRules rules)
    {
        Assert.False(new TillCooldown().Ready(site, 10, distanceSquared, rules));
    }

    [Theory]
    [InlineData(3, 3, 0, 5, 5, 3)]
    [InlineData(3, 3, 0, 5, 2, 0)]
    [InlineData(3, 3, 0, 5, 4, 2)]
    [InlineData(2, 5, 0, 5, 5, 2)]
    [InlineData(3, 2, 4, 5, 7, 0)]
    public void Only_purchased_reserved_products_are_refunded(int reserved, int before, int after, int takenBefore, int takenAfter, int units)
    {
        Assert.Equal(units, TillCooldown.StolenUnits(reserved, before, after, takenBefore, takenAfter));
    }
}
