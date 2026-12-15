using System.Globalization;

namespace Meziantou.Framework.Globalization;

/// <summary>A condition of a plural rule: a disjunction of conjunctions of relations.</summary>
internal sealed class PluralCondition
{
    private readonly PluralRelation[][] _orConditions;

    private PluralCondition(PluralRelation[][] orConditions) => _orConditions = orConditions;

    /// <summary>Gets whether the condition is empty (the "other" category, which matches every number).</summary>
    public bool IsEmpty => _orConditions.Length == 0;

    public bool Matches(in PluralOperands operands)
    {
        if (IsEmpty)
            return true;

        foreach (var andConditions in _orConditions)
        {
            var result = true;
            foreach (var relation in andConditions)
            {
                if (!relation.Matches(operands))
                {
                    result = false;
                    break;
                }
            }

            if (result)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Parses a condition: <c>and_condition ('or' and_condition)*</c>, <c>and_condition = relation ('and' relation)*</c>,
    /// <c>relation = operand ('%' value)? ('=' | '!=') (value | value '..' value) (',' ...)*</c>.
    /// </summary>
    public static PluralCondition Parse(string text)
    {
        var tokens = text.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        var position = 0;
        var orConditions = new List<PluralRelation[]>();
        if (tokens.Length == 0)
            return new PluralCondition([]);

        while (true)
        {
            var andConditions = new List<PluralRelation>();
            while (true)
            {
                andConditions.Add(ParseRelation());
                if (position < tokens.Length && tokens[position] is "and")
                {
                    position++;
                    continue;
                }

                break;
            }

            orConditions.Add([.. andConditions]);
            if (position < tokens.Length && tokens[position] is "or")
            {
                position++;
                continue;
            }

            break;
        }

        if (position != tokens.Length)
            throw new FormatException("Invalid plural rule: " + text);

        return new PluralCondition([.. orConditions]);

        PluralRelation ParseRelation()
        {
            var operand = Next();
            if (operand is not ("n" or "i" or "v" or "w" or "f" or "t" or "c" or "e"))
                throw new FormatException("Invalid plural operand in: " + text);

            ulong modulus = 0;
            var op = Next();
            if (op is "%")
            {
                modulus = ulong.Parse(Next(), NumberStyles.None, CultureInfo.InvariantCulture);
                op = Next();
            }

            var negated = op switch
            {
                "=" => false,
                "!=" => true,
                _ => throw new FormatException("Invalid plural relation in: " + text),
            };

            var ranges = new List<(ulong Start, ulong End)>();
            foreach (var item in Next().Split(','))
            {
                var separator = item.IndexOf("..", StringComparison.Ordinal);
                if (separator < 0)
                {
                    var value = ulong.Parse(item, NumberStyles.None, CultureInfo.InvariantCulture);
                    ranges.Add((value, value));
                }
                else
                {
                    ranges.Add((ulong.Parse(item.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture), ulong.Parse(item.AsSpan(separator + 2), NumberStyles.None, CultureInfo.InvariantCulture)));
                }
            }

            return new PluralRelation(operand[0], modulus, negated, [.. ranges]);
        }

        string Next() => position < tokens.Length ? tokens[position++] : throw new FormatException("Invalid plural rule: " + text);
    }
}
