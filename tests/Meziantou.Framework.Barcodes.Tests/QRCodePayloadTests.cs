using Meziantou.Framework.Imaging.Barcodes;
using Meziantou.Xunit;

namespace Meziantou.Framework.Barcodes.Tests;

public class QRCodePayloadTests
{
    [Fact]
    public void ReadmeExample_Payloads()
    {
        #region QRCodePayload_Create
        // WiFi
        var wifi = QRCodePayload.Wifi("MyNetwork", "password123", WifiAuthentication.WPA);
        Assert.Equal("WIFI:T:WPA;S:MyNetwork;P:password123;;", wifi);

        // vCard
        var vcard = QRCodePayload.VCard("Doe", "John", phone: "+1234567890", email: "john@example.com");
        Assert.StartsWith("BEGIN:VCARD\r\nVERSION:3.0\r\nN:Doe;John;;;\r\nFN:John Doe\r\n", vcard);

        // MeCard (compact contact format)
        var mecard = QRCodePayload.MeCard("Doe", "John", phone: "+1234567890");
        Assert.Equal("MECARD:N:Doe,John;TEL:+1234567890;;", mecard);

        // Email
        var email = QRCodePayload.Email("test@example.com", subject: "Hello");
        Assert.Equal("mailto:test@example.com?subject=Hello", email);

        // Phone
        var phone = QRCodePayload.Phone("+1234567890");
        Assert.Equal("tel:+1234567890", phone);

        // SMS
        var sms = QRCodePayload.Sms("+1234567890", "Hello!");
        Assert.Equal("smsto:+1234567890:Hello!", sms);

        // Geolocation
        var geo = QRCodePayload.Geolocation(48.8566, 2.3522);
        Assert.Equal("geo:48.8566,2.3522", geo);

        // Calendar event
        var evt = QRCodePayload.CalendarEvent("Meeting",
            new DateTime(2025, 6, 15, 14, 0, 0, DateTimeKind.Utc),
            new DateTime(2025, 6, 15, 15, 0, 0, DateTimeKind.Utc),
            location: "Room 42");
        Assert.Contains("DTSTART:20250615T140000Z\r\n", evt);

        // OTP Auth (2FA setup)
        var otp = QRCodePayload.OneTimePassword(OneTimePasswordType.Totp,
            "JBSWY3DPEHPK3PXP", "user@example.com", issuer: "MyApp");
        Assert.Equal("otpauth://totp/MyApp:user%40example.com?secret=JBSWY3DPEHPK3PXP&issuer=MyApp", otp);

        // Bitcoin payment
        var btc = QRCodePayload.Bitcoin("1A1zP1eP5QGefi2DMPTfTL5SLmv7DivfNa", amount: 0.05m);
        Assert.Equal("bitcoin:1A1zP1eP5QGefi2DMPTfTL5SLmv7DivfNa?amount=0.05", btc);

        // SEPA payment (EPC QR)
        var sepa = QRCodePayload.SepaPayment("Example", "DE00000000000000000000", 12.50m,
            remittanceText: "Donation");
        Assert.StartsWith("BCD\n002\n1\nSCT\n", sepa);
        #endregion
    }

    [Fact]
    public void Documentation_WifiQRCode()
    {
        #region QRCodePayload_WifiQRCode
        var payload = QRCodePayload.Wifi("Guests", "correct horse battery staple", WifiAuthentication.WPA);
        var qrCode = QRCode.Create(payload, ErrorCorrectionLevel.Q);

        // A phone that scans it offers to join the network
        using var image = qrCode.ToImage(new QRCodeRenderOptions { ModuleSize = 4 });
        #endregion

        DocumentationImages.AssertPng("WifiQRCode", PngRendering.Encode(image));
    }

    [Fact]
    public void Wifi_WPA_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.Wifi("MyNetwork", "MyPassword123");

        Assert.Equal("WIFI:T:WPA;S:MyNetwork;P:MyPassword123;;", payload);
    }

    [Fact]
    public void Wifi_WEP_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.Wifi("MyNetwork", "MyKey", WifiAuthentication.WEP);

        Assert.Equal("WIFI:T:WEP;S:MyNetwork;P:MyKey;;", payload);
    }

    [Fact]
    public void Wifi_Open_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.Wifi("OpenNet", authentication: WifiAuthentication.None);

        Assert.Equal("WIFI:T:nopass;S:OpenNet;;", payload);
    }

    [Fact]
    public void Wifi_Hidden_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.Wifi("HiddenNet", "pass", hidden: true);

        Assert.Equal("WIFI:T:WPA;S:HiddenNet;P:pass;H:true;;", payload);
    }

    [Fact]
    public void Wifi_SpecialCharactersEscaped()
    {
        var payload = QRCodePayload.Wifi("My;Net", "pass:word");

        Assert.Equal("""WIFI:T:WPA;S:My\;Net;P:pass\:word;;""", payload);
    }

    [Fact]
    public void Wifi_PasswordWithBackslashAndQuote()
    {
        var payload = QRCodePayload.Wifi("Net", """p\a"ss""");

        Assert.Equal("""WIFI:T:WPA;S:Net;P:p\\a\"ss;;""", payload);
    }

    [Fact]
    public void Wifi_ThrowsWhenSsidIsNull()
    {
        Assert.Throws<ArgumentNullException>(() => QRCodePayload.Wifi(null!));
    }

    [Fact]
    public void Wifi_HexadecimalTextIsNotQuotedByDefault()
    {
        Assert.Equal("WIFI:T:WPA;S:CAFE;P:deadbeef12;;", QRCodePayload.Wifi("CAFE", "deadbeef12"));
    }

    [Fact]
    public void Wifi_QuotesHexadecimalText()
    {
        #region QRCodePayload_WifiHexadecimal
        // "CAFE" is also the hexadecimal form of two bytes: the quotes tell the readers that it is a text
        var payload = QRCodePayload.Wifi("CAFE", "correct horse", WifiAuthentication.WPA, hidden: false, quoteHexadecimalText: true);
        Assert.Equal("""WIFI:T:WPA;S:"CAFE";P:correct horse;;""", payload);
        #endregion
    }

    [Theory]
    [InlineData("12345678", "deadbeef12", WifiAuthentication.WPA, """WIFI:T:WPA;S:"12345678";P:"deadbeef12";;""")]
    [InlineData("CAFES", "", WifiAuthentication.WPA, "WIFI:T:WPA;S:CAFES;P:;;")]
    [InlineData("CA\"FE", "pass", WifiAuthentication.WPA, """WIFI:T:WPA;S:CA\"FE;P:pass;;""")]
    [InlineData("Net", "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", WifiAuthentication.WPA, "WIFI:T:WPA;S:Net;P:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef;;")]
    [InlineData("DEAD", "1234567890", WifiAuthentication.WEP, """WIFI:T:WEP;S:"DEAD";P:1234567890;;""")]
    [InlineData("DEAD", "12345", WifiAuthentication.WEP, """WIFI:T:WEP;S:"DEAD";P:"12345";;""")]
    [InlineData("DEAD", null, WifiAuthentication.None, """WIFI:T:nopass;S:"DEAD";;""")]
    public void Wifi_QuotesOnlyTheTextThatLooksHexadecimal(string ssid, string? password, WifiAuthentication authentication, string expected)
    {
        Assert.Equal(expected, QRCodePayload.Wifi(ssid, password, authentication, hidden: false, quoteHexadecimalText: true));
    }

    [Fact]
    public void VCard_FullContact_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.VCard("Doe", "John",
            phone: "+1234567890", email: "john@example.com",
            organization: "ACME", title: "Engineer",
            url: "https://example.com", address: "123 Main St");

        Assert.Equal(
            "BEGIN:VCARD\r\nVERSION:3.0\r\nN:Doe;John;;;\r\nFN:John Doe\r\nTEL:+1234567890\r\n" +
            "EMAIL:john@example.com\r\nORG:ACME\r\nTITLE:Engineer\r\nURL:https://example.com\r\n" +
            "ADR:;;123 Main St;;;;\r\nEND:VCARD", payload);
    }

    [Fact]
    public void VCard_MinimalContact_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.VCard("Doe");

        Assert.Equal("BEGIN:VCARD\r\nVERSION:3.0\r\nN:Doe;;;;\r\nFN:Doe\r\nEND:VCARD", payload);
    }

    [Fact]
    public void VCard_ThrowsWhenLastNameIsNull()
    {
        Assert.Throws<ArgumentNullException>(() => QRCodePayload.VCard(null!));
    }

    [Fact]
    public void VCard_EscapesStructuralCharactersInNames()
    {
        // A surname containing ';' previously produced a six-component N: field, so importers
        // read "Jr" as the given name.
        var payload = QRCodePayload.VCard("van der Berg; Jr", "Jan");

        Assert.Equal(@"BEGIN:VCARD" + "\r\n" + @"VERSION:3.0" + "\r\n" + @"N:van der Berg\; Jr;Jan;;;" + "\r\n" + @"FN:Jan van der Berg\; Jr" + "\r\nEND:VCARD", payload);
    }

    [Fact]
    public void VCard_EscapesCommasAndBackslashes()
    {
        var payload = QRCodePayload.VCard("Doe", address: @"1 Main St, Apt \ 2");

        Assert.Contains(@"ADR:;;1 Main St\, Apt \\ 2;;;;", payload);
    }

    [Theory]
    [InlineData("a@b.com\r\nTEL:+19999999999")]
    [InlineData("a@b.com\nURL:https://evil.example")]
    public void VCard_NewLineInAValueCannotInjectAProperty(string email)
    {
        var payload = QRCodePayload.VCard("Doe", "John", email: email);

        // Six content lines - BEGIN, VERSION, N, FN, EMAIL, END - so five separators.
        Assert.HasCount(6, payload.Split("\r\n"));
        Assert.DoesNotContain("\r\nTEL:", payload);
        Assert.DoesNotContain("\r\nURL:", payload);
    }

    [Theory]
    [InlineData("First\rSecond", "First\\nSecond")]
    [InlineData("First\nSecond", "First\\nSecond")]
    [InlineData("First\r\nSecond", "First\\nSecond")]
    [InlineData("First\r\rSecond", "First\\n\\nSecond")]
    [InlineData("First\r\r\nSecond", "First\\n\\nSecond")]
    [InlineData("First\n\rSecond", "First\\n\\nSecond")]
    [InlineData("First\r", "First\\n")]
    [InlineData("\rFirst", "\\nFirst")]
    public void VCardAndCalendarEvent_EveryLineEndingIsAnEscapedNewLine(string text, string expected)
    {
        var card = QRCodePayload.VCard("Doe", address: text);
        Assert.Equal("BEGIN:VCARD\r\nVERSION:3.0\r\nN:Doe;;;;\r\nFN:Doe\r\nADR:;;" + expected + ";;;;\r\nEND:VCARD", card);

        var start = new DateTime(2025, 1, 1, 9, 0, 0, DateTimeKind.Utc);
        var calendarEvent = QRCodePayload.CalendarEvent(text, start, start.AddHours(1), location: text, description: text);
        Assert.Equal("BEGIN:VEVENT\r\nSUMMARY:" + expected + "\r\nDTSTART:20250101T090000Z\r\nDTEND:20250101T100000Z\r\nLOCATION:" + expected + "\r\nDESCRIPTION:" + expected + "\r\nEND:VEVENT", calendarEvent);
    }

    [Theory]
    [InlineData("https://example.com/path;param=1,2", "https://example.com/path;param=1,2")]
    [InlineData("https://example.com/?q=a%20b&c=d#e", "https://example.com/?q=a%20b&c=d#e")]
    [InlineData("https://example.com/\u00e9", "https://example.com/\u00e9")]
    [InlineData(@"https://example.com/a\b", "https://example.com/a%5Cb")]
    [InlineData("https://example.com\r\nTEL:+19999999999", "https://example.com%0D%0ATEL:+19999999999")]
    [InlineData("https://example.com\rTEL:+19999999999", "https://example.com%0DTEL:+19999999999")]
    [InlineData("https://example.com\nTEL:+19999999999", "https://example.com%0ATEL:+19999999999")]
    [InlineData("https://example.com/\t\u0085", "https://example.com/%09%C2%85")]
    public void VCard_UrlIsAUriValue(string url, string expected)
    {
        var payload = QRCodePayload.VCard("Doe", url: url);

        Assert.Equal("BEGIN:VCARD\r\nVERSION:3.0\r\nN:Doe;;;;\r\nFN:Doe\r\nURL:" + expected + "\r\nEND:VCARD", payload);
    }

    [Fact]
    public void VCard_UsesCarriageReturnLineFeedRegardlessOfPlatform()
    {
        var payload = QRCodePayload.VCard("Doe");

        Assert.HasCount(5, payload.Split("\r\n"));
        Assert.DoesNotContain("\n", payload.Replace("\r\n", "", StringComparison.Ordinal));
    }

    [Fact]
    public void CalendarEvent_NewLineInSummaryCannotInjectASecondEvent()
    {
        var payload = QRCodePayload.CalendarEvent(
            "Meeting\r\nEND:VEVENT\r\nBEGIN:VEVENT\r\nSUMMARY:Injected",
            new DateTime(2025, 1, 1, 9, 0, 0, DateTimeKind.Utc),
            new DateTime(2025, 1, 1, 10, 0, 0, DateTimeKind.Utc));

        // The injected text survives as escaped content inside SUMMARY, so it is inert: what
        // matters is that it never becomes a content line of its own.
        var lines = payload.Split("\r\n");
        Assert.Single(lines, line => line is "BEGIN:VEVENT");
        Assert.Single(lines, line => line is "END:VEVENT");
        Assert.HasCount(5, lines);
    }

    [Fact]
    public void Email_WithSubjectAndBody_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.Email("test@example.com", "Hello World", "Message body");

        Assert.Equal("mailto:test@example.com?subject=Hello%20World&body=Message%20body", payload);
    }

    [Fact]
    public void Email_AddressOnly_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.Email("test@example.com");

        Assert.Equal("mailto:test@example.com", payload);
    }

    [Fact]
    public void Email_WithSubjectOnly_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.Email("test@example.com", subject: "Hello");

        Assert.Equal("mailto:test@example.com?subject=Hello", payload);
    }

    [Fact]
    public void Email_WithBodyOnly_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.Email("test@example.com", body: "Body text");

        Assert.Equal("mailto:test@example.com?body=Body%20text", payload);
    }

    [Theory]
    [InlineData("line1\nline2", "line1%0D%0Aline2")]
    [InlineData("line1\rline2", "line1%0D%0Aline2")]
    [InlineData("line1\r\nline2", "line1%0D%0Aline2")]
    [InlineData("\n\r\r\n", "%0D%0A%0D%0A%0D%0A")]
    public void Email_EveryLineEndingOfTheBodyIsCarriageReturnLineFeed(string body, string expected)
    {
        Assert.Equal("mailto:a@b.com?subject=s&body=" + expected, QRCodePayload.Email("a@b.com", "s", body));
    }

    [Fact]
    public void Email_ThrowsWhenAddressIsNull()
    {
        Assert.Throws<ArgumentNullException>(() => QRCodePayload.Email(null!));
    }

    [Fact]
    public void Phone_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.Phone("+1234567890");

        Assert.Equal("tel:+1234567890", payload);
    }

    [Fact]
    public void Phone_ThrowsWhenNumberIsNull()
    {
        Assert.Throws<ArgumentNullException>(() => QRCodePayload.Phone(null!));
    }

    [Fact]
    public void Sms_WithMessage_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.Sms("+1234567890", "Hello!");

        Assert.Equal("smsto:+1234567890:Hello!", payload);
    }

    [Fact]
    public void Sms_NumberOnly_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.Sms("+1234567890");

        Assert.Equal("smsto:+1234567890", payload);
    }

    [Fact]
    public void Email_AddressCannotInjectQueryParameters()
    {
        var payload = QRCodePayload.Email("victim@x.com?bcc=attacker@evil.example", "Hi");

        // The '?' is encoded, so the address stays one address and subject= is the first
        // parameter. Only the last '@' separates the local part from the domain, so the earlier
        // one is encoded too.
        Assert.Equal("mailto:victim%40x.com%3Fbcc%3Dattacker@evil.example?subject=Hi", payload);
    }

    [Theory]
    [InlineData("a@b.com", "mailto:a@b.com")]
    [InlineData("a.b+tag@c.example", "mailto:a.b%2Btag@c.example")]
    [InlineData("no-at-sign", "mailto:no-at-sign")]
    [InlineData("a@b@c.com", "mailto:a%40b@c.com")]
    public void Email_KeepsOnlyTheAddressSeparatorReadable(string address, string expected)
    {
        Assert.Equal(expected, QRCodePayload.Email(address));
    }

    [Theory]
    [InlineData("+1234567890", "tel:+1234567890")]
    [InlineData("1234567890", "tel:1234567890")]
    [InlineData("+1-555-0100", "tel:+1-555-0100")]
    [InlineData("+1+555", "tel:+1%2B555")]
    [InlineData("1+555", "tel:1%2B555")]
    [InlineData(" +1555", "tel:+1555")]
    public void Phone_KeepsOnlyTheLeadingPlusReadable(string number, string expected)
    {
        // RFC 3966 allows '+' only as the international prefix, so a later one is not structural.
        Assert.Equal(expected, QRCodePayload.Phone(number));
    }

    [Theory]
    [InlineData("a@b.com#fragment")]
    [InlineData("a@b.com&x=1")]
    [InlineData("a@b.com ")]
    public void Email_AddressStructuralCharactersAreEncoded(string address)
    {
        var payload = QRCodePayload.Email(address);

        Assert.Equal(1, payload.Count(c => c == ':'));
        Assert.DoesNotContain("?", payload);
        Assert.DoesNotContain("#", payload);
        Assert.DoesNotContain("&", payload);
    }

    [Fact]
    public void Bitcoin_AddressCannotInjectQueryParameters()
    {
        var payload = QRCodePayload.Bitcoin("addr?amount=999", amount: 0.05m);

        Assert.Equal("bitcoin:addr%3Famount%3D999?amount=0.05", payload);
    }

    [Fact]
    public void Sms_NumberCannotShiftTheMessageSeparator()
    {
        var payload = QRCodePayload.Sms("+1555:evil", "Hello");

        // Exactly two colons: the scheme separator and the number/message separator.
        Assert.Equal("smsto:+1555%3Aevil:Hello", payload);
    }

    [Fact]
    public void Phone_NumberStructuralCharactersAreEncoded()
    {
        Assert.Equal("tel:+1234567890", QRCodePayload.Phone("+1234567890"));
        Assert.Equal("tel:+1555%3Fx%3D1", QRCodePayload.Phone("+1555?x=1"));
    }

    [Theory]
    [InlineData("+1 (555) 123-4567", "tel:+1(555)123-4567", "smsto:+15551234567")]
    [InlineData("+33\u00A01.23.45\u202F67 89", "tel:+331.23.456789", "smsto:+33123456789")]
    [InlineData("*100#", "tel:*100%23", "smsto:*100#")]
    [InlineData("1-800-FLOWERS", "tel:1-800-FLOWERS", "smsto:1800FLOWERS")]
    [InlineData("555%28;ext=1", "tel:555%2528%3Bext%3D1", "smsto:555%2528%3Bext%3D1")]
    public void PhoneAndSms_NormalizeThePrintedFormOfANumber(string number, string expectedPhone, string expectedSms)
    {
        Assert.Equal(expectedPhone, QRCodePayload.Phone(number));
        Assert.Equal(expectedSms, QRCodePayload.Sms(number));
        Assert.Equal(expectedSms + ":hi (you) #1", QRCodePayload.Sms(number, "hi (you) #1"));
    }

    [Fact]
    public void Sms_ThrowsWhenNumberIsNull()
    {
        Assert.Throws<ArgumentNullException>(() => QRCodePayload.Sms(null!));
    }

    [Fact]
    public void Geolocation_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.Geolocation(48.8566, 2.3522);

        Assert.Equal("geo:48.8566,2.3522", payload);
    }

    [Fact]
    public void Geolocation_NegativeCoordinates()
    {
        var payload = QRCodePayload.Geolocation(-33.8688, 151.2093);

        Assert.Equal("geo:-33.8688,151.2093", payload);
    }

    [Theory]
    [InlineData(0.0000001, 0, "geo:0.0000001,0")]
    [InlineData(-0.00001, 0.00001234, "geo:-0.00001,0.00001234")]
    [InlineData(-0.0, 0.0, "geo:0,0")]
    [InlineData(90, 180, "geo:90,180")]
    [InlineData(-90, -180, "geo:-90,-180")]
    [InlineData(0.1, 100, "geo:0.1,100")]
    [InlineData(48.856600000000007, 151.20930000000001, "geo:48.85660000000001,151.2093")]
    [InlineData(89.99999999999999, -179.99999999999997, "geo:89.99999999999999,-179.99999999999997")]
    [InlineData(1e-28, -1e-28, "geo:0.0000000000000000000000000001,-0.0000000000000000000000000001")]
    [InlineData(double.Epsilon, -double.Epsilon, "geo:0,0")]
    public void Geolocation_WritesDecimalNumbers(double latitude, double longitude, string expected)
    {
        Assert.Equal(expected, QRCodePayload.Geolocation(latitude, longitude));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(double.MaxValue)]
    [InlineData(90.00000000000001)]
    [InlineData(-90.00000000000001)]
    public void Geolocation_ThrowsWhenLatitudeIsOutOfRange(double latitude)
    {
        Assert.Throws<ArgumentOutOfRangeException>(nameof(latitude), () => QRCodePayload.Geolocation(latitude, 0));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(double.MinValue)]
    [InlineData(180.00000000000003)]
    [InlineData(-180.00000000000003)]
    [InlineData(181)]
    public void Geolocation_ThrowsWhenLongitudeIsOutOfRange(double longitude)
    {
        Assert.Throws<ArgumentOutOfRangeException>(nameof(longitude), () => QRCodePayload.Geolocation(0, longitude));
    }

    [Fact]
    public void CalendarEvent_Full_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.CalendarEvent(
            "Team Meeting",
            new DateTime(2025, 6, 15, 14, 0, 0, DateTimeKind.Utc),
            new DateTime(2025, 6, 15, 15, 0, 0, DateTimeKind.Utc),
            location: "Room 42",
            description: "Weekly sync");

        Assert.Equal(
            "BEGIN:VEVENT\r\nSUMMARY:Team Meeting\r\nDTSTART:20250615T140000Z\r\nDTEND:20250615T150000Z\r\n" +
            "LOCATION:Room 42\r\nDESCRIPTION:Weekly sync\r\nEND:VEVENT", payload);
    }

    [Fact]
    public void CalendarEvent_Minimal_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.CalendarEvent(
            "Meeting",
            new DateTime(2025, 1, 1, 9, 0, 0, DateTimeKind.Utc),
            new DateTime(2025, 1, 1, 10, 0, 0, DateTimeKind.Utc));

        Assert.Equal("BEGIN:VEVENT\r\nSUMMARY:Meeting\r\nDTSTART:20250101T090000Z\r\nDTEND:20250101T100000Z\r\nEND:VEVENT", payload);
    }

    [Fact]
    public void CalendarEvent_UnspecifiedKindIsUtc()
    {
        CheckUnspecifiedKindIsUtc();
    }

    // Sets the system time zone, so it must not run beside any other test. TZ is only read on Unix.
    [Theory(DisableParallelization = true), RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    [InlineData("America/New_York")]
    [InlineData("Asia/Tokyo")]
    public void CalendarEvent_UnspecifiedKindIsUtcInEveryTimeZone(string timeZoneId)
    {
        var previous = Environment.GetEnvironmentVariable("TZ");
        try
        {
            Environment.SetEnvironmentVariable("TZ", timeZoneId);
            TimeZoneInfo.ClearCachedData();
            Assert.NotEqual(TimeSpan.Zero, TimeZoneInfo.Local.BaseUtcOffset);
            CheckUnspecifiedKindIsUtc();
        }
        finally
        {
            Environment.SetEnvironmentVariable("TZ", previous);
            TimeZoneInfo.ClearCachedData();
        }
    }

    private static void CheckUnspecifiedKindIsUtc()
    {
        var start = new DateTime(2025, 6, 15, 14, 0, 0, DateTimeKind.Unspecified);
        const string Expected = "BEGIN:VEVENT\r\nSUMMARY:M\r\nDTSTART:20250615T140000Z\r\nDTEND:20250615T150000Z\r\nEND:VEVENT";

        Assert.Equal(Expected, QRCodePayload.CalendarEvent("M", start, start.AddHours(1)));

        // A local time is still converted, also beside a time of another kind
        var utcStart = DateTime.SpecifyKind(start, DateTimeKind.Utc);
        Assert.Equal(Expected, QRCodePayload.CalendarEvent("M", utcStart.ToLocalTime(), start.AddHours(1)));
    }

    [Fact]
    public void CalendarEvent_ThrowsWhenTheEndIsBeforeTheStart()
    {
        var start = new DateTime(2025, 6, 15, 14, 0, 0, DateTimeKind.Utc);

        var exception = Assert.Throws<ArgumentException>(() => QRCodePayload.CalendarEvent("M", start, start.AddDays(-1)));

        Assert.Equal("end", exception.ParamName);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(999)]
    public void CalendarEvent_WithoutDurationHasNoEnd(int durationInMilliseconds)
    {
        // DTEND must be later than DTSTART
        var start = new DateTime(2025, 6, 15, 14, 0, 0, DateTimeKind.Utc);

        var payload = QRCodePayload.CalendarEvent("M", start, start.AddMilliseconds(durationInMilliseconds));

        Assert.Equal("BEGIN:VEVENT\r\nSUMMARY:M\r\nDTSTART:20250615T140000Z\r\nEND:VEVENT", payload);
    }

    [Fact]
    public void CalendarEvent_ThrowsWhenSummaryIsNull()
    {
        Assert.Throws<ArgumentNullException>(() => QRCodePayload.CalendarEvent(
            null!,
            new DateTime(2025, 1, 1, 9, 0, 0, DateTimeKind.Utc),
            new DateTime(2025, 1, 1, 10, 0, 0, DateTimeKind.Utc)));
    }

    [Fact]
    public void MeCard_FullContact_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.MeCard("Doe", "John",
            phone: "+1234567890", email: "john@example.com",
            organization: "ACME", url: "https://example.com",
            address: "123 Main St", note: "A friend");

        Assert.Equal("MECARD:N:Doe,John;TEL:+1234567890;EMAIL:john@example.com;ORG:ACME;URL:https\\://example.com;ADR:123 Main St;NOTE:A friend;;", payload);
    }

    [Fact]
    public void MeCard_MinimalContact_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.MeCard("Doe");

        Assert.Equal("MECARD:N:Doe;;", payload);
    }

    [Fact]
    public void MeCard_SpecialCharactersEscaped()
    {
        var payload = QRCodePayload.MeCard("O;Brien", "John");

        Assert.Equal("""MECARD:N:O\;Brien,John;;""", payload);
    }

    [Fact]
    public void MeCard_ThrowsWhenLastNameIsNull()
    {
        Assert.Throws<ArgumentNullException>(() => QRCodePayload.MeCard(null!));
    }

    [Fact]
    public void OneTimePassword_Totp_Default_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.OneTimePassword(
            OneTimePasswordType.Totp,
            "JBSWY3DPEHPK3PXP",
            "user@example.com",
            issuer: "GitHub");

        Assert.Equal("otpauth://totp/GitHub:user%40example.com?secret=JBSWY3DPEHPK3PXP&issuer=GitHub", payload);
    }

    [Fact]
    public void OneTimePassword_Totp_CustomOptions_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.OneTimePassword(
            OneTimePasswordType.Totp,
            "JBSWY3DPEHPK3PXP",
            "user@example.com",
            issuer: "MyApp",
            algorithm: OneTimePasswordAlgorithm.SHA256,
            digits: 8,
            period: 60);

        Assert.Equal("otpauth://totp/MyApp:user%40example.com?secret=JBSWY3DPEHPK3PXP&issuer=MyApp&algorithm=SHA256&digits=8&period=60", payload);
    }

    [Fact]
    public void OneTimePassword_Hotp_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.OneTimePassword(
            OneTimePasswordType.Hotp,
            "JBSWY3DPEHPK3PXP",
            "user@example.com",
            issuer: "Service",
            counter: 42);

        Assert.Equal("otpauth://hotp/Service:user%40example.com?secret=JBSWY3DPEHPK3PXP&issuer=Service&counter=42", payload);
    }

    [Fact]
    public void OneTimePassword_NoIssuer_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.OneTimePassword(
            OneTimePasswordType.Totp,
            "JBSWY3DPEHPK3PXP",
            "user@example.com");

        Assert.Equal("otpauth://totp/user%40example.com?secret=JBSWY3DPEHPK3PXP", payload);
    }

    [Fact]
    public void OneTimePassword_Hotp_CounterZero_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.OneTimePassword(OneTimePasswordType.Hotp, "JBSWY3DPEHPK3PXP", "test", counter: 0);

        Assert.Equal("otpauth://hotp/test?secret=JBSWY3DPEHPK3PXP&counter=0", payload);
    }

    [Fact]
    public void OneTimePassword_Hotp_ThrowsWhenCounterIsMissing()
    {
        var exception = Assert.Throws<ArgumentException>(() => QRCodePayload.OneTimePassword(OneTimePasswordType.Hotp, "JBSWY3DPEHPK3PXP", "test"));

        Assert.Equal("counter", exception.ParamName);
    }

    [Fact]
    public void OneTimePassword_Hotp_ThrowsWhenCounterIsNegative()
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => QRCodePayload.OneTimePassword(OneTimePasswordType.Hotp, "JBSWY3DPEHPK3PXP", "test", counter: -1));

        Assert.Equal("counter", exception.ParamName);
    }

    [Fact]
    public void OneTimePassword_Hotp_IgnoresPeriod()
    {
        var payload = QRCodePayload.OneTimePassword(OneTimePasswordType.Hotp, "JBSWY3DPEHPK3PXP", "test", period: 0, counter: 1);

        Assert.Equal("otpauth://hotp/test?secret=JBSWY3DPEHPK3PXP&counter=1", payload);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-30)]
    public void OneTimePassword_Totp_ThrowsWhenPeriodIsNotPositive(int period)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => QRCodePayload.OneTimePassword(OneTimePasswordType.Totp, "JBSWY3DPEHPK3PXP", "test", period: period));

        Assert.Equal("period", exception.ParamName);
    }

    [Fact]
    public void OneTimePassword_Totp_IgnoresNegativeCounter()
    {
        var payload = QRCodePayload.OneTimePassword(OneTimePasswordType.Totp, "JBSWY3DPEHPK3PXP", "test", counter: -1);

        Assert.Equal("otpauth://totp/test?secret=JBSWY3DPEHPK3PXP", payload);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-6)]
    [InlineData(5)]
    [InlineData(9)]
    [InlineData(10)]
    public void OneTimePassword_ThrowsWhenDigitsAreNotSupported(int digits)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => QRCodePayload.OneTimePassword(OneTimePasswordType.Totp, "JBSWY3DPEHPK3PXP", "test", digits: digits));

        Assert.Equal("digits", exception.ParamName);
    }

    [Theory]
    [InlineData(6, "otpauth://totp/test?secret=JBSWY3DPEHPK3PXP")]
    [InlineData(7, "otpauth://totp/test?secret=JBSWY3DPEHPK3PXP&digits=7")]
    [InlineData(8, "otpauth://totp/test?secret=JBSWY3DPEHPK3PXP&digits=8")]
    public void OneTimePassword_SupportedDigits_ProducesExpectedPayload(int digits, string expected)
    {
        var payload = QRCodePayload.OneTimePassword(OneTimePasswordType.Totp, "JBSWY3DPEHPK3PXP", "test", digits: digits);

        Assert.Equal(expected, payload);
    }

    [Theory]
    [InlineData("MZXW6YQ=", "MZXW6YQ")]
    [InlineData("jbsw y3dp ehpk 3pxp", "jbswy3dpehpk3pxp")]
    [InlineData("JBSW Y3DP == ", "JBSWY3DP")]
    public void OneTimePassword_RemovesTheSpacesAndThePaddingOfTheSecret(string secret, string expected)
    {
        Assert.Equal("otpauth://totp/bob?secret=" + expected, QRCodePayload.OneTimePassword(OneTimePasswordType.Totp, secret, "bob"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("====")]
    [InlineData("not base32! 0189")]
    [InlineData("JBSWY3D0")]
    [InlineData("JBSW=Y3D")]
    [InlineData("JBSW-Y3DP")]
    [InlineData("JBSWY3D\u00C9")]
    public void OneTimePassword_ThrowsWhenSecretIsNotBase32(string secret)
    {
        var exception = Assert.Throws<ArgumentException>(() => QRCodePayload.OneTimePassword(OneTimePasswordType.Totp, secret, "bob"));

        Assert.Equal("secret", exception.ParamName);
    }

    [Theory]
    [InlineData("urn:bob", null, "accountName")]
    [InlineData("bob", "My:App", "issuer")]
    public void OneTimePassword_ThrowsWhenANameContainsAColon(string accountName, string? issuer, string parameterName)
    {
        var exception = Assert.Throws<ArgumentException>(() => QRCodePayload.OneTimePassword(OneTimePasswordType.Totp, "JBSWY3DPEHPK3PXP", accountName, issuer));

        Assert.Equal(parameterName, exception.ParamName);
    }

    [Fact]
    public void OneTimePassword_ThrowsWhenSecretIsNull()
    {
        Assert.Throws<ArgumentNullException>(() => QRCodePayload.OneTimePassword(
            OneTimePasswordType.Totp, null!, "user@example.com"));
    }

    [Fact]
    public void OneTimePassword_ThrowsWhenAccountNameIsNull()
    {
        Assert.Throws<ArgumentNullException>(() => QRCodePayload.OneTimePassword(
            OneTimePasswordType.Totp, "JBSWY3DPEHPK3PXP", null!));
    }

    [Fact]
    public void Bitcoin_AddressOnly_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.Bitcoin("1A1zP1eP5QGefi2DMPTfTL5SLmv7DivfNa");

        Assert.Equal("bitcoin:1A1zP1eP5QGefi2DMPTfTL5SLmv7DivfNa", payload);
    }

    [Fact]
    public void Bitcoin_WithAmount_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.Bitcoin("1A1zP1eP5QGefi2DMPTfTL5SLmv7DivfNa", amount: 0.05m);

        Assert.Equal("bitcoin:1A1zP1eP5QGefi2DMPTfTL5SLmv7DivfNa?amount=0.05", payload);
    }

    [Fact]
    public void Bitcoin_Full_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.Bitcoin("1A1zP1eP5QGefi2DMPTfTL5SLmv7DivfNa",
            amount: 1.5m, label: "Donation", message: "Thanks!");

        Assert.Equal("bitcoin:1A1zP1eP5QGefi2DMPTfTL5SLmv7DivfNa?amount=1.5&label=Donation&message=Thanks%21", payload);
    }

    public static TheoryData<decimal, string> BitcoinAmounts() => new()
    {
        { 0m, "0" },
        { -0.0m, "0" },
        { 0.00000001m, "0.00000001" },
        { 1.50m, "1.5" },
        { 1.0000000000m, "1" },
        { 21000000m, "21000000" },
        { 20999999.97690000m, "20999999.9769" },
    };

    [Theory]
    [MemberData(nameof(BitcoinAmounts))]
    public void Bitcoin_WritesTheAmountWithAtMostEightDecimals(decimal amount, string expected)
    {
        Assert.Equal("bitcoin:1A1z?amount=" + expected, QRCodePayload.Bitcoin("1A1z", amount));
    }

    public static TheoryData<decimal> InvalidBitcoinAmounts() => [-5m, -0.00000001m, 0.000000001m, 1.000000015m];

    [Theory]
    [MemberData(nameof(InvalidBitcoinAmounts))]
    public void Bitcoin_ThrowsWhenAmountIsNegativeOrHasAFractionOfASatoshi(decimal amount)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => QRCodePayload.Bitcoin("1A1z", amount));

        Assert.Equal("amount", exception.ParamName);
    }

    [Fact]
    public void Bitcoin_ThrowsWhenAddressIsNull()
    {
        Assert.Throws<ArgumentNullException>(() => QRCodePayload.Bitcoin(null!));
    }

    [Fact]
    public void SepaPayment_Full_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.SepaPayment(
            "Red Cross",
            "DE89370400440532013000",
            12.50m,
            bic: "COBADEFFXXX",
            remittanceText: "Donation");

        Assert.Equal("BCD\n002\n1\nSCT\nCOBADEFFXXX\nRed Cross\nDE89370400440532013000\nEUR12.50\n\n\nDonation", payload);
    }

    [Fact]
    public void SepaPayment_Minimal_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.SepaPayment(
            "John Doe",
            "NL91ABNA0417164300",
            100.00m);

        Assert.Equal("BCD\n002\n1\nSCT\n\nJohn Doe\nNL91ABNA0417164300\nEUR100.00", payload);
    }

    [Fact]
    public void SepaPayment_WithReference_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.SepaPayment(
            "Company",
            "DE89370400440532013000",
            50.00m,
            remittanceReference: "RF18539007547034");

        Assert.Equal("BCD\n002\n1\nSCT\n\nCompany\nDE89370400440532013000\nEUR50.00\n\nRF18539007547034", payload);
    }

    [Fact]
    public void SepaPayment_ThrowsWhenBothRemittanceFieldsSet()
    {
        Assert.Throws<ArgumentException>(() => QRCodePayload.SepaPayment(
            "Name", "DE89370400440532013000", 10m,
            remittanceReference: "RF18", remittanceText: "Text"));
    }

    [Fact]
    public void SepaPayment_ThrowsWhenBeneficiaryNameIsNull()
    {
        Assert.Throws<ArgumentNullException>(() => QRCodePayload.SepaPayment(null!, "IBAN", 10m));
    }

    [Fact]
    public void SepaPayment_ThrowsWhenIbanIsNull()
    {
        Assert.Throws<ArgumentNullException>(() => QRCodePayload.SepaPayment("Name", null!, 10m));
    }

    [Theory]
    [InlineData("Bob\nDE00ATTACKERIBAN0000\nEUR999.00")]
    [InlineData("Bob\rDE00ATTACKERIBAN0000")]
    [InlineData("Bob\r\nDE00ATTACKERIBAN0000")]
    public void SepaPayment_ThrowsWhenBeneficiaryNameContainsANewLine(string beneficiaryName)
    {
        // EPC069-12 is positional: a new line in one element shifts every later element down,
        // which lets a caller-supplied name replace the IBAN the payer sends money to.
        Assert.Throws<ArgumentException>(() => QRCodePayload.SepaPayment(beneficiaryName, "DE89370400440532013000", 10m));
    }

    [Fact]
    public void SepaPayment_ThrowsWhenIbanContainsANewLine()
    {
        Assert.Throws<ArgumentException>(() => QRCodePayload.SepaPayment("Name", "DE89370400440532013000\nEUR999.00", 10m));
    }

    [Theory]
    [InlineData("DE89 3704 0044 0532 0130 00", null, "\nExample\nDE89370400440532013000")]
    [InlineData("MT84 MALT 0110 0001 2345 MTLC AST0 01S", null, "\nExample\nMT84MALT011000012345MTLCAST001S")]
    [InlineData("de89\u00A03704 0044 0532 0130 00 ", "coba de ff xxx", "COBADEFFXXX\nExample\nDE89370400440532013000")]
    [InlineData("DE89370400440532013000", "", "\nExample\nDE89370400440532013000")]
    public void SepaPayment_WritesTheElectronicFormatOfTheIdentifiers(string iban, string? bic, string expected)
    {
        Assert.Equal("BCD\n002\n1\nSCT\n" + expected + "\nEUR1.00", QRCodePayload.SepaPayment("Example", iban, 1m, bic));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("hello")]
    [InlineData("DE89")]
    [InlineData("8989370400440532013000")]
    [InlineData("DEXX370400440532013000")]
    [InlineData("DE89-3704-0044-0532-0130-00")]
    [InlineData("DE8937040044053201300\u00C9")]
    [InlineData("DE893704004405320130003704004405320")]
    [InlineData("\u017FE3550000000054910000003")] // The upper case of U+017F is an ASCII 'S'
    [InlineData("MT84MALT011000012345MTLCA\u017FT001S")]
    public void SepaPayment_ThrowsWhenIbanDoesNotHaveTheShapeOfAnIban(string iban)
    {
        var exception = Assert.Throws<ArgumentException>(() => QRCodePayload.SepaPayment("Name", iban, 1m));

        Assert.Equal("iban", exception.ParamName);
    }

    [Theory]
    [InlineData("?")]
    [InlineData("COBADEF")]
    [InlineData("COBADEFFXX")]
    [InlineData("COBADEF?")]
    [InlineData("E\u017F\u017FESESS")]
    public void SepaPayment_ThrowsWhenBicDoesNotHaveTheShapeOfABic(string bic)
    {
        var exception = Assert.Throws<ArgumentException>(() => QRCodePayload.SepaPayment("Name", "DE89370400440532013000", 1m, bic));

        Assert.Equal("bic", exception.ParamName);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void SepaPayment_ThrowsWhenBeneficiaryNameIsEmpty(string beneficiaryName)
    {
        var exception = Assert.Throws<ArgumentException>(() => QRCodePayload.SepaPayment(beneficiaryName, "DE89370400440532013000", 1m));

        Assert.Equal("beneficiaryName", exception.ParamName);
    }

    [Fact]
    public void SepaPayment_ThrowsWhenBicContainsANewLine()
    {
        Assert.Throws<ArgumentException>(() => QRCodePayload.SepaPayment("Name", "DE89370400440532013000", 10m, bic: "COBA\nDEFF"));
    }

    [Fact]
    public void SepaPayment_ThrowsWhenRemittanceTextContainsANewLine()
    {
        Assert.Throws<ArgumentException>(() => QRCodePayload.SepaPayment("Name", "DE89370400440532013000", 10m, remittanceText: "Invoice\n1"));
    }

    [Fact]
    public void SepaPayment_ThrowsWhenInformationContainsANewLine()
    {
        Assert.Throws<ArgumentException>(() => QRCodePayload.SepaPayment("Name", "DE89370400440532013000", 10m, information: "Thanks\nBye"));
    }

    [Fact]
    public void SepaPayment_ThrowsWhenBeneficiaryNameIsTooLong()
    {
        Assert.Throws<ArgumentException>(() => QRCodePayload.SepaPayment(new string('a', 71), "DE89370400440532013000", 10m));
    }

    [Fact]
    public void SepaPayment_ThrowsWhenRemittanceTextIsTooLong()
    {
        Assert.Throws<ArgumentException>(() => QRCodePayload.SepaPayment("Name", "DE89370400440532013000", 10m, remittanceText: new string('a', 141)));
    }

    public static TheoryData<decimal> SepaPaymentOutOfRangeAmounts() => [0m, -1m, 0.009m, 1000000000m];

    [Theory]
    [MemberData(nameof(SepaPaymentOutOfRangeAmounts))]
    public void SepaPayment_ThrowsWhenAmountIsOutOfRange(decimal amount)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => QRCodePayload.SepaPayment("Name", "DE89370400440532013000", amount));
    }

    [Theory]
    [InlineData(0.015)]
    [InlineData(10.001)]
    [InlineData(0.011)]
    [InlineData(123.456)]
    public void SepaPayment_ThrowsWhenAmountHasFractionalCents(double amount)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => QRCodePayload.SepaPayment("Name", "DE89370400440532013000", (decimal)amount));

        Assert.Equal("amount", exception.ParamName);
    }

    public static TheoryData<decimal, string> SepaPaymentExactCentAmounts() => new()
    {
        { 0.01m, "EUR0.01" },
        { 10m, "EUR10.00" },
        { 10.000m, "EUR10.00" },
        { 10.5m, "EUR10.50" },
        { 0.0100m, "EUR0.01" },
        { 999999999.99m, "EUR999999999.99" },
    };

    [Theory]
    [MemberData(nameof(SepaPaymentExactCentAmounts))]
    public void SepaPayment_AcceptsAmountsInWholeCents(decimal amount, string expected)
    {
        var payload = QRCodePayload.SepaPayment("Name", "DE89370400440532013000", amount);

        Assert.Equal("BCD\n002\n1\nSCT\n\nName\nDE89370400440532013000\n" + expected, payload);
    }

    [Fact]
    public void SepaPayment_KeepsInteriorEmptyElements()
    {
        var payload = QRCodePayload.SepaPayment("Name", "DE89370400440532013000", 10m, remittanceText: "Invoice 1", information: "Thanks");

        Assert.Equal("BCD\n002\n1\nSCT\n\nName\nDE89370400440532013000\nEUR10.00\n\n\nInvoice 1\nThanks", payload);
    }

    [Fact]
    public void SepaPayment_EmptyTrailingValuesAreNotFollowedBySeparators()
    {
        var payload = QRCodePayload.SepaPayment("Name", "DE89370400440532013000", 10m, remittanceReference: "RF18539007547034", information: "");

        Assert.Equal("BCD\n002\n1\nSCT\n\nName\nDE89370400440532013000\nEUR10.00\n\nRF18539007547034", payload);
    }

    [Fact]
    public void SepaPayment_AcceptsPayloadOf331Bytes()
    {
        // 70 two-byte characters fit the 70-character limit of the name but take 140 bytes.
        var payload = QRCodePayload.SepaPayment(new string('é', 70), "DE89370400440532013000", 1000m, remittanceText: new string('é', 69) + "a");

        Assert.Equal("BCD\n002\n1\nSCT\n\n" + new string('é', 70) + "\nDE89370400440532013000\nEUR1000.00\n\n\n" + new string('é', 69) + "a", payload);
        Assert.Equal(331, Encoding.UTF8.GetByteCount(payload));

        // EPC069-12 requires version 13 at most with error correction level M
        var qrCode = QRCode.Create(payload);
        Assert.Equal(ErrorCorrectionLevel.M, qrCode.ErrorCorrectionLevel);
        Assert.True(qrCode.Version <= 13);
    }

    [Fact]
    public void SepaPayment_ThrowsWhenPayloadExceeds331Bytes()
    {
        // One more byte than the 331-byte case: the last character of the text takes 2 bytes instead of 1
        Assert.Throws<ArgumentException>(() => QRCodePayload.SepaPayment(new string('é', 70), "DE89370400440532013000", 1000m, remittanceText: new string('é', 70)));
    }

    [Fact]
    public void SepaPayment_ThrowsWhenMultibyteFieldsExceedThePayloadLimit()
    {
        Assert.Throws<ArgumentException>(() => QRCodePayload.SepaPayment(
            new string('é', 70), "DE89370400440532013000", 10m,
            remittanceText: new string('é', 140),
            information: new string('é', 70)));
    }

    [Fact]
    public void SepaPayment_UsesLineFeedRegardlessOfPlatform()
    {
        var payload = QRCodePayload.SepaPayment("Name", "DE89370400440532013000", 10m, information: "Info");

        Assert.DoesNotContain('\r', payload);
        Assert.Equal(11, payload.Count(c => c == '\n'));
    }

    // Edge cases for encoding and special characters

    [Fact]
    public void Email_SpecialCharactersInSubjectAreEncoded()
    {
        var payload = QRCodePayload.Email("test@example.com", subject: "Hello & World", body: "a=b&c=d");

        Assert.Equal("mailto:test@example.com?subject=Hello%20%26%20World&body=a%3Db%26c%3Dd", payload);
    }

    [Fact]
    public void VCard_WithAddress_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.VCard("Doe", address: "123 Main St");

        Assert.Equal("""
            BEGIN:VCARD
            VERSION:3.0
            N:Doe;;;;
            FN:Doe
            ADR:;;123 Main St;;;;
            END:VCARD
            """, payload, ignoreLineEndingDifferences: true);
    }

    [Fact]
    public void Wifi_CommaInSsid()
    {
        var payload = QRCodePayload.Wifi("Net,Work", "pass");

        Assert.Equal("""WIFI:T:WPA;S:Net\,Work;P:pass;;""", payload);
    }

    [Fact]
    public void MeCard_WithUrl_ColonEscaped()
    {
        var payload = QRCodePayload.MeCard("Doe", url: "https://example.com");

        Assert.Equal("""MECARD:N:Doe;URL:https\://example.com;;""", payload);
    }

    [Fact]
    public void OneTimePassword_SHA512_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.OneTimePassword(
            OneTimePasswordType.Totp,
            "JBSWY3DPEHPK3PXP",
            "user@example.com",
            algorithm: OneTimePasswordAlgorithm.SHA512);

        Assert.Equal("otpauth://totp/user%40example.com?secret=JBSWY3DPEHPK3PXP&algorithm=SHA512", payload);
    }

    [Fact]
    public void Bitcoin_LabelWithSpaces_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.Bitcoin("1A1zP1eP5QGefi2DMPTfTL5SLmv7DivfNa", label: "My Wallet");

        Assert.Equal("bitcoin:1A1zP1eP5QGefi2DMPTfTL5SLmv7DivfNa?label=My%20Wallet", payload);
    }

    [Fact]
    public void Bitcoin_MessageOnly_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.Bitcoin("1A1zP1eP5QGefi2DMPTfTL5SLmv7DivfNa", message: "Thanks");

        Assert.Equal("bitcoin:1A1zP1eP5QGefi2DMPTfTL5SLmv7DivfNa?message=Thanks", payload);
    }

    [Fact]
    public void SepaPayment_WithInformation_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.SepaPayment("Doe", "DE89370400440532013000", 25.00m, information: "Thank you");

        Assert.Equal("BCD\n002\n1\nSCT\n\nDoe\nDE89370400440532013000\nEUR25.00\n\n\n\nThank you", payload);
    }

    [Fact]
    public void Geolocation_WholeNumbers()
    {
        var payload = QRCodePayload.Geolocation(0, 0);

        Assert.Equal("geo:0,0", payload);
    }

    [Fact]
    public void CalendarEvent_WithDescription_ProducesExpectedPayload()
    {
        var payload = QRCodePayload.CalendarEvent(
            "Review",
            new DateTime(2025, 3, 1, 10, 0, 0, DateTimeKind.Utc),
            new DateTime(2025, 3, 1, 11, 0, 0, DateTimeKind.Utc),
            description: "Quarterly review");

        Assert.Equal(
            "BEGIN:VEVENT\r\nSUMMARY:Review\r\nDTSTART:20250301T100000Z\r\nDTEND:20250301T110000Z\r\n" +
            "DESCRIPTION:Quarterly review\r\nEND:VEVENT", payload);
    }
}
