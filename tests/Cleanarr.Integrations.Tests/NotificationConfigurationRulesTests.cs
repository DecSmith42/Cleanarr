namespace Cleanarr.Integrations.Tests;

/// <summary>Design 10 sections 8.2 and 13.1: the value rules behind startup validation.</summary>
public sealed class NotificationConfigurationRulesTests
{
    [Theory]
    [InlineData("987654321:CLEANARR-TEST-TOKEN_zz9q")]
    [InlineData("1:a")]
    [InlineData("abc_DEF-123")]
    public void ATokenOfLettersDigitsColonUnderscoreAndHyphenIsAccepted(string token) =>
        Assert.True(NotificationConfigurationRules.IsValidBotToken(token));

    [Theory]
    [InlineData("")]
    [InlineData("1:a/b")]
    [InlineData("1:a?b")]
    [InlineData("1:a#b")]
    [InlineData("1:a%2Fb")]
    [InlineData("1:a.b")]
    [InlineData("1:a b")]
    [InlineData("1:a\nb")]
    [InlineData("1:a\r")]
    [InlineData(" 1:ab")]
    [InlineData("telegram://1:ab@telegram?chats=-100")]
    [InlineData("https://api.telegram.org/bot1:ab/sendMessage")]
    [InlineData("1:é")]
    public void ATokenThatCouldChangeTheRequestPathIsRefused(string token) =>
        Assert.False(NotificationConfigurationRules.IsValidBotToken(token));

    [Fact]
    public void ATokenOverTheBoundIsRefused()
    {
        Assert.True(NotificationConfigurationRules.IsValidBotToken(new string('a', 256)));
        Assert.False(NotificationConfigurationRules.IsValidBotToken(new string('a', 257)));
    }

    [Theory]
    [InlineData("123456789", 123456789L)]
    [InlineData("-1001234567890", -1001234567890L)]
    [InlineData("9223372036854775807", long.MaxValue)]
    public void ANumericChatIdIsAccepted(string value, long expected)
    {
        Assert.True(NotificationConfigurationRules.TryParseChatId(value, out var chatId));
        Assert.Equal(expected, chatId);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-0")]
    [InlineData("+5")]
    [InlineData(" 5")]
    [InlineData("5 ")]
    [InlineData("5.0")]
    [InlineData("1e3")]
    [InlineData("9223372036854775808")]
    [InlineData("12345678901234567890")]
    [InlineData("@channel")]
    [InlineData("-")]
    [InlineData("")]
    [InlineData("١٢")]
    public void AnythingElseAsAChatIdIsRefused(string value) =>
        Assert.False(NotificationConfigurationRules.TryParseChatId(value, out _));

    [Theory]
    [InlineData("https://receiver.home.example/hook")]
    [InlineData("http://receiver.home.example:8123/api/webhook/abc")]
    [InlineData("https://receiver.home.example/hook?token=abc")]
    public void AWebhookUrlMayHaveAPathAndAQuery(string url) =>
        Assert.True(NotificationConfigurationRules.TryParseWebhookUrl(url, out _));

    [Theory]
    [InlineData("ftp://receiver.home.example/hook")]
    [InlineData("/hook")]
    [InlineData("https://user:pass@receiver.home.example/hook")]
    [InlineData("https://receiver.home.example/hook#fragment")]
    [InlineData("https://receiver.home.example/hook\n")]
    [InlineData("receiver.home.example/hook")]
    public void AWebhookUrlWithUserInfoFragmentOrAnotherSchemeIsRefused(string url) =>
        Assert.False(NotificationConfigurationRules.TryParseWebhookUrl(url, out _));

    [Theory]
    [InlineData("https://cleanarr.home.example", "https://cleanarr.home.example/")]
    [InlineData("https://cleanarr.home.example/prefix", "https://cleanarr.home.example/prefix/")]
    [InlineData("http://cleanarr.home.example:8080/", "http://cleanarr.home.example:8080/")]
    public void ALinkBaseIsNormalizedWithATrailingSlash(string value, string expected)
    {
        Assert.True(NotificationConfigurationRules.TryParseLinkBaseUrl(value, out var url));
        Assert.Equal(expected, url!.AbsoluteUri);
    }

    [Theory]
    [InlineData("https://cleanarr.home.example/?a=b")]
    [InlineData("https://cleanarr.home.example/#top")]
    [InlineData("https://user@cleanarr.home.example/")]
    [InlineData("ftp://cleanarr.home.example/")]
    [InlineData("cleanarr.home.example")]
    public void ALinkBaseWithAQueryFragmentOrUserInfoIsRefused(string value) =>
        Assert.False(NotificationConfigurationRules.TryParseLinkBaseUrl(value, out _));

    [Theory]
    [InlineData("1", true)]
    [InlineData("20", true)]
    [InlineData("00:00:10", true)]
    [InlineData("0", false)]
    [InlineData("21", false)]
    [InlineData("00:00:30", false)]
    [InlineData("-5", false)]
    [InlineData("ten", false)]
    public void TheTimeoutIsOneToTwentySeconds(string value, bool valid) =>
        Assert.Equal(valid, NotificationConfigurationRules.TryParseTimeout(value, out _));

    [Theory]
    [InlineData("Bearer abc", true)]
    [InlineData("Bearer abc\r\nX-Injected: 1", false)]
    [InlineData("Bearer abc\n", false)]
    [InlineData("", false)]
    public void AHeaderValueHasNoLineBreak(string value, bool valid) =>
        Assert.Equal(valid, NotificationConfigurationRules.IsValidHeaderValue(value));
}
