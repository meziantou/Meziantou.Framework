namespace Meziantou.Framework.Yaml.Schemas;

/// <summary>
/// Extension to the core schema and accept different flavor of scalars
/// <ul>
/// <li>bool(true):  y|Y|yes|Yes|YES|true|True|TRUE|on|On|ON</li>
/// <li>bool(false): n|N|no|No|NO|false|False|FALSE|off|Off|OFF</li>
/// <li>int: a number that starts with a zero is octal, as in YAML 1.1 (<c>010</c> is 8), whereas it is decimal in the core schema</li>
/// <li>timestamp</li>
/// </ul>
/// </summary>
public class ExtendedSchema : CoreSchema
{
    /// <summary>
    /// The timestamp short tag: !!timestamp
    /// </summary>
    public const string TimestampShortTag = "!!timestamp";

    /// <summary>
    /// The timestamp long tag: tag:yaml.org,2002:timestamp
    /// </summary>
    public const string TimestampLongTag = "tag:yaml.org,2002:timestamp";

    /// <summary>
    /// The merge short tag: !!merge
    /// </summary>
    public const string MergeShortTag = "!!merge";

    /// <summary>
    /// The merge long tag: tag:yaml.org,2002:merge
    /// </summary>
    public const string MergeLongTag = "tag:yaml.org,2002:merge";

    /// <summary>
    /// Initializes a new instance of the <see cref="ExtendedSchema"/> class.
    /// </summary>
    public ExtendedSchema()
    {
        RegisterDefaultTagMapping<DateTime>(TimestampShortTag, true);
        RegisterTag(TimestampShortTag, TimestampLongTag);
        RegisterTag(MergeShortTag, MergeLongTag);
    }

    /// <summary>Registers scalar resolution rules for the extended YAML schema.</summary>
    protected override void PrepareScalarRules()
    {
        AddScalarRule<object>("!!null", @"null|Null|NULL|\~|", m => null, null);

        // https://yaml.org/type/int.html: the underscores of a number are ignored, wherever they are after its first digit or
        // its base prefix. Unlike in its patterns, a prefix needs a digit: "0x_" has no value.
        AddScalarRule(new Type[] { typeof(ulong), typeof(long), typeof(int) }, "!!int", @"([-+]?(0|[1-9][0-9_]*))", m => SchemaScalarDecoder.DecodeInteger(m.Value), null);
        AddScalarRule(new Type[] { typeof(ulong), typeof(long), typeof(int) }, "!!int", @"([-+]?)0b(_*[01][01_]*)", m => SchemaScalarDecoder.DecodeInteger(m.Groups[1].Value, "0b", m.Groups[2].Value), null);
        AddScalarRule(new Type[] { typeof(ulong), typeof(long), typeof(int) }, "!!int", @"([-+]?)0o(_*[0-7][0-7_]*)", m => SchemaScalarDecoder.DecodeInteger(m.Groups[1].Value, "0o", m.Groups[2].Value), null);
        AddScalarRule(new Type[] { typeof(ulong), typeof(long), typeof(int) }, "!!int", @"([-+]?)(0[0-7_]+)", m => SchemaScalarDecoder.DecodeInteger(m.Groups[1].Value, "0o", m.Groups[2].Value), null);
        AddScalarRule(new Type[] { typeof(ulong), typeof(long), typeof(int) }, "!!int", @"([-+]?)0x(_*[0-9a-fA-F][0-9a-fA-F_]*)", m => SchemaScalarDecoder.DecodeInteger(m.Groups[1].Value, "0x", m.Groups[2].Value), null);
        // http://yaml.org/type/float.html is wrong  => [0-9.] should be [0-9_]
        AddScalarRule("!!float", @"[-+]?(0|[1-9][0-9_]*)\.[0-9_]*([eE][-+]?[0-9]+)?",
            m => Convert.ToDouble(m.Value.Replace("_", "", StringComparison.Ordinal), CultureInfo.InvariantCulture), null);
        AddScalarRule("!!float", @"[-+]?\._*[0-9][0-9_]*([eE][-+]?[0-9]+)?",
            m => Convert.ToDouble(m.Value.Replace("_", "", StringComparison.Ordinal), CultureInfo.InvariantCulture), null);
        AddScalarRule("!!float", @"[-+]?(0|[1-9][0-9_]*)([eE][-+]?[0-9]+)",
            m => Convert.ToDouble(m.Value.Replace("_", "", StringComparison.Ordinal), CultureInfo.InvariantCulture), null);
        AddScalarRule("!!float", @"\+?(\.inf|\.Inf|\.INF)", m => double.PositiveInfinity, null);
        AddScalarRule("!!float", @"-(\.inf|\.Inf|\.INF)", m => double.NegativeInfinity, null);
        AddScalarRule("!!float", @"\.nan|\.NaN|\.NAN", m => double.NaN, null);
        AddScalarRule("!!bool", @"y|Y|yes|Yes|YES|true|True|TRUE|on|On|ON", m => true, null);
        AddScalarRule("!!bool", @"n|N|no|No|NO|false|False|FALSE|off|Off|OFF", m => false, null);
        AddScalarRule("!!merge", @"<<", m => "<<", null);
        AddScalarRule([typeof(DateTime)], "!!timestamp", // spec is wrong (([ \t]*)Z|[-+][0-9][0-9]?(:[0-9][0-9])?)? should be (([ \t]*)(Z|[-+][0-9][0-9]?(:[0-9][0-9])?))? to accept "2001-12-14 21:59:43.10 -5"
            @"([0-9]{4})-([0-9]{2})-([0-9]{2})" +
            @"(" +
            @"([Tt]|[\t ]+)" +
            @"([0-9]{1,2}):([0-9]{2}):([0-9]{2})(\.([0-9]*))?" + // The minutes and the seconds have two digits
            @"(" +
            @"([ \t]*)" +
            @"(Z|([-+])([0-9]{1,2})(:([0-9][0-9]))?)" +
            @")?" +
            @")?",
            match => SchemaScalarDecoder.DecodeTimestamp(match.Value),
            value =>
            {
                var datetime = (DateTime)value;
                var z = datetime.ToString("%K", CultureInfo.InvariantCulture);
                if (z is not "Z" and not "")
                    z = " " + z;
                if (datetime.Millisecond == 0)
                {
                    if (datetime.Hour == 0 && datetime.Minute == 0 && datetime.Second == 0)
                    {
                        return datetime.ToString("yyyy-MM-dd" + z, CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        return datetime.ToString("yyyy-MM-dd HH:mm:ss" + z, CultureInfo.InvariantCulture);
                    }
                }
                else
                {
                    return datetime.ToString("yyyy-MM-dd HH:mm:ss.fff" + z, CultureInfo.InvariantCulture);
                }
            });

        AllowFailsafeString = true;

        // We are not calling the base as we want to completely override scalar rules
        // and in order to have a more concise set of regex
    }
}
