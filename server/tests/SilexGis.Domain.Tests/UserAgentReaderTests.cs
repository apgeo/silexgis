// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Activity;

namespace SilexGis.Domain.Tests;

public sealed class UserAgentReaderTests
{
    [Theory]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:133.0) Gecko/20100101 Firefox/133.0",
        "Firefox", "133", "Windows", ActivityDeviceClass.Desktop)]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0",
        "Edge", "131", "Windows", ActivityDeviceClass.Desktop)]
    [InlineData("Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36",
        "Chrome", "130", "Linux", ActivityDeviceClass.Desktop)]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 18_1 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.1 Mobile/15E148 Safari/604.1",
        "Safari", "18", "iOS", ActivityDeviceClass.Phone)]
    [InlineData("Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36",
        "Chrome", "131", "Android", ActivityDeviceClass.Phone)]
    [InlineData("Mozilla/5.0 (Linux; Android 13; SM-X200) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36",
        "Chrome", "120", "Android", ActivityDeviceClass.Tablet)]
    [InlineData("okhttp/4.12.0", "okhttp", "4", null, ActivityDeviceClass.Other)]
    [InlineData("SomethingElse", "Other", null, null, ActivityDeviceClass.Other)]
    public void A_header_is_read_into_a_few_words(
        string header, string browser, string? version, string? os, ActivityDeviceClass device)
    {
        UserAgentReader.Read(header).ShouldBe(new UserAgentFacts(browser, version, os, device));
    }

    [Fact]
    public void No_header_says_nothing()
    {
        UserAgentReader.Read(null).ShouldBe(new UserAgentFacts(null, null, null, ActivityDeviceClass.Other));
    }
}
