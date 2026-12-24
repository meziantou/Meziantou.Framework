using System.Buffers;

namespace Meziantou.Framework.Barcodes;

/// <summary>
/// Provides methods to create QR code payload strings for common content types.
/// </summary>
public static class QRCodePayload
{
    private static readonly SearchValues<char> HexadecimalDigits = SearchValues.Create("0123456789ABCDEFabcdef");
    private static readonly SearchValues<char> Base32Characters = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz234567");

    /// <summary>
    /// Creates a WiFi network configuration payload.
    /// </summary>
    /// <param name="ssid">The network SSID.</param>
    /// <param name="password">The network password. Can be null for open networks.</param>
    /// <param name="authentication">The authentication type.</param>
    /// <param name="hidden">Whether the network is hidden.</param>
    /// <returns>A string formatted as a WiFi QR code payload.</returns>
    /// <remarks>
    /// The name and the password are written without quotes. Some readers take a value made only of hexadecimal digits, such as
    /// <c>CAFE</c>, for the bytes that the digits represent: see <see cref="Wifi(string, string?, WifiAuthentication, bool, bool)"/>.
    /// </remarks>
    public static string Wifi(string ssid, string? password = null, WifiAuthentication authentication = WifiAuthentication.WPA, bool hidden = false)
        => Wifi(ssid, password, authentication, hidden, quoteHexadecimalText: false);

    /// <summary>
    /// Creates a WiFi network configuration payload, and chooses how to write a name or a password that looks like hexadecimal.
    /// </summary>
    /// <param name="ssid">The network SSID.</param>
    /// <param name="password">The network password. Can be null for open networks.</param>
    /// <param name="authentication">The authentication type.</param>
    /// <param name="hidden">Whether the network is hidden.</param>
    /// <param name="quoteHexadecimalText">
    /// <see langword="true"/> to enclose in double quotes the name and the password that are made only of hexadecimal digits, so that
    /// the readers that decode hexadecimal values take them for text and not for bytes. Other readers may take the quotes for a part
    /// of the value. A password that has the length of a hexadecimal key (64 digits for WPA; 10, 26 or 58
    /// digits for WEP) is such a key, and is never quoted.
    /// </param>
    /// <returns>A string formatted as a WiFi QR code payload.</returns>
    public static string Wifi(string ssid, string? password, WifiAuthentication authentication, bool hidden, bool quoteHexadecimalText)
    {
        ArgumentNullException.ThrowIfNull(ssid);

        var sb = new StringBuilder();
        sb.Append("WIFI:");
        sb.Append("T:");
        sb.Append(authentication switch
        {
            WifiAuthentication.None => "nopass",
            WifiAuthentication.WEP => "WEP",
            WifiAuthentication.WPA => "WPA",
            _ => throw new ArgumentOutOfRangeException(nameof(authentication), authentication, "Unsupported authentication type."),
        });
        sb.Append(";S:");
        AppendWifiValue(sb, ssid, quote: quoteHexadecimalText && IsHexadecimal(ssid));
        sb.Append(';');
        if (password is not null)
        {
            sb.Append("P:");
            AppendWifiValue(sb, password, quote: quoteHexadecimalText && IsHexadecimal(password) && !IsWifiHexadecimalKeyLength(password.Length, authentication));
            sb.Append(';');
        }

        if (hidden)
        {
            sb.Append("H:true;");
        }

        sb.Append(';');
        return sb.ToString();
    }

    /// <summary>
    /// Creates a vCard 3.0 contact payload.
    /// </summary>
    /// <param name="lastName">The contact's last name.</param>
    /// <param name="firstName">The contact's first name.</param>
    /// <param name="phone">The contact's phone number.</param>
    /// <param name="email">The contact's email address.</param>
    /// <param name="organization">The contact's organization.</param>
    /// <param name="title">The contact's title.</param>
    /// <param name="url">The contact's website URL.</param>
    /// <param name="address">The contact's address.</param>
    /// <returns>A string formatted as a vCard 3.0 payload.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054:URI-like parameters should not be strings", Justification = "The URL is embedded as a string in the vCard payload")]
    public static string VCard(string lastName, string? firstName = null, string? phone = null, string? email = null, string? organization = null, string? title = null, string? url = null, string? address = null)
    {
        ArgumentNullException.ThrowIfNull(lastName);

        var sb = new StringBuilder();
        sb.Append("BEGIN:VCARD").Append(CrLf);
        sb.Append("VERSION:3.0").Append(CrLf);
        sb.Append("N:");
        AppendVCardEscaped(sb, lastName);
        sb.Append(';');
        AppendVCardEscaped(sb, firstName);
        sb.Append(";;;").Append(CrLf);

        sb.Append("FN:");
        if (firstName is not null)
        {
            AppendVCardEscaped(sb, firstName);
            sb.Append(' ');
        }

        AppendVCardEscaped(sb, lastName);
        sb.Append(CrLf);

        AppendVCardProperty(sb, "TEL:", phone);
        AppendVCardProperty(sb, "EMAIL:", email);
        AppendVCardProperty(sb, "ORG:", organization);
        AppendVCardProperty(sb, "TITLE:", title);
        if (url is not null)
        {
            sb.Append("URL:");
            AppendVCardUri(sb, url);
            sb.Append(CrLf);
        }

        if (address is not null)
        {
            sb.Append("ADR:;;");
            AppendVCardEscaped(sb, address);
            sb.Append(";;;;").Append(CrLf);
        }

        sb.Append("END:VCARD");
        return sb.ToString();
    }

    /// <summary>
    /// Creates an email (mailto:) payload.
    /// </summary>
    /// <param name="address">The email address.</param>
    /// <param name="subject">The email subject.</param>
    /// <param name="body">The email body. Every line ending (CRLF, CR or LF) is written as CRLF, as RFC 6068 requires.</param>
    /// <returns>A string formatted as a mailto URI.</returns>
    public static string Email(string address, string? subject = null, string? body = null)
    {
        ArgumentNullException.ThrowIfNull(address);

        var sb = new StringBuilder();
        sb.Append("mailto:");
        sb.Append(EscapeMailAddress(address));

        if (subject is not null || body is not null)
        {
            var separator = '?';
            if (subject is not null)
            {
                sb.Append(separator);
                sb.Append("subject=");
                sb.Append(Uri.EscapeDataString(subject));
                separator = '&';
            }

            if (body is not null)
            {
                sb.Append(separator);
                sb.Append("body=");
                sb.Append(Uri.EscapeDataString(NormalizeLineEndings(body)));
            }
        }

        return sb.ToString();
    }

    private static string NormalizeLineEndings(string value) => value
        .Replace(CrLf, "\n", StringComparison.Ordinal)
        .Replace('\r', '\n')
        .Replace("\n", CrLf, StringComparison.Ordinal);

    /// <summary>
    /// Creates a phone number (tel:) payload.
    /// </summary>
    /// <param name="number">The phone number. Its spaces are removed, and its other visual separators (<c>-</c>, <c>.</c>, <c>(</c> and <c>)</c>) are kept, as RFC 3966 allows them.</param>
    /// <returns>A string formatted as a tel URI.</returns>
    public static string Phone(string number)
    {
        ArgumentNullException.ThrowIfNull(number);

        // RFC 3966 allows these characters as they are, but not '#', which starts the fragment of a URI
        return "tel:" + FormatPhoneNumber(number, literalCharacters: "-.()*", removedCharacters: "");
    }

    /// <summary>
    /// Creates an SMS payload.
    /// </summary>
    /// <param name="number">The phone number. Its spaces and its visual separators (<c>-</c>, <c>.</c>, <c>(</c> and <c>)</c>) are removed.</param>
    /// <param name="message">The message text.</param>
    /// <returns>A string formatted as an SMS payload.</returns>
    public static string Sms(string number, string? message = null)
    {
        ArgumentNullException.ThrowIfNull(number);

        // The readers take the text between the colons for the number, without decoding it, so a number that has only the
        // characters of a phone number is written without any escape. The other characters are escaped because a ':' would
        // shift the recipient/message split. The message is the trailing free text, so it needs no escaping.
        var payload = "smsto:" + FormatPhoneNumber(number, literalCharacters: "*#", removedCharacters: "-.()");
        if (message is not null)
        {
            payload += ":" + message;
        }

        return payload;
    }

    /// <summary>
    /// Percent-encodes a mail address, keeping the <c>@</c> readable.
    /// </summary>
    /// <remarks>
    /// The optional parameters were already escaped, but the address was not, so a '?' in it
    /// started the query string early and let the caller-supplied address inject its own
    /// parameters - <c>Email("a@b.com?bcc=c@d.com", "Hi")</c> produced a mailto whose bcc won
    /// and whose intended subject was swallowed into it.
    /// </remarks>
    private static string EscapeMailAddress(string address)
    {
        // An addr-spec has a single '@' between the local part and the domain. Only that one is
        // left readable; any other '@' is not a separator, so it stays encoded.
        var separatorIndex = address.AsSpan().LastIndexOf('@');
        if (separatorIndex < 0)
        {
            return Uri.EscapeDataString(address);
        }

        return Uri.EscapeDataString(address[..separatorIndex]) + "@" + Uri.EscapeDataString(address[(separatorIndex + 1)..]);
    }

    /// <summary>
    /// Writes a phone number without its spaces, and percent-encodes the characters that are not part of a phone number.
    /// </summary>
    private static string FormatPhoneNumber(string number, string literalCharacters, string removedCharacters)
    {
        var sb = new StringBuilder(number.Length);
        foreach (var rune in number.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || (rune.IsAscii && removedCharacters.Contains((char)rune.Value, StringComparison.Ordinal)))
            {
                continue;
            }

            // RFC 3966 allows '+' only as the leading international prefix, so only a leading one is
            // left readable; a '+' anywhere else is not structural and is encoded.
            if (rune.IsAscii && (literalCharacters.Contains((char)rune.Value, StringComparison.Ordinal) || (rune.Value == '+' && sb.Length == 0)))
            {
                sb.Append((char)rune.Value);
            }
            else
            {
                sb.Append(Uri.EscapeDataString(rune.ToString()));
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// Creates a geolocation payload.
    /// </summary>
    /// <param name="latitude">The latitude in decimal degrees (WGS-84), from -90 to 90.</param>
    /// <param name="longitude">The longitude in decimal degrees (WGS-84), from -180 to 180.</param>
    /// <returns>A string formatted as a geo URI (RFC 5870).</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="latitude"/> is not between -90 and 90, or <paramref name="longitude"/> is not between -180 and 180. NaN and infinite values are out of range.</exception>
    public static string Geolocation(double latitude, double longitude)
    {
        // The negated patterns also reject NaN
        if (latitude is not (>= -90 and <= 90))
        {
            throw new ArgumentOutOfRangeException(nameof(latitude), latitude, "The latitude must be between -90 and 90.");
        }

        if (longitude is not (>= -180 and <= 180))
        {
            throw new ArgumentOutOfRangeException(nameof(longitude), longitude, "The longitude must be between -180 and 180.");
        }

        return "geo:" + FormatCoordinate(latitude) + "," + FormatCoordinate(longitude);
    }

    /// <summary>
    /// Formats a coordinate as RFC 5870 requires: digits and an optional decimal point, without an exponent.
    /// </summary>
    /// <remarks>
    /// The shortest text that round-trips goes through <see cref="decimal"/>, as a direct conversion keeps only 15
    /// significant digits. A decimal has at most 28 decimal places, far below any meaningful distance, so the
    /// coordinate stays short even for the smallest values of <see cref="double"/>.
    /// </remarks>
    private static string FormatCoordinate(double value)
    {
        var number = decimal.Parse(value.ToString("R", CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
        if (number == 0m)
        {
            // Negative zero, or a value too small for a decimal
            return "0";
        }

        return number.ToString("0.############################", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Creates a calendar event (VEVENT) payload.
    /// </summary>
    /// <param name="summary">The event summary/title.</param>
    /// <param name="start">The start date and time in UTC. A value of kind <see cref="DateTimeKind.Unspecified"/> is in UTC, and one of kind <see cref="DateTimeKind.Local"/> is converted to UTC.</param>
    /// <param name="end">The end date and time, with the same rules as <paramref name="start"/>. An event that ends in the second it starts is written without an end.</param>
    /// <param name="location">The event location.</param>
    /// <param name="description">The event description.</param>
    /// <returns>A string formatted as an iCalendar VEVENT.</returns>
    /// <exception cref="ArgumentException"><paramref name="end"/> is before <paramref name="start"/>.</exception>
    public static string CalendarEvent(string summary, DateTime start, DateTime end, string? location = null, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(summary);

        start = ToUtc(start);
        end = ToUtc(end);
        if (end < start)
        {
            throw new ArgumentException("The end of an event cannot be before its start.", nameof(end));
        }

        var startText = start.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture);
        var endText = end.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture);

        var sb = new StringBuilder();
        sb.Append("BEGIN:VEVENT").Append(CrLf);
        AppendVCardProperty(sb, "SUMMARY:", summary);
        sb.Append("DTSTART:").Append(startText).Append(CrLf);

        // DTEND must be later than DTSTART (RFC 5545 section 3.8.2.2). Without it, the event ends when it starts (section 3.6.1).
        if (endText != startText)
        {
            sb.Append("DTEND:").Append(endText).Append(CrLf);
        }

        AppendVCardProperty(sb, "LOCATION:", location);
        AppendVCardProperty(sb, "DESCRIPTION:", description);

        sb.Append("END:VEVENT");
        return sb.ToString();

        // ToUniversalTime converts an unspecified kind from the time zone of the machine
        static DateTime ToUtc(DateTime value) => value.Kind is DateTimeKind.Unspecified ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value.ToUniversalTime();
    }

    /// <summary>
    /// vCard 3.0 and iCalendar both require CRLF between content lines (RFC 6350 and RFC 5545),
    /// so the separator is written explicitly instead of through <see cref="StringBuilder.AppendLine()"/>,
    /// whose separator depends on the platform.
    /// </summary>
    private const string CrLf = "\r\n";

    private static void AppendVCardProperty(StringBuilder sb, string name, string? value)
    {
        if (value is null)
        {
            return;
        }

        sb.Append(name);
        AppendVCardEscaped(sb, value);
        sb.Append(CrLf);
    }

    /// <summary>
    /// Escapes a vCard 3.0 / iCalendar text value per RFC 6350 section 3.4 and RFC 5545 section 3.3.11.
    /// </summary>
    /// <remarks>
    /// Without this, a value containing a new line injects arbitrary properties into the card, and
    /// the far more common case of a name or address containing <c>;</c> or <c>,</c> silently
    /// changes which structured component the text lands in.
    /// </remarks>
    private static void AppendVCardEscaped(StringBuilder sb, string? value)
    {
        if (value is null)
        {
            return;
        }

        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            switch (c)
            {
                case '\\':
                    sb.Append("\\\\");
                    break;
                case ';':
                    sb.Append("\\;");
                    break;
                case ',':
                    sb.Append("\\,");
                    break;
                case '\r' when i + 1 < value.Length && value[i + 1] == '\n':
                    // The line feed of the CRLF writes the new line
                    break;
                case '\r' or '\n':
                    sb.Append("\\n");
                    break;
                default:
                    sb.Append(c);
                    break;
            }
        }
    }

    /// <summary>
    /// Appends a vCard 3.0 URI value (RFC 2426 section 3.6.8).
    /// </summary>
    /// <remarks>
    /// A URI value does not use the escapes of a text value: a <c>;</c> or a <c>,</c> is part of the URI. The control
    /// characters, which would inject properties into the card, and the backslash, which some readers drop as an
    /// escape, are not valid in a URI, so they are percent-encoded.
    /// </remarks>
    private static void AppendVCardUri(StringBuilder sb, string value)
    {
        foreach (var c in value)
        {
            if (c == '\\' || char.IsControl(c))
            {
                sb.Append(Uri.EscapeDataString(c.ToString()));
            }
            else
            {
                sb.Append(c);
            }
        }
    }

    /// <summary>
    /// Creates a MeCard contact payload. MeCard is a compact contact format widely supported on Android.
    /// </summary>
    /// <param name="lastName">The contact's last name.</param>
    /// <param name="firstName">The contact's first name.</param>
    /// <param name="phone">The contact's phone number.</param>
    /// <param name="email">The contact's email address.</param>
    /// <param name="organization">The contact's organization.</param>
    /// <param name="url">The contact's website URL.</param>
    /// <param name="address">The contact's address.</param>
    /// <param name="note">A note about the contact.</param>
    /// <returns>A string formatted as a MeCard payload.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1054:URI-like parameters should not be strings", Justification = "The URL is embedded as a string in the MeCard payload")]
    public static string MeCard(string lastName, string? firstName = null, string? phone = null, string? email = null, string? organization = null, string? url = null, string? address = null, string? note = null)
    {
        ArgumentNullException.ThrowIfNull(lastName);

        var sb = new StringBuilder();
        sb.Append("MECARD:N:");
        AppendMeCardEscaped(sb, lastName);
        if (firstName is not null)
        {
            sb.Append(',');
            AppendMeCardEscaped(sb, firstName);
        }

        sb.Append(';');

        if (phone is not null)
        {
            sb.Append("TEL:");
            AppendMeCardEscaped(sb, phone);
            sb.Append(';');
        }

        if (email is not null)
        {
            sb.Append("EMAIL:");
            AppendMeCardEscaped(sb, email);
            sb.Append(';');
        }

        if (organization is not null)
        {
            sb.Append("ORG:");
            AppendMeCardEscaped(sb, organization);
            sb.Append(';');
        }

        if (url is not null)
        {
            sb.Append("URL:");
            AppendMeCardEscaped(sb, url);
            sb.Append(';');
        }

        if (address is not null)
        {
            sb.Append("ADR:");
            AppendMeCardEscaped(sb, address);
            sb.Append(';');
        }

        if (note is not null)
        {
            sb.Append("NOTE:");
            AppendMeCardEscaped(sb, note);
            sb.Append(';');
        }

        sb.Append(';');
        return sb.ToString();
    }

    /// <summary>
    /// Creates an OTP Auth URI for two-factor authentication setup.
    /// Supported by Google Authenticator, Authy, Microsoft Authenticator, and most TOTP/HOTP apps.
    /// </summary>
    /// <param name="type">The OTP type (TOTP or HOTP).</param>
    /// <param name="secret">The base32-encoded shared secret. Its spaces and its padding (<c>=</c>) are removed.</param>
    /// <param name="accountName">The account name (e.g., user email), without a colon.</param>
    /// <param name="issuer">The issuer name (e.g., service name), without a colon.</param>
    /// <param name="algorithm">The hash algorithm. Default is SHA1.</param>
    /// <param name="digits">The number of digits in the OTP code: 6, 7 or 8 (RFC 4226). Default is 6. Google Authenticator documents only 6 and 8.</param>
    /// <param name="period">For TOTP: the time step in seconds, greater than 0. Default is 30. Ignored for HOTP.</param>
    /// <param name="counter">For HOTP: the initial counter value, required and greater than or equal to 0. Ignored for TOTP.</param>
    /// <returns>A string formatted as an otpauth URI.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="digits"/> is not 6, 7 or 8; or <paramref name="period"/> is not positive for TOTP; or <paramref name="counter"/> is negative for HOTP.</exception>
    /// <exception cref="ArgumentException"><paramref name="secret"/> is empty or is not in base32; or <paramref name="accountName"/> or <paramref name="issuer"/> contains a colon; or <paramref name="counter"/> is <see langword="null"/> for HOTP.</exception>
    public static string OneTimePassword(OneTimePasswordType type, string secret, string accountName, string? issuer = null, OneTimePasswordAlgorithm algorithm = OneTimePasswordAlgorithm.SHA1, int digits = 6, int period = 30, long? counter = null)
    {
        ArgumentNullException.ThrowIfNull(secret);
        ArgumentNullException.ThrowIfNull(accountName);

        // An authenticator cannot provision a URI with these values, so they are rejected rather
        // than emitted. See https://github.com/google/google-authenticator/wiki/Key-Uri-Format
        secret = RemoveWhiteSpaces(secret).TrimEnd('=');
        if (secret.Length == 0 || secret.AsSpan().ContainsAnyExcept(Base32Characters))
        {
            // The value is a secret, so the message does not contain it
            throw new ArgumentException("The secret must be a non-empty base32 value (letters A to Z and digits 2 to 7).", nameof(secret));
        }

        // The colon, even when it is percent-encoded, separates the issuer from the account name
        ThrowIfContainsColon(accountName, nameof(accountName));
        ThrowIfContainsColon(issuer, nameof(issuer));

        if (digits is < 6 or > 8)
        {
            throw new ArgumentOutOfRangeException(nameof(digits), digits, "The number of digits must be 6, 7 or 8.");
        }

        if (type == OneTimePasswordType.Totp)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(period);
        }
        else if (type == OneTimePasswordType.Hotp)
        {
            if (counter is null)
            {
                throw new ArgumentException("A HOTP URI requires an initial counter.", nameof(counter));
            }

            ArgumentOutOfRangeException.ThrowIfNegative(counter.Value, nameof(counter));
        }

        var sb = new StringBuilder();
        sb.Append("otpauth://");
        sb.Append(type switch
        {
            OneTimePasswordType.Totp => "totp",
            OneTimePasswordType.Hotp => "hotp",
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unsupported OTP type."),
        });
        sb.Append('/');

        if (issuer is not null)
        {
            sb.Append(Uri.EscapeDataString(issuer));
            sb.Append(':');
        }

        sb.Append(Uri.EscapeDataString(accountName));
        sb.Append("?secret=");
        sb.Append(secret);

        if (issuer is not null)
        {
            sb.Append("&issuer=");
            sb.Append(Uri.EscapeDataString(issuer));
        }

        if (algorithm != OneTimePasswordAlgorithm.SHA1)
        {
            sb.Append("&algorithm=");
            sb.Append(algorithm switch
            {
                OneTimePasswordAlgorithm.SHA256 => "SHA256",
                OneTimePasswordAlgorithm.SHA512 => "SHA512",
                _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, "Unsupported algorithm."),
            });
        }

        if (digits != 6)
        {
            sb.Append("&digits=");
            sb.Append(digits.ToString(CultureInfo.InvariantCulture));
        }

        if (type == OneTimePasswordType.Totp && period != 30)
        {
            sb.Append("&period=");
            sb.Append(period.ToString(CultureInfo.InvariantCulture));
        }

        if (type == OneTimePasswordType.Hotp)
        {
            sb.Append("&counter=");
            sb.Append(counter.GetValueOrDefault().ToString(CultureInfo.InvariantCulture));
        }

        return sb.ToString();
    }

    private static void ThrowIfContainsColon(string? value, string parameterName)
    {
        if (value is not null && value.Contains(':', StringComparison.Ordinal))
        {
            throw new ArgumentException("The Key URI format does not allow a colon in the issuer or in the account name.", parameterName);
        }
    }

    private static string RemoveWhiteSpaces(string value) => value.Any(char.IsWhiteSpace) ? string.Concat(value.Where(c => !char.IsWhiteSpace(c))) : value;

    /// <summary>
    /// Creates a Bitcoin payment URI (BIP-0021 standard).
    /// </summary>
    /// <param name="address">The Bitcoin address.</param>
    /// <param name="amount">The amount in BTC: zero or more, and a whole number of satoshis (0.00000001 BTC).</param>
    /// <param name="label">A label for the address (e.g., recipient name).</param>
    /// <param name="message">A message describing the transaction.</param>
    /// <returns>A string formatted as a BIP-0021 Bitcoin URI.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="amount"/> is negative or has a fraction of a satoshi.</exception>
    public static string Bitcoin(string address, decimal? amount = null, string? label = null, string? message = null)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (amount < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), amount, "The amount cannot be negative.");
        }

        if (amount is not null && amount.Value % 0.00000001m != 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), amount, "The amount must be a whole number of satoshis (0.00000001 BTC).");
        }

        var sb = new StringBuilder();
        sb.Append("bitcoin:");
        sb.Append(Uri.EscapeDataString(address));

        var separator = '?';
        if (amount is not null)
        {
            sb.Append(separator);
            sb.Append("amount=");
            sb.Append(amount.Value.ToString("0.########", CultureInfo.InvariantCulture));
            separator = '&';
        }

        if (label is not null)
        {
            sb.Append(separator);
            sb.Append("label=");
            sb.Append(Uri.EscapeDataString(label));
            separator = '&';
        }

        if (message is not null)
        {
            sb.Append(separator);
            sb.Append("message=");
            sb.Append(Uri.EscapeDataString(message));
        }

        return sb.ToString();
    }

    /// <summary>
    /// Creates an EPC QR code payload for SEPA credit transfers (European Payments Council standard EPC069-12).
    /// </summary>
    /// <param name="beneficiaryName">The name of the beneficiary (max 70 characters). It cannot be empty.</param>
    /// <param name="iban">The IBAN of the beneficiary. Its spaces are removed and its letters are written in upper case. Its check digits are not verified.</param>
    /// <param name="amount">The amount in EUR (0.01 to 999999999.99), a whole number of cents.</param>
    /// <param name="bic">The BIC/SWIFT code of the beneficiary's bank: 8 or 11 letters and digits. Its spaces are removed and its letters are written in upper case.</param>
    /// <param name="remittanceReference">A structured remittance reference (ISO 11649). Mutually exclusive with <paramref name="remittanceText"/>.</param>
    /// <param name="remittanceText">An unstructured remittance text (max 140 characters). Mutually exclusive with <paramref name="remittanceReference"/>.</param>
    /// <param name="information">Beneficiary to originator information (max 70 characters).</param>
    /// <returns>A string formatted as an EPC QR code payload.</returns>
    /// <remarks>
    /// The payload is at most 331 bytes in UTF-8, the limit of EPC069-12. The guidelines also require a symbol of version 13
    /// at most with error correction level <see cref="ErrorCorrectionLevel.M"/>: create the QR code with
    /// <see cref="QRCode.Create(string, ErrorCorrectionLevel)"/> and its default level.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="amount"/> is out of range or has a fraction of a cent.</exception>
    /// <exception cref="ArgumentException">The name is empty, the IBAN or the BIC does not have the shape of one, a value is too long or contains a control character, both remittance values are set, or the payload exceeds 331 bytes in UTF-8.</exception>
    public static string SepaPayment(string beneficiaryName, string iban, decimal amount, string? bic = null, string? remittanceReference = null, string? remittanceText = null, string? information = null)
    {
        ArgumentNullException.ThrowIfNull(beneficiaryName);
        ArgumentNullException.ThrowIfNull(iban);

        if (remittanceReference is not null && remittanceText is not null)
        {
            throw new ArgumentException("Only one of remittanceReference or remittanceText can be specified.", nameof(remittanceReference));
        }

        ValidateSepaField(beneficiaryName, 70, nameof(beneficiaryName));
        if (string.IsNullOrWhiteSpace(beneficiaryName))
        {
            throw new ArgumentException("The name of the beneficiary is mandatory.", nameof(beneficiaryName));
        }

        iban = NormalizeSepaIdentifier(iban, 34, nameof(iban));
        if (!IsIban(iban))
        {
            throw new ArgumentException("The value is not an IBAN: 2 letters, 2 digits, and up to 30 letters and digits.", nameof(iban));
        }

        if (bic is not null)
        {
            bic = NormalizeSepaIdentifier(bic, 11, nameof(bic));
            if (bic.Length is not (0 or 8 or 11) || !bic.All(char.IsAsciiLetterOrDigit))
            {
                throw new ArgumentException("The value is not a BIC: 8 or 11 letters and digits.", nameof(bic));
            }
        }

        ValidateSepaField(remittanceReference, 35, nameof(remittanceReference));
        ValidateSepaField(remittanceText, 140, nameof(remittanceText));
        ValidateSepaField(information, 70, nameof(information));

        if (amount is < 0.01m or > 999999999.99m)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), amount, "The amount must be between 0.01 and 999999999.99.");
        }

        // The amount is written with two decimals. Rounding a value such as 0.015 would silently
        // change the payment the payer is asked to make, so it is rejected instead. 10.000 is still
        // accepted because its value is a whole number of cents.
        if (amount % 0.01m != 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(amount), amount, "The amount must be a whole number of cents.");
        }

        // EPC069-12 separates the twelve elements with a line feed, so the separator is written
        // explicitly rather than through AppendLine, whose separator depends on the platform.
        // The elements are positional, so an empty element before a populated one keeps its
        // separator, but the last populated element must not be followed by a separator.
        string?[] elements =
        [
            "BCD",                  // Service Tag
            "002",                  // Version
            "1",                    // Character set (1 = UTF-8)
            "SCT",                  // Identification code
            bic,
            beneficiaryName,
            iban,
            "EUR" + amount.ToString("F2", CultureInfo.InvariantCulture),
            null,                   // Purpose
            remittanceReference,    // Structured remittance
            remittanceText,         // Unstructured remittance
            information,            // Beneficiary to originator information
        ];

        var count = elements.Length;
        while (string.IsNullOrEmpty(elements[count - 1]))
        {
            count--;
        }

        var sb = new StringBuilder();
        for (var i = 0; i < count; i++)
        {
            if (i > 0)
            {
                sb.Append('\n');
            }

            sb.Append(elements[i]);
        }

        var payload = sb.ToString();
        var byteCount = Encoding.UTF8.GetByteCount(payload);
        if (byteCount > SepaPaymentMaxPayloadBytes)
        {
            throw new ArgumentException($"The payload is {byteCount.ToString(CultureInfo.InvariantCulture)} bytes in UTF-8, but EPC069-12 allows at most {SepaPaymentMaxPayloadBytes.ToString(CultureInfo.InvariantCulture)} bytes. Shorten the text values; characters outside ASCII take several bytes.", paramName: null);
        }

        return payload;
    }

    /// <summary>
    /// EPC069-12 limits the whole payload to 331 bytes, the byte capacity of a version 13 symbol
    /// at error correction level M, the largest symbol the guidelines allow.
    /// </summary>
    private const int SepaPaymentMaxPayloadBytes = 331;

    /// <summary>
    /// Gets the electronic format of an IBAN or a BIC: ISO 13616 writes it without the spaces of the printed one.
    /// </summary>
    private static string NormalizeSepaIdentifier(string value, int maxLength, string parameterName)
    {
        // The control characters are rejected first, as some of them are white spaces
        ValidateSepaField(value, int.MaxValue, parameterName);

        // Only the ASCII letters: the upper case of U+017F (long s) is an ASCII 'S', which would make another identifier valid
        value = string.Concat(RemoveWhiteSpaces(value).Select(c => char.IsAsciiLetterLower(c) ? char.ToUpperInvariant(c) : c));
        ValidateSepaField(value, maxLength, parameterName);
        return value;
    }

    private static bool IsIban(string value) => value.Length > 4
        && char.IsAsciiLetter(value[0])
        && char.IsAsciiLetter(value[1])
        && char.IsAsciiDigit(value[2])
        && char.IsAsciiDigit(value[3])
        && value.All(char.IsAsciiLetterOrDigit);

    /// <summary>
    /// Validates a single EPC element.
    /// </summary>
    /// <remarks>
    /// EPC069-12 is positional and has no escape mechanism, so a control character in a value
    /// cannot be represented. A line feed would shift every following element down by one and
    /// silently redirect the payment, so the value is rejected rather than mangled.
    /// </remarks>
    private static void ValidateSepaField(string? value, int maxLength, string parameterName)
    {
        if (value is null)
        {
            return;
        }

        foreach (var c in value)
        {
            if (char.IsControl(c))
            {
                throw new ArgumentException($"The value cannot contain control characters because the EPC format cannot escape them.", parameterName);
            }
        }

        if (value.Length > maxLength)
        {
            throw new ArgumentException($"The value cannot exceed {maxLength} characters.", parameterName);
        }
    }

    private static void AppendMeCardEscaped(StringBuilder sb, string value)
    {
        foreach (var c in value)
        {
            if (c is '\\' or ';' or ':' or ',')
            {
                sb.Append('\\');
            }

            sb.Append(c);
        }
    }

    private static bool IsHexadecimal(string value) => value.Length > 0 && !value.AsSpan().ContainsAnyExcept(HexadecimalDigits);

    /// <summary>
    /// Indicates whether hexadecimal digits are a key: the text of a key never has these lengths (8 to 63 characters for a WPA
    /// passphrase; 5, 13 or 29 for a WEP key).
    /// </summary>
    private static bool IsWifiHexadecimalKeyLength(int length, WifiAuthentication authentication) => authentication switch
    {
        WifiAuthentication.WPA => length is 64,
        WifiAuthentication.WEP => length is 10 or 26 or 58,
        _ => false,
    };

    private static void AppendWifiValue(StringBuilder sb, string value, bool quote)
    {
        if (quote)
        {
            // Hexadecimal digits have nothing to escape
            sb.Append('"').Append(value).Append('"');
            return;
        }

        foreach (var c in value)
        {
            if (c is '\\' or ';' or ',' or ':' or '"')
            {
                sb.Append('\\');
            }

            sb.Append(c);
        }
    }
}
