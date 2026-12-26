using EventRegistration.Infrastructure;
using EventRegistration.Models;
using EventRegistration.Services;
using EventRegistration.Services.Email;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.Configuration;

namespace EventRegistration.Tests;

public class UiHelperTests
{
    [Fact]
    public void Icons_are_decorative_inline_svg()
    {
        var html = Icons.Svg("calendar", "mt-1").ToString();
        Assert.StartsWith("<svg class=\"icon mt-1\"", html);
        Assert.Contains("aria-hidden=\"true\"", html);
        Assert.DoesNotContain("style=", html);
        Assert.Throws<ArgumentException>(() => Icons.Svg("no-such-icon"));
    }

    [Fact]
    public void Flash_message_is_read_once()
    {
        var tempData = new TempDataDictionary(new DefaultHttpContext(), new NoopTempDataProvider());
        Assert.Null(tempData.Take());
        tempData.Set(FlashKind.Warning, "Careful");
        var flash = tempData.Take();
        Assert.Equal((FlashKind.Warning, "Careful"), flash);
        Assert.Equal("alert-warning", Flash.CssClass(flash!.Value.Kind));
    }

    [Fact]
    public void Contact_details_have_defaults_and_can_be_changed_or_hidden()
    {
        var defaults = SiteOptions.FromConfiguration(new ConfigurationBuilder().Build());
        Assert.Equal(SiteOptions.DefaultContactEmail, defaults.ContactEmail);

        var custom = SiteOptions.FromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CONTACT_EMAIL"] = " club@example.org ", ["CONTACT_PHONE"] = "-", ["CONTACT_ADDRESS"] = "",
        }).Build());
        Assert.Equal("club@example.org", custom.ContactEmail);
        Assert.Null(custom.ContactPhone);
        Assert.Null(custom.ContactAddress);
    }

    [Fact]
    public void Status_labels_read_naturally()
    {
        var ev = new EventItem { Capacity = 10, RegisteredCount = 9 };
        Assert.Equal("1 seat left", EventStatusDisplay.Label(ev, EventStatus.Open));
        ev.RegisteredCount = 4;
        Assert.Equal("6 seats left", EventStatusDisplay.Label(ev, EventStatus.Open));
        Assert.Equal("Full", EventStatusDisplay.Label(ev, EventStatus.Full));
        Assert.StartsWith("Registrations closed", EventStatusDisplay.ClosedReason(EventStatus.Started));
    }

    [Fact]
    public void Email_link_is_left_out_without_a_public_address()
    {
        var reg = IcsBuilderTests.SampleRegistration();
        reg.ConfirmationCode = ConfirmationCodes.New();
        Assert.Null(new EmailComposer(new SiteOptions()).ManageUrl(reg));
        Assert.Equal($"https://events.example.org/registrations/{reg.ConfirmationCode}",
            new EmailComposer(new SiteOptions { PublicBaseUrl = "https://events.example.org" }).ManageUrl(reg));
    }

    private sealed class NoopTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
}
