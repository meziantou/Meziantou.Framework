using System.Buffers;
using System.Globalization;
using System.Text;
using Meziantou.Framework.Email.Internals;

namespace Meziantou.Framework.Email.Contacts;

/// <summary>A contact in the vCard format (<c>.vcf</c>), in the versions 2.1, 3.0 ([RFC 2426]) and 4.0 ([RFC 6350]). The common properties have members; the others are kept in <see cref="OtherProperties"/> and written back. The members with a single value have the first property of a card that repeats it, and the next ones are also in <see cref="OtherProperties"/>.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../tests/Meziantou.Framework.Email.Tests/CalendarTests.cs" ref:region="VCard_Usage" ref:dedent="true">
/// var card = VCard.Load(path).Single();
/// Assert.Equal("Mary Ann O'Brien", card.FormattedName);
/// Assert.Equal("Example, Ltd.", card.Organization);
/// Assert.Equal("mary@example.com", card.Emails.First(email =&gt; email.HasType("pref")).Value);
/// Assert.Equal("Springfield", card.Addresses.Single().Locality);
///
/// // The card in another version of the format
/// var text = card.ToString(VCardVersion.V40);
/// Assert.Contains("EMAIL;PREF=1;TYPE=internet,work:mary@example.com", text, StringComparison.Ordinal);
/// </code>
/// </example>
public sealed class VCard
{
    private const long MaxSize = 64 * 1024 * 1024;
    private const int LastRank = 100;
    private const int NoRank = LastRank + 1;

    private static readonly SearchValues<char> SchemeCharacters = SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+-.");

    // The first property of each name that has members for a single value: its group, its parameters, and the parts of its value the members do not have
    private readonly Dictionary<string, ContentLine> _lines = new(StringComparer.Ordinal);

    // The properties of the lists of texts: each one has its group and its parameters, such as its language
    private readonly List<ContentLine> _nicknameLines = [];
    private readonly List<ContentLine> _categoryLines = [];

    // The version the card was read in, or null for a new card. The versions do not have the same types of values, and the backslashes and the commas do not have the same meaning in vCard 2.1: its values are not written in the other versions as they were read.
    private VCardVersion? _readVersion;

    /// <summary>Gets or sets the version the card was read in. <see cref="ToString(VCardVersion)"/> writes any version.</summary>
    public VCardVersion Version { get; set; } = VCardVersion.V40;

    /// <summary>Gets or sets the formatted name (<c>FN</c>), the name to show. The next <c>FN</c> properties of a card, and the next ones of the other members with a single value, are in <see cref="OtherProperties"/>.</summary>
    public string? FormattedName { get; set; }

    /// <summary>Gets or sets the family name (the first component of <c>N</c>).</summary>
    public string? FamilyName { get; set; }

    /// <summary>Gets or sets the given name.</summary>
    public string? GivenName { get; set; }

    /// <summary>Gets or sets the additional names, such as the middle name. Several names are separated by commas.</summary>
    public string? AdditionalNames { get; set; }

    /// <summary>Gets or sets the honorific prefixes, such as "Dr.".</summary>
    public string? NamePrefix { get; set; }

    /// <summary>Gets or sets the honorific suffixes, such as "Jr.".</summary>
    public string? NameSuffix { get; set; }

    /// <summary>Gets the nicknames (<c>NICKNAME</c>).</summary>
    public IList<string> Nicknames { get; } = [];

    /// <summary>Gets the email addresses (<c>EMAIL</c>).</summary>
    public IList<VCardValue> Emails { get; } = [];

    /// <summary>Gets the telephone numbers (<c>TEL</c>).</summary>
    public IList<VCardValue> Phones { get; } = [];

    /// <summary>Gets the postal addresses (<c>ADR</c>).</summary>
    public IList<VCardAddress> Addresses { get; } = [];

    /// <summary>Gets the URLs (<c>URL</c>).</summary>
    public IList<VCardValue> Urls { get; } = [];

    /// <summary>Gets or sets the name of the organization (the first component of the first <c>ORG</c> property).</summary>
    public string? Organization { get; set; }

    /// <summary>Gets the units of the organization (the other components of the first <c>ORG</c> property), such as the department.</summary>
    public IList<string> OrganizationUnits { get; } = [];

    /// <summary>Gets or sets the job title (<c>TITLE</c>).</summary>
    public string? Title { get; set; }

    /// <summary>Gets or sets the role (<c>ROLE</c>).</summary>
    public string? Role { get; set; }

    /// <summary>Gets or sets the birthday (<c>BDAY</c>), when it is a complete date and its type (<c>VALUE</c>) is not a text. The time of a birthday that has one is written back while the date does not change.</summary>
    public DateOnly? Birthday { get; set; }

    /// <summary>Gets or sets the note (<c>NOTE</c>).</summary>
    public string? Note { get; set; }

    /// <summary>Gets or sets the unique identifier (<c>UID</c>).</summary>
    public string? Uid { get; set; }

    /// <summary>Gets the categories (<c>CATEGORIES</c>).</summary>
    public IList<string> Categories { get; } = [];

    /// <summary>Gets or sets the photo (<c>PHOTO</c>) when it is in the card, or <see langword="null"/>.</summary>
    public ReadOnlyMemory<byte>? Photo { get; set; }

    /// <summary>Gets or sets the media type of <see cref="Photo"/>, such as <c>image/jpeg</c>.</summary>
    public string? PhotoMediaType { get; set; }

    /// <summary>Gets the other properties, written back as they were read.</summary>
    public IList<ContentLine> OtherProperties { get; } = [];

    /// <summary>Creates the card of a contact of Outlook: its names, email addresses, telephone numbers, postal addresses, organization, web pages, birthday, note and categories.</summary>
    /// <param name="contact">The contact.</param>
    /// <returns>The card.</returns>
    public static VCard FromMapi(MapiContact contact)
    {
        ArgumentNullException.ThrowIfNull(contact);
        return CalendarConverter.ToVCard(contact);
    }

    /// <summary>Creates the card of a record of an offline address book: its names, SMTP address, telephone numbers, postal address, organization and title.</summary>
    /// <param name="record">The record.</param>
    /// <returns>The card.</returns>
    public static VCard FromOab(OabRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var card = new VCard
        {
            FormattedName = record.DisplayName,
            FamilyName = record.Surname,
            GivenName = record.GivenName,
            Organization = record.CompanyName,
            Title = record.Title,
            Note = record.GetString(0x3004),
        };

        if (record.DepartmentName is { } department)
        {
            card.OrganizationUnits.Add(department);
        }

        if (record.SmtpAddress is { } smtp)
        {
            card.Emails.Add(new VCardValue(smtp, "work", "pref"));
        }

        foreach (var (id, types) in new (ushort, string[])[] { (0x3A08, ["work", "voice"]), (0x3A09, ["home", "voice"]), (0x3A1C, ["cell"]), (0x3A23, ["work", "fax"]), (0x3A21, ["pager"]) })
        {
            if (record.GetString(id) is { Length: > 0 } number)
            {
                card.Phones.Add(new VCardValue(number, types));
            }
        }

        var address = new VCardAddress { Street = record.GetString(0x3A29), Locality = record.GetString(0x3A27), Region = record.GetString(0x3A28), PostalCode = record.GetString(0x3A2A), Country = record.GetString(0x3A26) };
        if (address.Street is not null || address.Locality is not null || address.Region is not null || address.PostalCode is not null || address.Country is not null)
        {
            address.Types.Add("work");
            card.Addresses.Add(address);
        }

        return card;
    }

    /// <summary>Creates the builder of a contact of Outlook from the card. Outlook has two postal addresses (business and home), three email addresses, and a business, home, mobile and fax telephone number: the first value of each kind is converted, and the other values are not.</summary>
    /// <returns>The builder.</returns>
    public MapiContactBuilder ToMapiContactBuilder() => CalendarConverter.ToContact(this);

    /// <summary>Reads the cards of a text (a <c>.vcf</c> file can contain several).</summary>
    /// <param name="text">The text.</param>
    /// <returns>The cards.</returns>
    public static IReadOnlyList<VCard> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var result = new List<VCard>();
        VCard? current = null;
        var depth = 0;
        foreach (var line in ContentLineReader.Parse(text))
        {
            if (line.Name == "BEGIN" && line.Value.Trim().Equals("VCARD", StringComparison.OrdinalIgnoreCase))
            {
                // A nested card (AGENT of vCard 2.1) is skipped
                if (depth++ == 0)
                {
                    current = new VCard { Version = VCardVersion.V30 };
                }

                continue;
            }

            if (line.Name == "END" && line.Value.Trim().Equals("VCARD", StringComparison.OrdinalIgnoreCase))
            {
                if (depth > 0 && --depth == 0 && current is not null)
                {
                    current._readVersion = current.Version;
                    result.Add(current);
                    current = null;
                }

                continue;
            }

            if (depth == 1)
            {
                current?.Read(line);
            }
        }

        return result;
    }

    /// <summary>Reads the cards of a file, in UTF-8 (or Latin-1 when the bytes are not UTF-8).</summary>
    /// <param name="data">The content of the file.</param>
    /// <returns>The cards.</returns>
    public static IReadOnlyList<VCard> Load(ReadOnlySpan<byte> data) => Parse(ContentLineReader.DecodeFile(data));

    /// <summary>Reads the cards of a stream, until its end.</summary>
    /// <param name="stream">The stream.</param>
    /// <returns>The cards.</returns>
    /// <exception cref="EmailResourceLimitException">The content is larger than 64 MB.</exception>
    public static IReadOnlyList<VCard> Load(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return Load(StreamHelper.ReadAll(stream, MaxSize));
    }

    /// <summary>Reads the cards of a <c>.vcf</c> file.</summary>
    /// <param name="path">The path of the file.</param>
    /// <returns>The cards.</returns>
    /// <exception cref="EmailResourceLimitException">The content is larger than 64 MB.</exception>
    public static IReadOnlyList<VCard> Load(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        using var stream = File.OpenRead(path);
        return Load(stream);
    }

    /// <summary>Writes cards in a <c>.vcf</c> file, in UTF-8.</summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="cards">The cards.</param>
    /// <param name="version">The version of the format.</param>
    public static void Save(string path, IEnumerable<VCard> cards, VCardVersion version = VCardVersion.V40)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(cards);
        File.WriteAllText(path, string.Concat(cards.Select(card => card.ToString(version))), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>Returns the card in the version it was read in (4.0 for a new card).</summary>
    /// <returns>The card.</returns>
    public override string ToString() => ToString(Version);

    /// <summary>Returns the card in a version of the format.</summary>
    /// <param name="version">The version.</param>
    /// <returns>The card, with CRLF line breaks.</returns>
    public string ToString(VCardVersion version)
    {
        var lines = new List<ContentLine>
        {
            new("VERSION", version switch { VCardVersion.V21 => "2.1", VCardVersion.V30 => "3.0", _ => "4.0" }),
        };

        var vcard21 = version == VCardVersion.V21;
        // vCard 2.1 escapes the backslashes and the semicolons, not the commas, except in the values of a list
        string Text(string value) => vcard21 ? ContentLineWriter.ReplaceLineBreaks(value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace(";", "\\;", StringComparison.Ordinal), "\\n") : ContentLine.EncodeText(value);

        // A URI has no escape. Only the backslash, which a valid URI does not have, is escaped: the reader decodes the URIs as texts, since other writers escape them.
        string TypedText(string value, string type) => type.Equals("uri", StringComparison.OrdinalIgnoreCase) ? value.Replace("\\", "\\\\", StringComparison.Ordinal) : Text(value);
        string ListItem(string value) => vcard21 ? Text(value).Replace(",", "\\,", StringComparison.Ordinal) : ContentLine.EncodeText(value);

        // A part that can be a list (Philip,Paul) and has not changed is written as it was read: its member does not tell a separator from a comma
        var canWriteRawValues = !vcard21 && _readVersion is not VCardVersion.V21;
        string Components(string? rawValue, params string?[] values)
        {
            var rawParts = canWriteRawValues && rawValue is not null ? ContentLine.Split(rawValue, ';') : [];
            return string.Join(";", values.Select((value, index) => index < rawParts.Count && ContentLine.DecodeText(rawParts[index]) == (value ?? "") && IsWellFormed(rawParts[index]) ? rawParts[index] : Text(value ?? "")));
        }

        // A backslash alone at the end of a value, or before a line break (a lone CR), would escape the separator or the line break written after it
        static bool IsWellFormed(string value) => value.AsSpan().IndexOfAny('\r', '\n') < 0 && (value.Length - value.AsSpan().TrimEnd('\\').Length) % 2 == 0;

        void Add(string name, string value) => lines.Add(CreateLine(name, value));
        void AddText(string name, string? value)
        {
            if (value is not null)
            {
                Add(name, Text(value));
            }
        }

        void AddList(string name, IList<string> values, List<ContentLine> sources)
        {
            if (values.Count == 0)
            {
                return;
            }

            if (sources.Count > 1 && sources.SelectMany(source => source.GetValues()).SequenceEqual(values, StringComparer.Ordinal))
            {
                lines.AddRange(sources.Select(source => CreateLine(name, string.Join(",", source.GetValues().Select(ListItem)), source)));
                return;
            }

            // The parameters of one of several properties do not apply to the values of the others
            lines.Add(CreateLine(name, string.Join(",", values.Select(ListItem)), sources is [var single] ? single : null));
        }

        // vCard 3.0 and 4.0 require FN and 3.0 requires N: they are written even when they are empty
        Add("FN", Text(FormattedName ?? string.Join(" ", new[] { NamePrefix, GivenName, AdditionalNames, FamilyName, NameSuffix }.Where(part => !string.IsNullOrEmpty(part)))));
        if (FamilyName is not null || GivenName is not null || AdditionalNames is not null || NamePrefix is not null || NameSuffix is not null || version != VCardVersion.V40)
        {
            Add("N", Components(_lines.GetValueOrDefault("N")?.Value, FamilyName, GivenName, AdditionalNames, NamePrefix, NameSuffix));
        }

        AddList("NICKNAME", Nicknames, _nicknameLines);

        var emailRank = GetBestRank(Emails.Select(email => GetPreferenceRank(email.Types, email.Parameters)));
        foreach (var email in Emails)
        {
            lines.Add(Typed("EMAIL", TypedText(email.Value, GetValueType(email.Parameters, "text")), vcard21 && !email.HasType("internet") ? [.. email.Types, "internet"] : email.Types, email.Group, email.Parameters, version, emailRank));
        }

        var phoneRank = GetBestRank(Phones.Select(phone => GetPreferenceRank(phone.Types, phone.Parameters)));
        foreach (var phone in Phones)
        {
            // The telephones are numbers before vCard 4.0. The other URIs (sip:) have no other form, and a card written in its version does not change.
            if (version != VCardVersion.V40 && _readVersion != version && phone.GetTelephoneNumber() is { } number)
            {
                lines.Add(Typed("TEL", Text(number), phone.Types, phone.Group, phone.Parameters.Where(parameter => !IsValueType(parameter)), version, phoneRank));
                continue;
            }

            lines.Add(Typed("TEL", TypedText(phone.Value, GetValueType(phone.Parameters, "text")), phone.Types, phone.Group, phone.Parameters, version, phoneRank));
        }

        var addressRank = GetBestRank(Addresses.Select(address => GetPreferenceRank(address.Types, address.Parameters)));
        foreach (var address in Addresses)
        {
            lines.Add(Typed("ADR", Components(address.RawValue, address.PostOfficeBox, address.ExtendedAddress, address.Street, address.Locality, address.Region, address.PostalCode, address.Country), address.Types, address.Group, address.Parameters, version, addressRank));
        }

        var urlRank = GetBestRank(Urls.Select(url => GetPreferenceRank(url.Types, url.Parameters)));
        foreach (var url in Urls)
        {
            lines.Add(Typed("URL", TypedText(url.Value, GetValueType(url.Parameters, "uri")), url.Types, url.Group, url.Parameters, version, urlRank));
        }

        if (Organization is not null || OrganizationUnits.Count > 0)
        {
            // The empty units have no member
            var parts = _lines.GetValueOrDefault("ORG")?.GetComponents();
            var isUnchanged = canWriteRawValues && parts is not null && IsWellFormed(_lines["ORG"].Value) && Part(parts, 0) == Organization && parts.Skip(1).Where(part => part.Length > 0).SequenceEqual(OrganizationUnits, StringComparer.Ordinal);
            Add("ORG", isUnchanged ? _lines["ORG"].Value : Components(rawValue: null, [Organization, .. OrganizationUnits]));
        }

        AddText("TITLE", Title);
        AddText("ROLE", Role);
        if (Birthday is { } birthday)
        {
            var time = GetBirthdayTime(birthday, version);
            var line = CreateLine("BDAY", birthday.ToString(version == VCardVersion.V40 ? "yyyyMMdd" : "yyyy-MM-dd", CultureInfo.InvariantCulture) + time);
            if (_readVersion != version)
            {
                // vCard 4.0 has only date-and-or-time, its default type, and the previous versions do not have it. All the default types accept a date.
                line.SetParameter("VALUE", version != VCardVersion.V40 && time.Length > 0 ? "date-time" : null);
            }
            else if (!IsReadBirthday(birthday) && line.GetParameter("VALUE") is { } type && !type.Equals("date", StringComparison.OrdinalIgnoreCase))
            {
                // The type of the value that was read, such as a date and a time
                line.SetParameter("VALUE", value: null);
            }

            lines.Add(line);
        }

        AddText("NOTE", Note);
        if (Uid is not null)
        {
            var line = CreateLine("UID", "");
            var isUri = StartsWithScheme(Uid);
            var isUnchanged = _lines.GetValueOrDefault("UID")?.GetText() == Uid;
            if (!isUnchanged || (_readVersion == VCardVersion.V40 && version != VCardVersion.V40 && IsTextOrUri(line.GetParameter("VALUE"))))
            {
                // The type of another identifier, or a type of vCard 4.0: the identifiers of the previous versions are texts
                line.SetParameter("VALUE", value: null);
            }

            // The default type of vCard 4.0 is a URI. Many cards have an identifier that is not one: it is written as it was read.
            if (version == VCardVersion.V40 && !isUri && line.GetParameter("VALUE") is null && !(isUnchanged && _readVersion == VCardVersion.V40))
            {
                line.SetParameter("VALUE", "text");
            }

            line.Value = TypedText(Uid, GetValueType(line.Parameters, version == VCardVersion.V40 && isUri ? "uri" : "text"));
            lines.Add(line);
        }

        AddList("CATEGORIES", Categories, _categoryLines);

        if (Photo is { } photo)
        {
            var mediaType = PhotoMediaType ?? "image/jpeg";
            var line = CreateLine("PHOTO", version == VCardVersion.V40 ? "data:" + mediaType + ";base64," + Convert.ToBase64String(photo.Span) : Convert.ToBase64String(photo.Span));
            if (version != VCardVersion.V40)
            {
                line.Parameters.Add(new ContentLineParameter("ENCODING", vcard21 ? "BASE64" : "b"));
                line.Parameters.Add(new ContentLineParameter("TYPE", mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ? mediaType[6..].ToUpperInvariant() : mediaType));
            }

            lines.Add(line);
        }

        foreach (var line in OtherProperties)
        {
            if (line.Name is not ("VERSION" or "BEGIN" or "END"))
            {
                lines.Add(line);
            }
        }

        var builder = new StringBuilder("BEGIN:VCARD\r\n");
        foreach (var line in lines)
        {
            ContentLineWriter.Write(builder, line, vcard21);
        }

        builder.Append("END:VCARD\r\n");
        return builder.ToString();
    }

    /// <summary>Returns a property with the group and the parameters of the one the card was read from.</summary>
    private ContentLine CreateLine(string name, string value) => CreateLine(name, value, _lines.GetValueOrDefault(name));

    /// <summary>Returns a property with the group and the parameters of another one.</summary>
    private static ContentLine CreateLine(string name, string value, ContentLine? source)
    {
        var line = new ContentLine(name, value);
        if (source is not null)
        {
            line.Group = source.Group;
            foreach (var parameter in source.Parameters)
            {
                // The photo is always written in base64, with the type of its media
                if (IsKept(parameter) && (name != "PHOTO" || parameter.Name is not ("TYPE" or "VALUE" or "MEDIATYPE")))
                {
                    line.Parameters.Add(parameter);
                }
                else if (parameter.Name is null && name != "PHOTO" && parameter.Values.Where(ContentLineWriter.IsTypeWithoutName).ToList() is { Count: > 0 } types)
                {
                    line.Parameters.Add(new ContentLineParameter("TYPE", types));
                }
            }
        }

        return line;
    }

    /// <summary>Gets whether a parameter is written back: the writer chooses the encoding of the value, and the parameters without a name are the types and the encodings of vCard 2.1.</summary>
    private static bool IsKept(ContentLineParameter parameter) => parameter.Name is not (null or "ENCODING" or "CHARSET");

    private static bool IsTextOrUri(string? type) => string.Equals(type, "text", StringComparison.OrdinalIgnoreCase) || string.Equals(type, "uri", StringComparison.OrdinalIgnoreCase);

    /// <summary>Gets whether a value starts with the scheme of a URI: a letter, then letters, digits, <c>+</c>, <c>-</c> and <c>.</c>, then a colon.</summary>
    private static bool StartsWithScheme(string value) => value.IndexOf(':', StringComparison.Ordinal) is > 0 and var colon && char.IsAsciiLetter(value[0]) && value.AsSpan(0, colon).IndexOfAnyExcept(SchemeCharacters) < 0;

    /// <summary>Gets whether a birthday is the one the card was read with.</summary>
    private bool IsReadBirthday(DateOnly birthday) => _lines.GetValueOrDefault("BDAY") is { } line && ParseDate(line.Value) == birthday;

    /// <summary>Returns the time the birthday was read with, in the format of a version, or an empty text when the birthday has changed.</summary>
    private string GetBirthdayTime(DateOnly birthday, VCardVersion version)
    {
        if (!IsReadBirthday(birthday))
        {
            return "";
        }

        var value = _lines["BDAY"].Value.Trim();
        var index = value.IndexOf('T', StringComparison.Ordinal);
        if (index < 0)
        {
            return "";
        }

        // vCard 4.0 has only the basic format ([RFC 6350] 4.3)
        return version == VCardVersion.V40 ? value[index..].Replace(":", "", StringComparison.Ordinal) : FormatCompleteTime(value[index..]);
    }

    /// <summary>Returns a time in the extended format, with its minutes and its seconds, which are optional only in vCard 4.0: <c>T12-05</c> is <c>T12:00:00-05:00</c>. A value that is not a time does not change.</summary>
    private static string FormatCompleteTime(string value)
    {
        var zoneIndex = value.AsSpan().IndexOfAny('Z', '+', '-');
        var time = (zoneIndex < 0 ? value[1..] : value[1..zoneIndex]).Replace(":", "", StringComparison.Ordinal);
        var zone = zoneIndex < 0 ? "" : value[zoneIndex..].Replace(":", "", StringComparison.Ordinal);
        var fractionIndex = time.AsSpan().IndexOfAny('.', ',');
        var fraction = fractionIndex < 0 ? "" : time[fractionIndex..];
        time = fractionIndex < 0 ? time : time[..fractionIndex];
        if (!IsDigits(time) || time.Length is not (2 or 4 or 6) || (fraction.Length > 0 && (time.Length != 6 || !IsDigits(fraction[1..]))))
        {
            return value;
        }

        if (zone is not ("" or "Z"))
        {
            if (!IsDigits(zone[1..]) || zone.Length is not (3 or 5))
            {
                return value;
            }

            zone = zone[..3] + ":" + (zone.Length == 5 ? zone[3..] : "00");
        }

        time = time.PadRight(6, '0');
        return "T" + time[..2] + ":" + time[2..4] + ":" + time[4..] + fraction + zone;

        static bool IsDigits(string text) => text.Length > 0 && !text.AsSpan().ContainsAnyExceptInRange('0', '9');
    }

    /// <summary>Returns a property with its types: <c>TYPE=work,voice</c>, or <c>TYPE=work;PREF=1</c> in vCard 4.0, or <c>WORK;VOICE</c> in vCard 2.1. The versions before 4.0 have no order of preference: only the values with the best rank have the type <c>pref</c>, and the others keep their parameter <c>PREF</c>, which this library reads.</summary>
    private static ContentLine Typed(string name, string value, IEnumerable<string> types, string? group, IEnumerable<ContentLineParameter> parameters, VCardVersion version, int bestRank)
    {
        var line = new ContentLine(name, value) { Group = group };
        var list = types.ToList();
        if (list.Contains("pref"))
        {
            foreach (var preference in parameters.Where(IsPreference))
            {
                line.Parameters.Add(preference);
            }

            if (version == VCardVersion.V40)
            {
                list.RemoveAll(type => type == "pref");
                if (line.Parameters.Count == 0)
                {
                    line.Parameters.Add(new ContentLineParameter("PREF", "1"));
                }
            }
            else if (GetPreferenceRank(list, parameters) > bestRank)
            {
                list.RemoveAll(type => type == "pref");
            }
        }

        // The writer of vCard 2.1 writes the types that are words without a name (TEL;WORK;VOICE)
        if (list.Count > 0)
        {
            line.Parameters.Add(new ContentLineParameter("TYPE", list));
        }

        foreach (var parameter in parameters)
        {
            if (!IsPreference(parameter))
            {
                line.Parameters.Add(parameter);
            }
        }

        return line;
    }

    /// <summary>Returns the type of a value: its parameter <c>VALUE</c>, or the default type of the property.</summary>
    private static string GetValueType(IEnumerable<ContentLineParameter> parameters, string defaultType) => parameters.FirstOrDefault(IsValueType)?.Values.FirstOrDefault() ?? defaultType;

    private static bool IsValueType(ContentLineParameter parameter) => string.Equals(parameter.Name, "VALUE", StringComparison.OrdinalIgnoreCase);

    /// <summary>Returns the order of preference of a value, from 1 to 100 ([RFC 6350] 5.3): 1 for the type <c>pref</c> without a parameter, 100 for a parameter that is not valid, and 101 for a value without the type <c>pref</c>.</summary>
    internal static int GetPreferenceRank(IEnumerable<string> types, IEnumerable<ContentLineParameter> parameters)
    {
        if (!types.Contains("pref"))
        {
            return NoRank;
        }

        return parameters.FirstOrDefault(IsPreference) switch
        {
            null => 1,
            { Values: [var value, ..] } when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var rank) && rank is >= 1 and < LastRank => rank,
            _ => LastRank,
        };
    }

    private static int GetBestRank(IEnumerable<int> ranks) => ranks.DefaultIfEmpty(NoRank).Min();

    private static bool IsPreference(ContentLineParameter parameter) => string.Equals(parameter.Name, "PREF", StringComparison.OrdinalIgnoreCase);

    private static VCardValue ReadValue(ContentLine line)
    {
        var value = new VCardValue(line.GetText(), line.GetTypes().Distinct(StringComparer.Ordinal)) { Group = line.Group };
        ReadParameters(line, value.Parameters);
        return value;
    }

    private static void ReadParameters(ContentLine line, IList<ContentLineParameter> parameters)
    {
        foreach (var parameter in line.Parameters)
        {
            // PREF=1 is the type pref
            if (IsKept(parameter) && parameter.Name != "TYPE" && !(parameter.Name == "PREF" && parameter.Values is ["1"]))
            {
                parameters.Add(parameter);
            }
        }
    }

    private void Read(ContentLine line)
    {
        // An empty name (it has 5 parts) or organization has no member, and leaves the place to the next one
        if (line.Name is "N" or "ORG" && !_lines.ContainsKey(line.Name) && line.GetComponents().Take(line.Name == "N" ? 5 : int.MaxValue).All(part => part.Length == 0))
        {
            return;
        }

        // The members have the first property of these names, and the next ones are kept as they are
        if (line.Name is "FN" or "N" or "ORG" or "TITLE" or "ROLE" or "NOTE" or "UID" && !_lines.TryAdd(line.Name, line))
        {
            OtherProperties.Add(line);
            return;
        }

        switch (line.Name)
        {
            case "VERSION":
                Version = line.Value.Trim() switch { "2.1" => VCardVersion.V21, "4.0" => VCardVersion.V40, _ => VCardVersion.V30 };
                break;
            case "FN":
                FormattedName = line.GetText();
                break;
            case "N":
                {
                    var parts = line.GetComponents();
                    FamilyName = Part(parts, 0);
                    GivenName = Part(parts, 1);
                    AdditionalNames = Part(parts, 2);
                    NamePrefix = Part(parts, 3);
                    NameSuffix = Part(parts, 4);
                    break;
                }

            case "NICKNAME":
                ReadList(line, Nicknames, _nicknameLines);

                break;
            case "EMAIL":
                Emails.Add(ReadValue(line));
                break;
            case "TEL":
                Phones.Add(ReadValue(line));
                break;
            case "URL":
                Urls.Add(ReadValue(line));
                break;
            case "ADR":
                {
                    var parts = line.GetComponents();
                    var address = new VCardAddress
                    {
                        PostOfficeBox = Part(parts, 0),
                        ExtendedAddress = Part(parts, 1),
                        Street = Part(parts, 2),
                        Locality = Part(parts, 3),
                        Region = Part(parts, 4),
                        PostalCode = Part(parts, 5),
                        Country = Part(parts, 6),
                        Group = line.Group,
                        RawValue = line.Value,
                    };

                    foreach (var type in line.GetTypes().Distinct(StringComparer.Ordinal))
                    {
                        address.Types.Add(type);
                    }

                    ReadParameters(line, address.Parameters);

                    Addresses.Add(address);
                    break;
                }

            case "ORG":
                {
                    var parts = line.GetComponents();
                    Organization = Part(parts, 0);
                    foreach (var unit in parts.Skip(1).Where(part => part.Length > 0))
                    {
                        OrganizationUnits.Add(unit);
                    }

                    break;
                }

            case "TITLE":
                Title = line.GetText();
                break;
            case "ROLE":
                Role = line.GetText();
                break;
            case "NOTE":
                Note = line.GetText();
                break;
            case "UID":
                Uid = line.GetText();
                break;
            case "CATEGORIES":
                ReadList(line, Categories, _categoryLines);

                break;
            case "BDAY" when IsDateType(line.GetParameter("VALUE")) && ParseDate(line.Value) is { } date && _lines.TryAdd(line.Name, line):
                Birthday = date;
                break;
            case "PHOTO" when !_lines.ContainsKey(line.Name) && ReadPhoto(line):
                _lines.Add(line.Name, line);
                break;
            default:
                OtherProperties.Add(line);
                break;
        }
    }

    private static void ReadList(ContentLine line, IList<string> values, List<ContentLine> lines)
    {
        var lineValues = line.GetValues();
        if (lineValues.Count == 0)
        {
            return;
        }

        lines.Add(line);
        foreach (var value in lineValues)
        {
            values.Add(value);
        }
    }

    private bool ReadPhoto(ContentLine line)
    {
        var value = line.Value.Trim();
        if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var comma = value.IndexOf(',', StringComparison.Ordinal);
            var header = comma > 0 ? value[5..comma] : "";
            if (comma < 0 || !header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var data = DecodeBase64(value[(comma + 1)..]);
            if (data is null)
            {
                return false;
            }

            Photo = data;
            PhotoMediaType = header[..^7];
            return true;
        }

        var encoding = line.GetParameter("ENCODING") ?? line.Parameters.FirstOrDefault(parameter => parameter.Name is null && parameter.Values.Any(v => v.Equals("BASE64", StringComparison.OrdinalIgnoreCase)))?.Values[0];
        if (encoding is null || !(encoding.Equals("b", StringComparison.OrdinalIgnoreCase) || encoding.Equals("BASE64", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var bytes = DecodeBase64(value);
        if (bytes is null)
        {
            return false;
        }

        Photo = bytes;
        var type = line.GetTypes().FirstOrDefault(t => !t.Equals("base64", StringComparison.OrdinalIgnoreCase));
        PhotoMediaType = type is null ? null : type.Contains('/', StringComparison.Ordinal) ? type : "image/" + type;
        return true;
    }

    private static byte[]? DecodeBase64(string value)
    {
        try
        {
            return Convert.FromBase64String(string.Concat(value.Where(c => !char.IsWhiteSpace(c))));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Gets whether the type of a birthday is a date, in one of the versions: a text that looks like a date is not one.</summary>
    private static bool IsDateType(string? type) => type is null || type.Equals("date", StringComparison.OrdinalIgnoreCase) || type.Equals("date-time", StringComparison.OrdinalIgnoreCase) || type.Equals("date-and-or-time", StringComparison.OrdinalIgnoreCase);

    private static DateOnly? ParseDate(string value)
    {
        value = value.Trim();
        var end = value.IndexOf('T', StringComparison.Ordinal);
        if (end >= 0)
        {
            value = value[..end];
        }

        return DateOnly.TryParseExact(value, ["yyyyMMdd", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
    }

    private static string? Part(IReadOnlyList<string> parts, int index) => index < parts.Count && parts[index].Length > 0 ? parts[index] : null;
}
