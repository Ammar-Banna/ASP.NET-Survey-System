using System.Net;
using SurveySystem.Web.Features.Admin;
using SurveySystem.Web.Infrastructure;

namespace SurveySystem.Tests.Unit;

public class ClientAddressTests
{
    [Theory]
    [InlineData("203.0.113.9", "203.0.113.9")]
    [InlineData("::ffff:203.0.113.9", "203.0.113.9")]
    [InlineData("2001:db8:1:2:aaaa::1", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2:bbbb::9", "2001:db8:1:2::/64")]
    public void One_subscriber_has_one_key(string address, string key) => Assert.Equal(key, ClientAddress.Key(IPAddress.Parse(address)));

    [Fact]
    public void Arabic_digits_are_accepted_in_two_factor_codes()
    {
        var secret = Totp.NewSecret();
        var now = DateTimeOffset.UtcNow;
        var code = string.Concat(Totp.Code(secret, Totp.CurrentStep(now)).Select(d => (char)('٠' + (d - '0'))));
        Assert.NotNull(Totp.Verify(secret, code, now));
    }

    [Fact]
    public void Cutting_text_never_leaves_half_an_emoji() => Assert.Equal("ab", VisibleText.Truncate("ab🍎", 3));
}
