using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Html.Parsing;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the input stream of the HTML tokenizer: characters that are inserted in chunks before the rest of the input,
/// as <c>document.write()</c> does, give the tokens and the parse errors of the whole input.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int HtmlTokenizerMaxLength = 512;

    private static IEnumerable<(string Name, byte[] Data)> GetHtmlTokenizerSeeds()
    {
        var inputs = new[]
        {
            "a\r\nb\r\r\nc<p title=\"x\r\ny\">&amp;&notit;&#x80;</p>\r",
            "<!DOCTYPE html PUBLIC \"-//W3C//DTD HTML 3.2//EN\"x><!--a--!>b<!-- --><?a b?><![CDATA[x]]></ >",
            "<script><!--<script>a</script>--></script><title>&lt;</titl></title>\0\u0001\uFFFF\U0001FFFF",
            "<a b=c b=d/e='f'g=\"h\"i></a j><a =<\r\n",
            "<a b='&a&amp&ampx&amp;&notit;&notin;&#x80;&#99999999;&#;&' c=&lt d=\"&lt=\">&notit;&notin;&no",
            "<!-- - -- --!><!---><!----!-->x<!--<!--><!-- <!- <!-- --><!--a--!",
            "<!doctypehtml><!DOCTYPE a SYSTEM 'b'><!DOCTYPE a PUBLIC \"b\" 'c' d><!DOCTYP><!doctype",
            "<![CDATA[a]b]]c]]]]><![CDATA[\r\n]]><![CDAT",
            "<script><!--a--b<script >c</scriptx></script >--d</script a='b'>e</scrip",
            "<?a b='c'?d?><?><??><?xml a?",
            "<a b='&a&&b& &a;&page=&\r\n&é' c=\"&l&'&n&\" d=&a&b= e>&a& &&b&<&\0&l\r&n",
            "<!--- - -a-\r\n-\0-<-<<!a<!-b<-\r-- -<!-- --><!-- <--><!a--b\r\n> - -",
            "<script><!--- - -\r\n-\0-<-<a<script>- - -\0-<-<a</script>- - --> - </script>",
            "<![CDATA[] ]a]\r\n]\0]\r]] ]> ]]]>",
        };
        for (var i = 0; i < inputs.Length; i++)
        {
            foreach (var length in new byte[] { 0, 1, 4 })
            {
                yield return ($"tokenizer-{i}-{length}", [length, 7, .. Encoding.UTF8.GetBytes(inputs[i])]);
            }
        }
    }

    [FuzzTarget("webplatform-html-tokenizer", MaxLength = HtmlTokenizerMaxLength)]
    [FuzzSeedSource(nameof(GetHtmlTokenizerSeeds))]
    [FuzzDictionary(nameof(HtmlTokens))]
    public static void HtmlTokenizerInput(byte chunkLengthByte, byte lastChunkLength, string input)
    {
        if (input.Length > HtmlTokenizerMaxLength)
            return;

        var chunkLength = chunkLengthByte % 16 + 1;
        var lastChunkStart = Math.Max(0, input.Length - lastChunkLength);
        if (IsInSurrogatePair(lastChunkStart))
        {
            lastChunkStart--;
        }

        foreach (var (state, isInForeignContent) in new[] { (TokenizerState.Data, false), (TokenizerState.Data, true), (TokenizerState.Rcdata, false), (TokenizerState.Rawtext, false), (TokenizerState.ScriptData, false) })
        {
            var (expectedTokens, expectedErrors, _) = Tokenize(inChunks: false);
            var (tokens, errors, splitsLineEnd) = Tokenize(inChunks: true);

            // Without errors, the tokenizer reads more characters at once
            FuzzAssert.Equal(expectedTokens, Tokenize(inChunks: false, reportErrors: false).Tokens, $"The input gives other tokens without errors in the {state} state");
            FuzzAssert.Equal(expectedTokens, Tokenize(inChunks: true, reportErrors: false).Tokens, $"The input inserted in chunks of {chunkLength} characters before the character {lastChunkStart} gives other tokens without errors in the {state} state");
            FuzzAssert.Equal(expectedTokens, tokens, $"The input inserted in chunks of {chunkLength} characters before the character {lastChunkStart} gives other tokens in the {state} state");

            // An error at the carriage return that ends a chunk is reported before the line feed of the next chunk is known
            if (!splitsLineEnd)
            {
                FuzzAssert.Equal(expectedErrors, errors, $"The input inserted in chunks of {chunkLength} characters before the character {lastChunkStart} gives other errors in the {state} state");
            }

            (string Tokens, string Errors, bool SplitsLineEnd) Tokenize(bool inChunks, bool reportErrors = true)
            {
                var hasSplitLineEnd = false;
                var result = new StringBuilder();
                var parseErrors = new StringBuilder();
                var locator = new HtmlParseErrorLocator();
                var tokenizer = new HtmlTokenizer(inChunks ? input[lastChunkStart..] : input, reportErrors ? AddError : null, new NameTable()) { State = state, LastStartTagName = "script", IsAdjustedCurrentNodeInForeignContent = () => isInForeignContent };
                if (inChunks)
                {
                    tokenizer.StopFromEnd = input.Length - lastChunkStart;
                    for (int start = 0, end; start < lastChunkStart; start = end)
                    {
                        end = Math.Min(start + chunkLength, lastChunkStart);
                        if (IsInSurrogatePair(end))
                        {
                            end++;
                        }

                        hasSplitLineEnd |= input[end - 1] == '\r' && end < input.Length && input[end] == '\n';
                        tokenizer.Insert(input.Length - lastChunkStart, input[start..end]);
                        ReadTokens();
                    }

                    tokenizer.StopFromEnd = null;
                }

                ReadTokens();
                FuzzAssert.Equal(input.Length, tokenizer.InputLength, "The length of the input stream is the one of its characters");
                FuzzAssert.Equal(0, tokenizer.PositionFromEnd, "The input is consumed");
                return (result.ToString(), parseErrors.ToString(), hasSplitLineEnd);

                void AddError(HtmlParseErrorInfo error)
                {
                    var parseError = error.ToParseError(locator);
                    parseErrors.Append(CultureInfo.InvariantCulture, $"{parseError.Code}@{parseError.Offset}:{parseError.Line}:{parseError.Column}\n");
                }

                void ReadTokens()
                {
                    while (tokenizer.NextToken() is not (HtmlTokenType.None or HtmlTokenType.EndOfFile))
                    {
                        if (tokenizer.TokenType is HtmlTokenType.Characters)
                        {
                            result.Append(tokenizer.Characters);
                            continue;
                        }

                        result.Append('[').Append(tokenizer.TokenType).Append(' ');
                        switch (tokenizer.TokenType)
                        {
                            case HtmlTokenType.StartTag:
                            case HtmlTokenType.EndTag:
                                result.Append(tokenizer.Tag!.Name).Append(tokenizer.Tag.SelfClosing);
                                foreach (var attribute in tokenizer.Tag.Attributes)
                                {
                                    result.Append(' ').Append(attribute.Name).Append('=').Append(attribute.Value);
                                }

                                break;
                            case HtmlTokenType.Comment:
                                result.Append(tokenizer.CommentData);
                                break;
                            case HtmlTokenType.Doctype:
                                result.AppendJoin('|', tokenizer.DoctypeName, tokenizer.DoctypePublicId, tokenizer.DoctypeSystemId, tokenizer.DoctypeForceQuirks);
                                break;
                            case HtmlTokenType.ProcessingInstruction:
                                result.AppendJoin('|', tokenizer.ProcessingInstructionTarget, tokenizer.ProcessingInstructionData);
                                break;
                        }

                        result.Append(']');
                    }
                }
            }
        }

        // The halves of a surrogate pair are in the same chunk: a decoder does not split them
        bool IsInSurrogatePair(int index) => index > 0 && index < input.Length && char.IsSurrogatePair(input[index - 1], input[index]);
    }
}
