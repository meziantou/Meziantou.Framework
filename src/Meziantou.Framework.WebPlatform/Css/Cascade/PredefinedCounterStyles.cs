namespace Meziantou.Framework.WebPlatform.Css.Cascade;

/// <summary>
/// The predefined counter styles that are defined by @counter-style rules (https://drafts.csswg.org/css-counter-styles-3/#predefined-counters):
/// the numeric, alphabetic, symbolic and fixed styles of the specification, nko-ordinal (whose dots are added by
/// <see cref="CounterStyleSystem.NkoOrdinal"/>), then the ones of the Ready-made Counter Styles document
/// (https://www.w3.org/TR/predefined-counter-styles/), in its order. The longhand East Asian styles and ethiopic-numeric have
/// their own algorithm (see <see cref="CounterStyle"/>).
/// </summary>
/// <remarks>
/// The symbols are written with escapes. The symbols of disclosure-open and disclosure-closed depend on the writing mode and
/// on the direction: the ones of the style sheet are those of a horizontal left-to-right text.
/// The style sheet embedded in the Ready-made Counter Styles document loses the space of the suffix of urdu (it ends the escape
/// before it): the suffix is the one of the rule that the document shows, as in the web-platform-tests.
/// </remarks>
internal static class PredefinedCounterStyles
{
    public const string StyleSheet = """
        @counter-style decimal {
            system: numeric;
            symbols: '0' '1' '2' '3' '4' '5' '6' '7' '8' '9';
        }
        @counter-style decimal-leading-zero {
            system: extends decimal;
            pad: 2 '0';
        }
        @counter-style arabic-indic {
            system: numeric;
            symbols: "\660" "\661" "\662" "\663" "\664" "\665" "\666" "\667" "\668" "\669";
        }
        @counter-style armenian {
            system: additive;
            range: 1 9999;
            additive-symbols:
                9000 \554, 8000 \553, 7000 \552, 6000 \551, 5000 \550, 4000 \54F, 3000 \54E, 2000 \54D, 1000 \54C, 900 \54B, 800 \54A,
                700 \549, 600 \548, 500 \547, 400 \546, 300 \545, 200 \544, 100 \543, 90 \542, 80 \541, 70 \540, 60 \53F, 50 \53E,
                40 \53D, 30 \53C, 20 \53B, 10 \53A, 9 \539, 8 \538, 7 \537, 6 \536, 5 \535, 4 \534, 3 \533, 2 \532, 1 \531;
        }
        @counter-style upper-armenian {
            system: extends armenian;
        }
        @counter-style lower-armenian {
            system: additive;
            range: 1 9999;
            additive-symbols:
                9000 "\584", 8000 "\583", 7000 "\582", 6000 "\581", 5000 "\580", 4000 "\57F", 3000 "\57E", 2000 "\57D", 1000 "\57C",
                900 "\57B", 800 "\57A", 700 "\579", 600 "\578", 500 "\577", 400 "\576", 300 "\575", 200 "\574", 100 "\573", 90 "\572",
                80 "\571", 70 "\570", 60 "\56F", 50 "\56E", 40 "\56D", 30 "\56C", 20 "\56B", 10 "\56A", 9 "\569", 8 "\568", 7 "\567",
                6 "\566", 5 "\565", 4 "\564", 3 "\563", 2 "\562", 1 "\561";
        }
        @counter-style bengali {
            system: numeric;
            symbols: "\9E6" "\9E7" "\9E8" "\9E9" "\9EA" "\9EB" "\9EC" "\9ED" "\9EE" "\9EF";
        }
        @counter-style cambodian {
            system: numeric;
            symbols: "\17E0" "\17E1" "\17E2" "\17E3" "\17E4" "\17E5" "\17E6" "\17E7" "\17E8" "\17E9";
        }
        @counter-style khmer {
            system: extends cambodian;
        }
        @counter-style cjk-decimal {
            system: numeric;
            range: 0 infinite;
            symbols: \3007  \4E00  \4E8C  \4E09  \56DB  \4E94  \516D  \4E03  \516B  \4E5D;
            suffix: "\3001";
        }
        @counter-style devanagari {
            system: numeric;
            symbols: "\966" "\967" "\968" "\969" "\96A" "\96B" "\96C" "\96D" "\96E" "\96F";
        }
        @counter-style georgian {
            system: additive;
            range: 1 19999;
            additive-symbols:
                10000 \10F5, 9000 \10F0, 8000 \10EF, 7000 \10F4, 6000 \10EE, 5000 \10ED, 4000 \10EC, 3000 \10EB, 2000 \10EA, 1000 \10E9,
                900 \10E8, 800 \10E7, 700 \10E6, 600 \10E5, 500 \10E4, 400 \10F3, 300 \10E2, 200 \10E1, 100 \10E0, 90 \10DF, 80 \10DE,
                70 \10DD, 60 \10F2, 50 \10DC, 40 \10DB, 30 \10DA, 20 \10D9, 10 \10D8, 9 \10D7, 8 \10F1, 7 \10D6, 6 \10D5, 5 \10D4,
                4 \10D3, 3 \10D2, 2 \10D1, 1 \10D0;
        }
        @counter-style gujarati {
            system: numeric;
            symbols: "\AE6" "\AE7" "\AE8" "\AE9" "\AEA" "\AEB" "\AEC" "\AED" "\AEE" "\AEF";
        }
        @counter-style gurmukhi {
            system: numeric;
            symbols: "\A66" "\A67" "\A68" "\A69" "\A6A" "\A6B" "\A6C" "\A6D" "\A6E" "\A6F";
        }
        @counter-style hebrew {
            system: additive;
            range: 1 999999;
            additive-symbols:
                10000 \5D9\5F3, 9000 \5D8\5F3, 8000 \5D7\5F3, 7000 \5D6\5F3, 6000 \5D5\5F3, 5000 \5D4\5F3, 4000 \5D3\5F3, 3000 \5D2\5F3,
                2000 \5D1\5F3, 1000 \5D0\5F3, 400 \5EA, 300 \5E9, 200 \5E8, 100 \5E7, 90 \5E6, 80 \5E4, 70 \5E2, 60 \5E1, 50 \5E0,
                40 \5DE, 30 \5DC, 20 \5DB, 19 \5D9\5D8, 18 \5D9\5D7, 17 \5D9\5D6, 16 \5D8\5D6, 15 \5D8\5D5, 10 \5D9, 9 \5D8, 8 \5D7,
                7 \5D6, 6 \5D5, 5 \5D4, 4 \5D3, 3 \5D2, 2 \5D1, 1 \5D0;
        }
        @counter-style kannada {
            system: numeric;
            symbols: "\CE6" "\CE7" "\CE8" "\CE9" "\CEA" "\CEB" "\CEC" "\CED" "\CEE" "\CEF";
        }
        @counter-style lao {
            system: numeric;
            symbols: "\ED0" "\ED1" "\ED2" "\ED3" "\ED4" "\ED5" "\ED6" "\ED7" "\ED8" "\ED9";
        }
        @counter-style malayalam {
            system: numeric;
            symbols: "\D66" "\D67" "\D68" "\D69" "\D6A" "\D6B" "\D6C" "\D6D" "\D6E" "\D6F";
        }
        @counter-style mongolian {
            system: numeric;
            symbols: "\1810" "\1811" "\1812" "\1813" "\1814" "\1815" "\1816" "\1817" "\1818" "\1819";
        }
        @counter-style myanmar {
            system: numeric;
            symbols: "\1040" "\1041" "\1042" "\1043" "\1044" "\1045" "\1046" "\1047" "\1048" "\1049";
        }
        @counter-style oriya {
            system: numeric;
            symbols: "\B66" "\B67" "\B68" "\B69" "\B6A" "\B6B" "\B6C" "\B6D" "\B6E" "\B6F";
        }
        @counter-style persian {
            system: numeric;
            symbols: "\6F0" "\6F1" "\6F2" "\6F3" "\6F4" "\6F5" "\6F6" "\6F7" "\6F8" "\6F9";
        }
        @counter-style lower-roman {
            system: additive;
            range: 1 3999;
            additive-symbols: 1000 m, 900 cm, 500 d, 400 cd, 100 c, 90 xc, 50 l, 40 xl, 10 x, 9 ix, 5 v, 4 iv, 1 i;
        }
        @counter-style upper-roman {
            system: additive;
            range: 1 3999;
            additive-symbols: 1000 M, 900 CM, 500 D, 400 CD, 100 C, 90 XC, 50 L, 40 XL, 10 X, 9 IX, 5 V, 4 IV, 1 I;
        }
        @counter-style tamil {
            system: numeric;
            symbols: "\BE6" "\BE7" "\BE8" "\BE9" "\BEA" "\BEB" "\BEC" "\BED" "\BEE" "\BEF";
        }
        @counter-style telugu {
            system: numeric;
            symbols: "\C66" "\C67" "\C68" "\C69" "\C6A" "\C6B" "\C6C" "\C6D" "\C6E" "\C6F";
        }
        @counter-style thai {
            system: numeric;
            symbols: "\E50" "\E51" "\E52" "\E53" "\E54" "\E55" "\E56" "\E57" "\E58" "\E59";
        }
        @counter-style tibetan {
            system: numeric;
            symbols: "\F20" "\F21" "\F22" "\F23" "\F24" "\F25" "\F26" "\F27" "\F28" "\F29";
        }
        @counter-style lower-alpha {
            system: alphabetic;
            symbols: a b c d e f g h i j k l m n o p q r s t u v w x y z;
        }
        @counter-style lower-latin {
            system: extends lower-alpha;
        }
        @counter-style upper-alpha {
            system: alphabetic;
            symbols: A B C D E F G H I J K L M N O P Q R S T U V W X Y Z;
        }
        @counter-style upper-latin {
            system: extends upper-alpha;
        }
        @counter-style lower-greek {
            system: alphabetic;
            symbols:
                "\3B1" "\3B2" "\3B3" "\3B4" "\3B5" "\3B6" "\3B7" "\3B8" "\3B9" "\3BA" "\3BB" "\3BC" "\3BD" "\3BE" "\3BF" "\3C0" "\3C1"
                "\3C3" "\3C4" "\3C5" "\3C6" "\3C7" "\3C8" "\3C9";
        }
        @counter-style hiragana {
            system: alphabetic;
            symbols:
                "\3042" "\3044" "\3046" "\3048" "\304A" "\304B" "\304D" "\304F" "\3051" "\3053" "\3055" "\3057" "\3059" "\305B" "\305D"
                "\305F" "\3061" "\3064" "\3066" "\3068" "\306A" "\306B" "\306C" "\306D" "\306E" "\306F" "\3072" "\3075" "\3078" "\307B"
                "\307E" "\307F" "\3080" "\3081" "\3082" "\3084" "\3086" "\3088" "\3089" "\308A" "\308B" "\308C" "\308D" "\308F" "\3090"
                "\3091" "\3092" "\3093";
            suffix: "\003001";
        }
        @counter-style hiragana-iroha {
            system: alphabetic;
            symbols:
                "\3044" "\308D" "\306F" "\306B" "\307B" "\3078" "\3068" "\3061" "\308A" "\306C" "\308B" "\3092" "\308F" "\304B" "\3088"
                "\305F" "\308C" "\305D" "\3064" "\306D" "\306A" "\3089" "\3080" "\3046" "\3090" "\306E" "\304A" "\304F" "\3084" "\307E"
                "\3051" "\3075" "\3053" "\3048" "\3066" "\3042" "\3055" "\304D" "\3086" "\3081" "\307F" "\3057" "\3091" "\3072" "\3082"
                "\305B" "\3059";
            suffix: "\003001";
        }
        @counter-style katakana {
            system: alphabetic;
            symbols:
                "\30A2" "\30A4" "\30A6" "\30A8" "\30AA" "\30AB" "\30AD" "\30AF" "\30B1" "\30B3" "\30B5" "\30B7" "\30B9" "\30BB" "\30BD"
                "\30BF" "\30C1" "\30C4" "\30C6" "\30C8" "\30CA" "\30CB" "\30CC" "\30CD" "\30CE" "\30CF" "\30D2" "\30D5" "\30D8" "\30DB"
                "\30DE" "\30DF" "\30E0" "\30E1" "\30E2" "\30E4" "\30E6" "\30E8" "\30E9" "\30EA" "\30EB" "\30EC" "\30ED" "\30EF" "\30F0"
                "\30F1" "\30F2" "\30F3";
            suffix: "\003001";
        }
        @counter-style katakana-iroha {
            system: alphabetic;
            symbols:
                "\30A4" "\30ED" "\30CF" "\30CB" "\30DB" "\30D8" "\30C8" "\30C1" "\30EA" "\30CC" "\30EB" "\30F2" "\30EF" "\30AB" "\30E8"
                "\30BF" "\30EC" "\30BD" "\30C4" "\30CD" "\30CA" "\30E9" "\30E0" "\30A6" "\30F0" "\30CE" "\30AA" "\30AF" "\30E4" "\30DE"
                "\30B1" "\30D5" "\30B3" "\30A8" "\30C6" "\30A2" "\30B5" "\30AD" "\30E6" "\30E1" "\30DF" "\30B7" "\30F1" "\30D2" "\30E2"
                "\30BB" "\30B9";
            suffix: "\003001";
        }
        @counter-style disc {
            system: cyclic;
            symbols: \2022;
            suffix: " ";
        }
        @counter-style circle {
            system: cyclic;
            symbols: \25E6;
            suffix: " ";
        }
        @counter-style square {
            system: cyclic;
            symbols: \25AA;
            suffix: " ";
        }
        @counter-style disclosure-open {
            system: cyclic;
            symbols: "\25BE";
            suffix: " ";
        }
        @counter-style disclosure-closed {
            system: cyclic;
            symbols: "\25B8";
            suffix: " ";
        }
        @counter-style cjk-earthly-branch {
            system: fixed;
            symbols: "\5B50" "\4E11" "\5BC5" "\536F" "\8FB0" "\5DF3" "\5348" "\672A" "\7533" "\9149" "\620C" "\4EA5";
            suffix: "\003001";
            fallback: cjk-decimal;
        }
        @counter-style cjk-heavenly-stem {
            system: fixed;
            symbols: "\7532" "\4E59" "\4E19" "\4E01" "\620A" "\5DF1" "\5E9A" "\8F9B" "\58EC" "\7678";
            suffix: "\003001";
            fallback: cjk-decimal;
        }
        @counter-style nko-ordinal {
            system: numeric;
            symbols: "\7C0" "\7C1" "\7C2" "\7C3" "\7C4" "\7C5" "\7C6" "\7C7" "\7C8" "\7C9";
            suffix: " - ";
        }
        @counter-style adlam {
            system: numeric;
            symbols: "\1E950" "\1E951" "\1E952" "\1E953" "\1E954" "\1E955" "\1E956" "\1E957" "\1E958" "\1E959";
        }
        @counter-style arabic-abjad {
            system: fixed;
            symbols:
                "\627" "\628" "\62C" "\62F" "\647\200D" "\648" "\632" "\62D" "\637" "\64A" "\643" "\644" "\645" "\646" "\633" "\639"
                "\641" "\635" "\642" "\631" "\634" "\62A" "\62B" "\62E" "\630" "\636" "\638" "\63A";
        }
        @counter-style kashmiri {
            system: alphabetic;
            symbols:
                "\627" "\622" "\628" "\67E" "\62A" "\679" "\62B" "\62C" "\686" "\62D" "\62E" "\62F" "\688" "\630" "\631" "\691" "\632"
                "\698" "\633" "\634" "\635" "\636" "\637" "\638" "\639" "\63A" "\641" "\642" "\6A9" "\6AF" "\644" "\645" "\646" "\6BA"
                "\648" "\6C1" "\6BE" "\621" "\6CC" "\6D2" "\6C4" "\620";
            suffix: ") ";
        }
        @counter-style maghrebi-abjad {
            system: fixed;
            symbols:
                "\627" "\628" "\62C" "\62F" "\647\200D" "\648" "\632" "\62D" "\637" "\64A" "\643" "\644" "\645" "\646" "\636" "\639"
                "\641" "\635" "\642" "\631" "\633" "\62A" "\62B" "\62E" "\630" "\638" "\63A" "\634";
        }
        @counter-style persian-abjad {
            system: fixed;
            symbols:
                "\627" "\628" "\62C" "\62F" "\647\200D" "\648" "\632" "\62D" "\637" "\6CC" "\6A9" "\644" "\645" "\646" "\633" "\639"
                "\641" "\635" "\642" "\631" "\634" "\62A" "\62B" "\62E" "\630" "\636" "\638" "\63A";
        }
        @counter-style persian-alphabetic {
            system: fixed;
            symbols:
                "\627" "\628" "\67E" "\62A" "\62B" "\62C" "\686" "\62D" "\62E" "\62F" "\630" "\631" "\632" "\698" "\633" "\634" "\635"
                "\636" "\637" "\638" "\639" "\63A" "\641" "\642" "\6A9" "\6AF" "\644" "\645" "\646" "\648" "\647\200D" "\6CC";
        }
        @counter-style urdu {
            system: numeric;
            symbols: "\6F0" "\6F1" "\6F2" "\6F3" "\6F4" "\6F5" "\6F6" "\6F7" "\6F8" "\6F9";
            suffix: "\6D4  ";
        }
        @counter-style urdu-alphabetic {
            system: fixed;
            symbols:
                "\627" "\628" "\67E" "\62A" "\679" "\62B" "\62C" "\686" "\62D" "\62E" "\62F" "\688" "\630" "\631" "\691" "\632" "\698"
                "\633" "\634" "\635" "\636" "\637" "\638" "\639" "\63A" "\641" "\642" "\6A9" "\6AF" "\644" "\645" "\646" "\6BA" "\648"
                "\6C1" "\6BE" "\621" "\6CC";
        }
        @counter-style urdu-abjad {
            system: fixed;
            symbols:
                "\627" "\628" "\62C" "\62F" "\6C1" "\648" "\632" "\62D" "\637" "\6CC" "\6A9" "\644" "\645" "\646" "\633" "\639" "\641"
                "\635" "\642" "\631" "\634" "\62A" "\62B" "\62E" "\630" "\636" "\638" "\63A";
        }
        @counter-style balinese {
            system: numeric;
            symbols: "\1B50" "\1B51" "\1B52" "\1B53" "\1B54" "\1B55" "\1B56" "\1B57" "\1B58" "\1B59";
        }
        @counter-style bamum {
            system: numeric;
            symbols: "\A6EF" "\A6E6" "\A6E7" "\A6E8" "\A6E9" "\A6EA" "\A6EB" "\A6EC" "\A6ED" "\A6EE";
        }
        @counter-style bangla {
            system: alphabetic;
            symbols:
                "\995" "\996" "\997" "\998" "\999" "\99A" "\99B" "\99C" "\99D" "\99E" "\99F" "\9A0" "\9A1" "\9A1\9BC" "\9A2"
                "\9A2\9BC" "\9A3" "\9A4" "\9CE" "\9A5" "\9A6" "\9A7" "\9A8" "\9AA" "\9AB" "\9AC" "\9AD" "\9AE" "\9AF" "\9AF\9BC"
                "\9B0" "\9B2" "\9B6" "\9B7" "\9B8" "\9B9";
            suffix: ") ";
        }
        @counter-style zhuyin {
            system: alphabetic;
            symbols:
                "\3105" "\3106" "\3107" "\3108" "\3109" "\310A" "\310B" "\310C" "\310D" "\310E" "\310F" "\3110" "\3111" "\3112"
                "\3113" "\3114" "\3115" "\3116" "\3117" "\3118" "\3119" "\311A" "\311B" "\311C" "\311D" "\311E" "\311F" "\3120"
                "\3121" "\3122" "\3123" "\3124" "\3125" "\3126" "\3127" "\3128" "\3129";
            suffix: "\3001";
        }
        @counter-style lower-belorussian {
            system: alphabetic;
            symbols:
                "\430" "\431" "\432" "\433" "\434" "\435" "\451" "\436" "\437" "\456" "\439" "\43A" "\43B" "\43C" "\43D" "\43E" "\43F"
                "\440" "\441" "\442" "\443" "\45E" "\444" "\445" "\446" "\447" "\448" "\44B" "\44C" "\44D" "\44E" "\44F";
            suffix: ") ";
        }
        @counter-style upper-belorussian {
            system: alphabetic;
            symbols:
                "\410" "\411" "\412" "\413" "\414" "\415" "\401" "\416" "\417" "\406" "\419" "\41A" "\41B" "\41C" "\41D" "\41E" "\41F"
                "\420" "\421" "\422" "\423" "\40E" "\424" "\425" "\426" "\427" "\428" "\42B" "\42C" "\42D" "\42E" "\42F";
        }
        @counter-style lower-bulgarian {
            system: alphabetic;
            symbols:
                "\430" "\431" "\432" "\433" "\434" "\435" "\436" "\437" "\438" "\439" "\43A" "\43B" "\43C" "\43D" "\43E" "\43F" "\440"
                "\441" "\442" "\443" "\444" "\445" "\446" "\447" "\448" "\449" "\44A" "\44C" "\44E" "\44F";
            suffix: ") ";
        }
        @counter-style upper-bulgarian {
            system: alphabetic;
            symbols:
                "\410" "\411" "\412" "\413" "\414" "\415" "\416" "\417" "\418" "\419" "\41A" "\41B" "\41C" "\41D" "\41E" "\41F" "\420"
                "\421" "\422" "\423" "\424" "\425" "\426" "\427" "\428" "\429" "\42A" "\42C" "\42E" "\42F";
        }
        @counter-style lower-macedonian {
            system: alphabetic;
            symbols:
                "\430" "\431" "\432" "\433" "\434" "\453" "\435" "\436" "\437" "\455" "\438" "\458" "\43A" "\43B" "\459" "\43C" "\43D"
                "\45A" "\43E" "\43F" "\440" "\441" "\442" "\45C" "\443" "\444" "\445" "\446" "\447" "\45F" "\448";
            suffix: ") ";
        }
        @counter-style upper-macedonian {
            system: alphabetic;
            symbols:
                "\410" "\411" "\412" "\413" "\414" "\403" "\415" "\416" "\417" "\405" "\418" "\408" "\41A" "\41B" "\409" "\41C" "\41D"
                "\40A" "\41E" "\41F" "\420" "\421" "\422" "\40C" "\423" "\424" "\425" "\426" "\427" "\40F" "\428";
        }
        @counter-style lower-russian {
            system: alphabetic;
            symbols:
                "\430" "\431" "\432" "\433" "\434" "\435" "\436" "\437" "\438" "\43A" "\43B" "\43C" "\43D" "\43E" "\43F" "\440" "\441"
                "\442" "\443" "\444" "\445" "\446" "\447" "\448" "\449" "\44D" "\44E" "\44F";
            suffix: ") ";
        }
        @counter-style upper-russian {
            system: alphabetic;
            symbols:
                "\410" "\411" "\412" "\413" "\414" "\415" "\416" "\417" "\418" "\41A" "\41B" "\41C" "\41D" "\41E" "\41F" "\420" "\421"
                "\422" "\423" "\424" "\425" "\426" "\427" "\428" "\429" "\42D" "\42E" "\42F";
        }
        @counter-style lower-russian-full {
            system: alphabetic;
            symbols:
                "\430" "\431" "\432" "\433" "\434" "\435" "\451" "\436" "\437" "\438" "\439" "\43A" "\43B" "\43C" "\43D" "\43E" "\43F"
                "\440" "\441" "\442" "\443" "\444" "\445" "\446" "\447" "\448" "\449" "\44A" "\44B" "\44C" "\44D" "\44E" "\44F";
            suffix: ") ";
        }
        @counter-style upper-russian-full {
            system: alphabetic;
            symbols:
                "\410" "\411" "\412" "\413" "\414" "\415" "\401" "\416" "\417" "\418" "\419" "\41A" "\41B" "\41C" "\41D" "\41E" "\41F"
                "\420" "\421" "\422" "\423" "\424" "\425" "\426" "\427" "\428" "\429" "\42A" "\42B" "\42C" "\42D" "\42E" "\42F";
        }
        @counter-style lower-serbian {
            system: alphabetic;
            symbols:
                "\430" "\431" "\432" "\433" "\434" "\452" "\435" "\436" "\437" "\438" "\458" "\43A" "\43B" "\459" "\43C" "\43D" "\45A"
                "\43E" "\43F" "\440" "\441" "\442" "\45B" "\443" "\444" "\445" "\446" "\447" "\45F" "\448";
            suffix: ") ";
        }
        @counter-style upper-serbian {
            system: alphabetic;
            symbols:
                "\410" "\411" "\412" "\413" "\414" "\402" "\415" "\416" "\417" "\418" "\408" "\41A" "\41B" "\409" "\41C" "\41D" "\40A"
                "\41E" "\41F" "\420" "\421" "\422" "\40B" "\423" "\424" "\425" "\426" "\427" "\40F" "\428";
        }
        @counter-style lower-ukrainian {
            system: alphabetic;
            symbols:
                "\430" "\431" "\432" "\433" "\434" "\435" "\454" "\436" "\437" "\438" "\456" "\43A" "\43B" "\43C" "\43D" "\43E" "\43F"
                "\440" "\441" "\442" "\443" "\444" "\445" "\446" "\447" "\448" "\44E" "\44F";
            suffix: ") ";
        }
        @counter-style upper-ukrainian {
            system: alphabetic;
            symbols:
                "\410" "\411" "\412" "\413" "\414" "\415" "\404" "\416" "\417" "\418" "\406" "\41A" "\41B" "\41C" "\41D" "\41E" "\41F"
                "\420" "\421" "\422" "\423" "\424" "\425" "\426" "\427" "\428" "\42E" "\42F";
        }
        @counter-style lower-ukrainian-full {
            system: alphabetic;
            symbols:
                "\430" "\431" "\432" "\433" "\491" "\434" "\435" "\454" "\436" "\437" "\438" "\456" "\457" "\439" "\43A" "\43B" "\43C"
                "\43D" "\43E" "\43F" "\440" "\441" "\442" "\443" "\444" "\445" "\446" "\447" "\448" "\449" "\44C" "\44E" "\44F";
            suffix: ") ";
        }
        @counter-style upper-ukrainian-full {
            system: alphabetic;
            symbols:
                "\410" "\411" "\412" "\413" "\490" "\414" "\415" "\404" "\416" "\417" "\418" "\406" "\407" "\419" "\41A" "\41B" "\41C"
                "\41D" "\41E" "\41F" "\420" "\421" "\422" "\423" "\424" "\425" "\426" "\427" "\428" "\429" "\42C" "\42E" "\42F";
        }
        @counter-style bodo {
            system: alphabetic;
            symbols:
                "\915" "\916" "\917" "\918" "\919" "\91A" "\91B" "\91C" "\91D" "\91E" "\91F" "\920" "\921" "\922" "\923" "\924" "\925"
                "\926" "\927" "\928" "\92A" "\92B" "\92C" "\92D" "\92E" "\92F" "\930" "\932" "\935" "\936" "\937" "\938" "\939";
            suffix: ") ";
        }
        @counter-style dogri {
            system: alphabetic;
            symbols:
                "\915" "\916" "\917" "\918" "\919" "\91A" "\91B" "\91C" "\91D" "\91E" "\91F" "\920" "\921" "\922" "\923" "\924" "\925"
                "\926" "\927" "\928" "\92A" "\92B" "\92C" "\92D" "\92E" "\92F" "\930" "\932" "\935" "\936" "\937" "\938" "\939";
            suffix: ") ";
        }
        @counter-style hindi {
            system: alphabetic;
            symbols:
                "\915" "\916" "\917" "\918" "\919" "\91A" "\91B" "\91C" "\91D" "\91E" "\91F" "\920" "\921" "\922" "\923" "\924" "\925"
                "\926" "\927" "\928" "\92A" "\92B" "\92C" "\92D" "\92E" "\92F" "\930" "\932" "\935" "\936" "\937" "\938" "\939";
        }
        @counter-style konkani {
            system: alphabetic;
            symbols:
                "\915" "\916" "\917" "\918" "\919" "\91A" "\91B" "\91C" "\91D" "\91E" "\91F" "\920" "\921" "\922" "\923" "\924" "\925"
                "\926" "\927" "\928" "\92A" "\92B" "\92C" "\92D" "\92E" "\92F" "\930" "\932" "\935" "\936" "\937" "\938" "\939"
                "\933";
            suffix: ") ";
        }
        @counter-style maithili {
            system: alphabetic;
            symbols:
                "\915" "\916" "\917" "\918" "\919" "\91A" "\91B" "\91C" "\91D" "\91E" "\91F" "\920" "\921" "\922" "\923" "\924" "\925"
                "\926" "\927" "\928" "\92A" "\92B" "\92C" "\92D" "\92E" "\92F" "\930" "\932" "\935" "\936" "\937" "\938" "\939";
            suffix: ") ";
        }
        @counter-style marathi {
            system: alphabetic;
            symbols:
                "\915" "\916" "\917" "\918" "\919" "\91A" "\91B" "\91C" "\91D" "\91E" "\91F" "\920" "\921" "\922" "\923" "\924" "\925"
                "\926" "\927" "\928" "\92A" "\92B" "\92C" "\92D" "\92E" "\92F" "\930" "\932" "\935" "\936" "\937" "\938" "\939"
                "\933";
            suffix: ") ";
        }
        @counter-style sanskrit {
            system: alphabetic;
            symbols:
                "\915" "\916" "\917" "\918" "\919" "\91A" "\91B" "\91C" "\91D" "\91E" "\91F" "\920" "\921" "\922" "\923" "\924" "\925"
                "\926" "\927" "\928" "\92A" "\92B" "\92C" "\92D" "\92E" "\92F" "\930" "\932" "\935" "\936" "\937" "\938" "\939";
            suffix: ") ";
        }
        @counter-style sindhi {
            system: alphabetic;
            symbols:
                "\915" "\916" "\916\93C" "\917" "\97B" "\917\93C" "\918" "\919" "\91A" "\91B" "\91C" "\97C" "\91C\93C" "\91D" "\91E"
                "\91F" "\920" "\921" "\97E" "\921\93C" "\922" "\922\93C" "\923" "\924" "\925" "\926" "\927" "\928" "\92A" "\92B"
                "\92B\93C" "\92C" "\97F" "\92D" "\92E" "\92F" "\930" "\932" "\935" "\936" "\937" "\938" "\939";
            suffix: ") ";
        }
        @counter-style afar {
            system: alphabetic;
            symbols:
                "\1200" "\1208" "\1210" "\1218" "\1228" "\1230" "\1260" "\1270" "\1290" "\12A0" "\12A8" "\12C8" "\12D0" "\12E8"
                "\12F0" "\12F8" "\1308" "\1338" "\1348";
            suffix: "\1366";
        }
        @counter-style agaw {
            system: alphabetic;
            symbols:
                "\1200" "\1208" "\1210" "\1218" "\1228" "\1230" "\1238" "\1240" "\1250" "\1260" "\1268" "\1270" "\1278" "\1290"
                "\1298" "\1300" "\1308" "\1318" "\1320" "\1328" "\1330" "\1338" "\1348" "\1350";
            suffix: "\1366";
        }
        @counter-style ari {
            system: alphabetic;
            symbols:
                "\1200" "\1208" "\1218" "\1228" "\1230" "\1238" "\1260" "\1268" "\1270" "\1278" "\1290" "\1300" "\1308" "\1328"
                "\1340" "\1350";
            suffix: "\1366";
        }
        @counter-style blin {
            system: alphabetic;
            symbols:
                "\1200" "\1208" "\1210" "\1218" "\1230" "\1238" "\1228" "\1240" "\1250" "\1260" "\1270" "\1290" "\1300" "\1308"
                "\1318" "\1320" "\1328" "\1348" "\1278" "\1298" "\1338" "\1330" "\1350";
            suffix: "\1366";
        }
        @counter-style dizi {
            system: alphabetic;
            symbols:
                "\1200" "\1208" "\1218" "\1228" "\1230" "\1238" "\1240" "\1260" "\1270" "\1278" "\1290" "\1298" "\1300" "\1308"
                "\1320" "\1328" "\1338" "\1340" "\1348";
            suffix: "\1366";
        }
        @counter-style ethiopic-halehame {
            system: alphabetic;
            symbols:
                "\1200" "\1208" "\1210" "\1218" "\1220" "\1228" "\1230" "\1240" "\1260" "\1270" "\1280" "\1290" "\12A0" "\12A8"
                "\12C8" "\12D0" "\12D8" "\12E8" "\12F0" "\1308" "\1320" "\1330" "\1338" "\1340" "\1348" "\1350";
            suffix: "\1366";
        }
        @counter-style ethiopic-halehame-am {
            system: alphabetic;
            symbols:
                "\1200" "\1208" "\1210" "\1218" "\1220" "\1228" "\1230" "\1238" "\1240" "\1260" "\1270" "\1278" "\1280" "\1290"
                "\1298" "\12A0" "\12A8" "\12B8" "\12C8" "\12D0" "\12D8" "\12E0" "\12E8" "\12F0" "\1300" "\1308" "\1320" "\1328"
                "\1330" "\1338" "\1340" "\1348" "\1350";
            suffix: "\1366";
        }
        @counter-style ethiopic-halehame-ti-er {
            system: alphabetic;
            symbols:
                "\1200" "\1208" "\1210" "\1218" "\1228" "\1230" "\1238" "\1240" "\1250" "\1260" "\1270" "\1278" "\1290" "\1298"
                "\12A0" "\12A8" "\12B8" "\12C8" "\12D0" "\12D8" "\12E0" "\12E8" "\12F0" "\1300" "\1308" "\1320" "\1328" "\1330"
                "\1338" "\1348" "\1350";
            suffix: "\1366";
        }
        @counter-style ethiopic-halehame-ti-et {
            system: alphabetic;
            symbols:
                "\1200" "\1208" "\1210" "\1218" "\1220" "\1228" "\1230" "\1238" "\1240" "\1250" "\1260" "\1270" "\1278" "\1280"
                "\1290" "\1298" "\12A0" "\12A8" "\12B8" "\12C8" "\12D0" "\12D8" "\12E0" "\12E8" "\12F0" "\1300" "\1308" "\1320"
                "\1328" "\1330" "\1338" "\1340" "\1348" "\1350";
            suffix: "\1366";
        }
        @counter-style gedeo {
            system: alphabetic;
            symbols:
                "\1200" "\1208" "\1218" "\1228" "\1230" "\1238" "\1240" "\1260" "\1270" "\1278" "\1290" "\1300" "\1308" "\1320"
                "\1328" "\1330" "\1338" "\1348" "\1350";
            suffix: "\1366";
        }
        @counter-style gumuz {
            system: alphabetic;
            symbols:
                "\1200" "\1210" "\1208" "\1210" "\1218" "\1228" "\1230" "\1238" "\1240" "\1260" "\1268" "\1270" "\1278" "\1290"
                "\1298" "\1308" "\1328" "\1330" "\1340" "\1350";
            suffix: "\1366";
        }
        @counter-style hadiyya {
            system: alphabetic;
            symbols:
                "\1200" "\1208" "\1218" "\1228" "\1230" "\1238" "\1240" "\1260" "\1270" "\1278" "\1290" "\1300" "\1308" "\1320"
                "\1328" "\1330" "\1348" "\1350";
            suffix: "\1366";
        }
        @counter-style harari {
            system: alphabetic;
            symbols:
                "\1210" "\1208" "\1218" "\1228" "\1230" "\1238" "\1240" "\1260" "\1270" "\1278" "\1290" "\1298" "\1300" "\1308"
                "\1320" "\1328" "\1348";
            suffix: "\1366";
        }
        @counter-style kaffa {
            system: alphabetic;
            symbols:
                "\1200" "\1208" "\1210" "\1218" "\1220" "\1228" "\1230" "\1238" "\1240" "\1260" "\1270" "\1278" "\1280" "\1290"
                "\1300" "\1308" "\1320" "\1328" "\1330" "\1348" "\1350";
            suffix: "\1366";
        }
        @counter-style kebena {
            system: alphabetic;
            symbols:
                "\1200" "\1208" "\1218" "\1228" "\1230" "\1238" "\1240" "\1260" "\1270" "\1278" "\1290" "\1300" "\1308" "\1320"
                "\1328" "\1330" "\1348" "\1350";
            suffix: "\1366";
        }
        @counter-style kembata {
            system: alphabetic;
            symbols:
                "\1200" "\1208" "\1218" "\1228" "\1230" "\1238" "\1240" "\1260" "\1268" "\1270" "\1278" "\1290" "\1300" "\1308"
                "\1320" "\1328" "\1330" "\1348";
            suffix: "\1366";
        }
        @counter-style konso {
            system: alphabetic;
            symbols:
                "\1200" "\1208" "\1218" "\1228" "\1230" "\1238" "\1240" "\1260" "\1270" "\1278" "\1290" "\1298" "\1300" "\1348"
                "\1350";
            suffix: "\1366";
        }
        @counter-style kunama {
            system: alphabetic;
            symbols: "\1200" "\1208" "\1218" "\1228" "\1230" "\1238" "\1260" "\1270" "\1278" "\1290" "\1298" "\1300" "\1308";
            suffix: "\1366";
        }
        @counter-style meen {
            system: alphabetic;
            symbols:
                "\1200" "\1208" "\1218" "\1228" "\1230" "\1238" "\1240" "\1260" "\1270" "\1278" "\1280" "\1290" "\1298" "\1300"
                "\1308" "\1320" "\1328" "\1330" "\1350" "\1340";
            suffix: "\1366";
        }
        @counter-style oromo {
            system: alphabetic;
            symbols:
                "\1200" "\1208" "\1218" "\1228" "\1230" "\1238" "\1240" "\1260" "\1270" "\1278" "\1290" "\1298" "\12A0" "\12A8"
                "\12C8" "\12E8" "\12F0" "\12F8" "\1300" "\1308" "\1320" "\1328" "\1330" "\1338" "\1348";
            suffix: "\1366";
        }
        @counter-style saho {
            system: alphabetic;
            symbols:
                "\1200" "\1208" "\1210" "\1218" "\1228" "\1230" "\1240" "\1260" "\1270" "\1290" "\1308" "\1320" "\1328" "\1330"
                "\1338" "\1348";
            suffix: "\1366";
        }
        @counter-style sidama {
            system: alphabetic;
            symbols:
                "\1200" "\1208" "\1218" "\1228" "\1230" "\1238" "\1240" "\1260" "\1270" "\1278" "\1290" "\1298" "\12A0" "\12A8"
                "\12C8" "\12E8" "\12F0" "\12F8" "\1300" "\1308" "\1320" "\1328" "\1330" "\1338" "\1348";
            suffix: "\1366";
        }
        @counter-style silti {
            system: alphabetic;
            symbols:
                "\1200" "\1208" "\1218" "\1228" "\1230" "\1238" "\1240" "\1260" "\1270" "\1278" "\1290" "\1298" "\1300" "\1308"
                "\1320" "\1328" "\1330" "\1348";
            suffix: "\1366";
        }
        @counter-style tigre {
            system: alphabetic;
            symbols:
                "\1200" "\1208" "\1210" "\1218" "\1228" "\1230" "\1238" "\1240" "\1260" "\1270" "\1278" "\1290" "\12A0" "\12A8"
                "\12C8" "\12D0" "\12D8" "\12E8" "\12F0" "\1300" "\1308" "\1320" "\1328" "\1330" "\1338" "\1348" "\1350";
            suffix: "\1366";
        }
        @counter-style wolaita {
            system: alphabetic;
            symbols:
                "\1200" "\1208" "\1218" "\1228" "\1230" "\1238" "\1240" "\1260" "\1270" "\1278" "\1290" "\1298" "\1230" "\1308"
                "\1320" "\1328" "\1330" "\1338" "\1340" "\1348" "\1350";
            suffix: "\1366";
        }
        @counter-style yemsa {
            system: alphabetic;
            symbols:
                "\1200" "\1208" "\1218" "\1228" "\1230" "\1238" "\1240" "\1260" "\1268" "\1270" "\1278" "\1290" "\1298" "\1300"
                "\1308" "\1318" "\1320" "\1328" "\1330" "\1348" "\1350";
            suffix: "\1366";
        }
        @counter-style greek-lower-modern {
            system: additive;
            range: 1 999;
            additive-symbols:
                900 "\3E1", 800 "\3C9", 700 "\3C8", 600 "\3C7", 500 "\3C6", 400 "\3C5", 300 "\3C4", 200 "\3C3", 100 "\3C1", 90 "\3DF",
                80 "\3C0", 70 "\3BF", 60 "\3BE", 50 "\3BD", 40 "\3BC", 30 "\3BB", 20 "\3BA", 10 "\3B9", 9 "\3B8", 8 "\3B7", 7 "\3B6",
                6 "\3C3\3C4", 5 "\3B5", 4 "\3B4", 3 "\3B3", 2 "\3B2", 1 "\3B1";
        }
        @counter-style greek-upper-modern {
            system: additive;
            range: 1 999;
            additive-symbols:
                900 "\3E0", 800 "\3A9", 700 "\3A8", 600 "\3A7", 500 "\3A6", 400 "\3A5", 300 "\3A4", 200 "\3A3", 100 "\3A1", 90 "\3DE",
                80 "\3A0", 70 "\39F", 60 "\39E", 50 "\39D", 40 "\39C", 30 "\39B", 20 "\39A", 10 "\399", 9 "\398", 8 "\397", 7 "\396",
                6 "\3A3\3A4", 5 "\395", 4 "\394", 3 "\393", 2 "\392", 1 "\391";
        }
        @counter-style greek-lower-ancient {
            system: additive;
            range: 1 999;
            additive-symbols:
                900 "\3E1", 800 "\3C9", 700 "\3C8", 600 "\3C7", 500 "\3C6", 400 "\3C5", 300 "\3C4", 200 "\3C3", 100 "\3C1", 90 "\3DF",
                80 "\3C0", 70 "\3BF", 60 "\3BE", 50 "\3BD", 40 "\3BC", 30 "\3BB", 20 "\3BA", 10 "\3B9", 9 "\3B8", 8 "\3B7", 7 "\3B6",
                6 "\3DB", 5 "\3B5", 4 "\3B4", 3 "\3B3", 2 "\3B2", 1 "\3B1";
        }
        @counter-style greek-upper-ancient {
            system: additive;
            range: 1 999;
            additive-symbols:
                900 "\3E0", 800 "\3A9", 700 "\3A8", 600 "\3A7", 500 "\3A6", 400 "\3A5", 300 "\3A4", 200 "\3A3", 100 "\3A1", 90 "\3DE",
                80 "\3A0", 70 "\39F", 60 "\39E", 50 "\39D", 40 "\39C", 30 "\39B", 20 "\39A", 10 "\399", 9 "\398", 8 "\397", 7 "\396",
                6 "\3DA", 5 "\395", 4 "\394", 3 "\393", 2 "\392", 1 "\391";
        }
        @counter-style gujarati-alpha {
            system: alphabetic;
            symbols:
                "\A95" "\A96" "\A97" "\A98" "\A99" "\A9A" "\A9B" "\A9C" "\A9D" "\A9E" "\A9F" "\AA0" "\AA1" "\AA2" "\AA3" "\AA4" "\AA5"
                "\AA6" "\AA7" "\AA8" "\AAA" "\AAB" "\AAC" "\AAD" "\AAE" "\AAF" "\AB0" "\AB2" "\AB5" "\AB6" "\AB7" "\AB8" "\AB9"
                "\AB3";
            prefix: "( ";
            suffix: " ) ";
        }
        @counter-style punjabi {
            system: alphabetic;
            symbols:
                "\A73" "\A05" "\A72" "\A38" "\A39" "\A15" "\A16" "\A17" "\A18" "\A19" "\A1A" "\A1B" "\A1C" "\A1D" "\A1E" "\A1F" "\A20"
                "\A21" "\A22" "\A23" "\A24" "\A25" "\A26" "\A27" "\A28" "\A2A" "\A2B" "\A2C" "\A2D" "\A2E" "\A2F" "\A30" "\A32" "\A35"
                "\A5C";
            suffix: ") ";
        }
        @counter-style hanifi-rohingya {
            system: numeric;
            symbols: "\10D30" "\10D31" "\10D32" "\10D33" "\10D34" "\10D35" "\10D36" "\10D37" "\10D38" "\10D39";
        }
        @counter-style circled-ideograph {
            system: fixed;
            symbols: "\3280" "\3281" "\3282" "\3283" "\3284" "\3285" "\3286" "\3287" "\3288" "\3289";
            suffix: " ";
        }
        @counter-style parenthesized-ideograph {
            system: fixed;
            symbols: "\3220" "\3221" "\3222" "\3223" "\3224" "\3225" "\3226" "\3227" "\3228" "\3229";
            suffix: " ";
        }
        @counter-style cjk-tally-mark {
            system: additive;
            additive-symbols: 5 "\1D376", 4 "\1D375", 3 "\1D374", 2 "\1D373", 1 "\1D372";
            suffix: " ";
        }
        @counter-style cjk-stem-branch {
            system: cyclic;
            symbols:
                "\7532\5B50" "\4E59\4E11" "\4E19\5BC5" "\4E01\536F" "\620A\8FB0" "\5DF1\5DF3" "\5E9A\5348" "\8F9B\672A" "\58EC\7533"
                "\7678\9149" "\7532\620C" "\4E59\4EA5" "\4E19\5B50" "\4E01\4E11" "\620A\5BC5" "\5DF1\536F" "\5E9A\8FB0" "\8F9B\5DF3"
                "\58EC\5348" "\7678\672A" "\7532\7533" "\4E59\9149" "\4E19\620C" "\4E01\4EA5" "\620A\5B50" "\5DF1\4E11" "\5E9A\5BC5"
                "\8F9B\536F" "\58EC\8FB0" "\7678\5DF3" "\7532\5348" "\4E59\672A" "\4E19\7533" "\4E01\9149" "\620A\620C" "\5DF1\4EA5"
                "\5E9A\5B50" "\8F9B\4E11" "\58EC\5BC5" "\7678\536F" "\7532\8FB0" "\4E59\5DF3" "\4E19\5348" "\4E01\672A" "\620A\7533"
                "\5DF1\9149" "\5E9A\620C" "\8F9B\4EA5" "\58EC\5B50" "\7678\4E11" "\7532\5BC5" "\4E59\536F" "\4E19\8FB0" "\4E01\5DF3"
                "\620A\5348" "\5DF1\672A" "\5E9A\7533" "\8F9B\9149" "\58EC\620C" "\7678\4EA5";
            suffix: "\3001";
        }
        @counter-style circled-katakana {
            system: fixed;
            symbols:
                "\32D0" "\32D1" "\32D2" "\32D3" "\32D4" "\32D5" "\32D6" "\32D7" "\32D8" "\32D9" "\32DA" "\32DB" "\32DC" "\32DD"
                "\32DE" "\32DF" "\32E0" "\32E1" "\32E2" "\32E3" "\32E4" "\32E5" "\32E6" "\32E7" "\32E8" "\32E9" "\32EA" "\32EB"
                "\32EC" "\32ED" "\32EE" "\32EF" "\32F0" "\32F1" "\32F2" "\32F3" "\32F4" "\32F5" "\32F6" "\32F7" "\32F8" "\32F9"
                "\32FA" "\32FB" "\32FC" "\32FD" "\32FE";
            suffix: " ";
        }
        @counter-style javanese {
            system: numeric;
            symbols: "\A9D0" "\A9D1" "\A9D2" "\A9D3" "\A9D4" "\A9D5" "\A9D6" "\A9D7" "\A9D8" "\A9D9";
        }
        @counter-style kannada-alpha {
            system: alphabetic;
            symbols:
                "\C85" "\C86" "\C87" "\C88" "\C89" "\C8A" "\C8B" "\C8E" "\C8F" "\C90" "\C92" "\C93" "\C94" "\C95" "\C96" "\C97" "\C98"
                "\C99";
            suffix: ") ";
        }
        @counter-style kayah-li {
            system: numeric;
            symbols: "\A901" "\A902" "\A903" "\A904" "\A905" "\A906" "\A907" "\A908" "\A909" "\A900";
        }
        @counter-style khmer-consonant {
            system: alphabetic;
            symbols:
                "\1780" "\1781" "\1782" "\1783" "\1784" "\1785" "\1786" "\1787" "\1788" "\1789" "\178A" "\178B" "\178C" "\178D"
                "\178E" "\178F" "\1790" "\1791" "\1792" "\1793" "\1794" "\1795" "\1796" "\1797" "\1798" "\1799" "\179A" "\179B"
                "\179C" "\179F" "\17A0" "\17A1" "\17A2";
        }
        @counter-style circled-korean-consonant {
            system: fixed;
            symbols: "\3260" "\3261" "\3262" "\3263" "\3264" "\3265" "\3266" "\3267" "\3268" "\3269" "\326A" "\326B" "\326C" "\326D";
            suffix: " ";
        }
        @counter-style circled-korean-syllable {
            system: fixed;
            symbols: "\326E" "\326F" "\3270" "\3271" "\3272" "\3273" "\3274" "\3275" "\3276" "\3277" "\3278" "\3279" "\327A" "\327B";
            suffix: " ";
        }
        @counter-style hangul {
            system: alphabetic;
            symbols: "\AC00" "\B098" "\B2E4" "\B77C" "\B9C8" "\BC14" "\C0AC" "\C544" "\C790" "\CC28" "\CE74" "\D0C0" "\D30C" "\D558";
        }
        @counter-style hangul-consonant {
            system: alphabetic;
            symbols: "\3131" "\3134" "\3137" "\3139" "\3141" "\3142" "\3145" "\3147" "\3148" "\314A" "\314B" "\314C" "\314D" "\314E";
        }
        @counter-style korean-consonant {
            system: alphabetic;
            symbols: "\3131" "\3134" "\3137" "\3139" "\3141" "\3142" "\3145" "\3147" "\3148" "\314A" "\314B" "\314C" "\314D" "\314E";
        }
        @counter-style korean-syllable {
            system: alphabetic;
            symbols: "\AC00" "\B098" "\B2E4" "\B77C" "\B9C8" "\BC14" "\C0AC" "\C544" "\C790" "\CC28" "\CE74" "\D0C0" "\D30C" "\D558";
        }
        @counter-style parenthesized-hangul-consonant {
            system: fixed;
            symbols: "\3200" "\3201" "\3202" "\3203" "\3204" "\3205" "\3206" "\3207" "\3208" "\3209" "\320A" "\320B" "\320C" "\320D";
            suffix: " ";
        }
        @counter-style parenthesized-hangul-syllable {
            system: fixed;
            symbols: "\320E" "\320F" "\3210" "\3211" "\3212" "\3213" "\3214" "\3215" "\3216" "\3217" "\3218" "\3219" "\321A";
            suffix: " ";
        }
        @counter-style lanna-hora {
            system: numeric;
            symbols: "\1A80" "\1A81" "\1A82" "\1A83" "\1A84" "\1A85" "\1A86" "\1A87" "\1A88" "\1A89";
        }
        @counter-style lanna-tham {
            system: numeric;
            symbols: "\1A90" "\1A91" "\1A92" "\1A93" "\1A94" "\1A95" "\1A96" "\1A97" "\1A98" "\1A99";
        }
        @counter-style fullwidth-lower-alpha {
            system: alphabetic;
            symbols:
                "\FF41" "\FF42" "\FF43" "\FF44" "\FF45" "\FF46" "\FF47" "\FF48" "\FF49" "\FF4A" "\FF4B" "\FF4C" "\FF4D" "\FF4E"
                "\FF4F" "\FF50" "\FF51" "\FF52" "\FF53" "\FF54" "\FF55" "\FF56" "\FF57" "\FF58" "\FF59" "\FF5A";
            suffix: "\FF0E";
        }
        @counter-style fullwidth-upper-alpha {
            system: alphabetic;
            symbols:
                "\FF21" "\FF22" "\FF23" "\FF24" "\FF25" "\FF26" "\FF27" "\FF28" "\FF29" "\FF2A" "\FF2B" "\FF2C" "\FF2D" "\FF2E"
                "\FF2F" "\FF30" "\FF31" "\FF32" "\FF33" "\FF34" "\FF35" "\FF36" "\FF37" "\FF38" "\FF39" "\FF3A";
            suffix: "\FF0E";
        }
        @counter-style lower-alpha-symbolic {
            system: symbolic;
            symbols: "a" "b" "c" "d" "e" "f" "g" "h" "i" "j" "k" "l" "m" "n" "o" "p" "q" "r" "s" "t" "u" "v" "w" "x" "y" "z";
        }
        @counter-style upper-alpha-symbolic {
            system: symbolic;
            symbols: "A" "B" "C" "D" "E" "F" "G" "H" "I" "J" "K" "L" "M" "N" "O" "P" "Q" "R" "S" "T" "U" "V" "W" "X" "Y" "Z";
        }
        @counter-style lower-oromo-qubee {
            system: alphabetic;
            symbols:
                "a" "aa" "b" "c" "d" "e" "ee" "f" "g" "h" "i" "ii" "j" "k" "l" "m" "n" "o" "oo" "p" "q" "r" "s" "t" "u" "uu" "v" "w"
                "x" "y" "z" "ch" "dh" "kh" "ny" "ph" "sh";
        }
        @counter-style upper-oromo-qubee {
            system: alphabetic;
            symbols:
                "A" "AA" "B" "C" "D" "E" "EE" "F" "G" "H" "I" "II" "J" "K" "L" "M" "N" "O" "OO" "P" "Q" "R" "S" "T" "U" "UU" "V" "W"
                "X" "Y" "Z" "CH" "DH" "KH" "NY" "PH" "SH";
        }
        @counter-style parenthesized-lower-latin {
            system: fixed;
            symbols:
                "\249C" "\249D" "\249E" "\249F" "\24A0" "\24A1" "\24A2" "\24A3" "\24A4" "\24A5" "\24A6" "\24A7" "\24A8" "\24A9"
                "\24AA" "\24AB" "\24AC" "\24AD" "\24AE" "\24AF" "\24B0" "\24B1" "\24B2" "\24B3" "\24B4" "\24B5";
            suffix: " ";
        }
        @counter-style lepcha {
            system: numeric;
            symbols: "\1C40" "\1C41" "\1C42" "\1C43" "\1C44" "\1C45" "\1C46" "\1C47" "\1C48" "\1C49";
        }
        @counter-style limbu {
            system: numeric;
            symbols: "\1946" "\1947" "\1948" "\1949" "\194A" "\194B" "\194C" "\194D" "\194E" "\194F";
        }
        @counter-style malayalam-alpha {
            system: alphabetic;
            symbols:
                "\D15" "\D7F" "\D16" "\D17" "\D18" "\D19" "\D1A" "\D1B" "\D1C" "\D1D" "\D1E" "\D1F" "\D20" "\D21" "\D22" "\D23" "\D7A"
                "\D24" "\D25" "\D26" "\D27" "\D28" "\D7B" "\D2A" "\D2B" "\D2C" "\D2D" "\D2E" "\D2F" "\D30" "\D7C" "\D32" "\D7D" "\D35"
                "\D36" "\D37" "\D38" "\D39" "\D33" "\D7E" "\D34" "\D31";
            prefix: "(";
            suffix: ") ";
        }
        @counter-style meetei {
            system: numeric;
            symbols: "\ABF0" "\ABF1" "\ABF2" "\ABF3" "\ABF4" "\ABF5" "\ABF6" "\ABF7" "\ABF8" "\ABF9";
            suffix: ") ";
        }
        @counter-style manipuri {
            system: alphabetic;
            symbols:
                "\ABC0" "\ABC1" "\ABC2" "\ABC3" "\ABC4" "\ABC5" "\ABC6" "\ABC7" "\ABC8" "\ABC9" "\ABCA" "\ABCB" "\ABCC" "\ABCD"
                "\ABCE" "\ABCF" "\ABD0" "\ABD1" "\ABD2" "\ABD3" "\ABD4" "\ABD5" "\ABD6" "\ABD7" "\ABD8" "\ABD9" "\ABDA";
        }
        @counter-style mro {
            system: numeric;
            symbols: "\16A60" "\16A61" "\16A62" "\16A63" "\16A64" "\16A65" "\16A66" "\16A67" "\16A68" "\16A69";
        }
        @counter-style shan {
            system: numeric;
            symbols: "\1090" "\1091" "\1092" "\1093" "\1094" "\1095" "\1096" "\1097" "\1098" "\1099";
            prefix: "(";
            suffix: ") ";
        }
        @counter-style nko-cardinal {
            system: numeric;
            symbols: "\7C1" "\7C2" "\7C3" "\7C4" "\7C5" "\7C6" "\7C7" "\7C8" "\7C9" "\7C0";
            suffix: " - ";
        }
        @counter-style nag-mundari {
            system: numeric;
            symbols: "\1E4F0" "\1E4F1" "\1E4F2" "\1E4F3" "\1E4F4" "\1E4F5" "\1E4F6" "\1E4F7" "\1E4F8" "\1E4F9";
        }
        @counter-style newa {
            system: numeric;
            symbols: "\11450" "\11451" "\11452" "\11453" "\11454" "\11455" "\11456" "\11457" "\11458" "\11459";
        }
        @counter-style ol-chiki {
            system: numeric;
            symbols: "\1C50" "\1C51" "\1C52" "\1C53" "\1C54" "\1C55" "\1C56" "\1C57" "\1C58" "\1C59";
            suffix: ". ";
        }
        @counter-style santali {
            system: alphabetic;
            symbols:
                "\1C5A" "\1C5B" "\1C5C" "\1C5D" "\1C5E" "\1C5F" "\1C60" "\1C61" "\1C62" "\1C63" "\1C64" "\1C65" "\1C66" "\1C67"
                "\1C68" "\1C69" "\1C6A" "\1C6B" "\1C6C" "\1C6D" "\1C6E" "\1C6F" "\1C70" "\1C71" "\1C72" "\1C73" "\1C74" "\1C75"
                "\1C76" "\1C77";
            prefix: "(";
            suffix: ") ";
        }
        @counter-style odia {
            system: alphabetic;
            symbols:
                "\B15" "\B16" "\B17" "\B18" "\B19" "\B1A" "\B1B" "\B1C" "\B1D" "\B1E" "\B1F" "\B20" "\B21" "\B21\B3C" "\B22"
                "\B22\B3C" "\B23" "\B24" "\B25" "\B26" "\B27" "\B28" "\B2A" "\B2B" "\B2C" "\B2D" "\B2E" "\B2F" "\B5F" "\B30" "\B32"
                "\B33" "\B71" "\B36" "\B37" "\B38" "\B39";
            prefix: "(";
            suffix: ") ";
        }
        @counter-style sundanese {
            system: numeric;
            symbols: "\1BB0" "\1BB1" "\1BB2" "\1BB3" "\1BB4" "\1BB5" "\1BB6" "\1BB7" "\1BB8" "\1BB9";
        }
        @counter-style tai-lue {
            system: numeric;
            symbols: "\19D0" "\19D1" "\19D2" "\19D3" "\19D4" "\19D5" "\19D6" "\19D7" "\19D8" "\19D9";
        }
        @counter-style ancient-tamil {
            system: additive;
            range: 1 9999;
            additive-symbols:
                9000 "\BEF\BF2", 8000 "\BEE\BF2", 7000 "\BED\BF2", 6000 "\BEC\BF2", 5000 "\BEB\BF2", 4000 "\BEA\BF2", 3000 "\BE9\BF2",
                2000 "\BE8\BF2", 1000 "\BF2", 900 "\BEF\BF1", 800 "\BEE\BF1", 700 "\BED\BF1", 600 "\BEC\BF1", 500 "\BEB\BF1",
                400 "\BEA\BF1", 300 "\BE9\BF1", 200 "\BE8\BF1", 100 "\BF1", 90 "\BEF\BF0", 80 "\BEE\BF0", 70 "\BED\BF0",
                60 "\BEC\BF0", 50 "\BEB\BF0", 40 "\BEA\BF0", 30 "\BE9\BF0", 20 "\BE8\BF0", 10 "\BF0", 9 "\BEF", 8 "\BEE", 7 "\BED",
                6 "\BEC", 5 "\BEB", 4 "\BEA", 3 "\BE9", 2 "\BE8", 1 "\BE7";
        }
        @counter-style telugu-alpha {
            system: alphabetic;
            symbols:
                "\C15" "\C16" "\C17" "\C18" "\C19" "\C1A" "\C58" "\C1B" "\C1C" "\C1D" "\C1E" "\C1F" "\C20" "\C21" "\C22" "\C23" "\C24"
                "\C25" "\C26" "\C27" "\C28" "\C2A" "\C2B" "\C2C" "\C2D" "\C2E" "\C2F" "\C30" "\C31" "\C32" "\C33" "\C34" "\C35" "\C36"
                "\C37" "\C38" "\C39";
            suffix: ") ";
        }
        @counter-style thai-alpha {
            system: alphabetic;
            symbols:
                "\E01" "\E02" "\E04" "\E07" "\E08" "\E09" "\E0A" "\E0B" "\E0C" "\E0D" "\E0E" "\E0F" "\E10" "\E11" "\E12" "\E13" "\E14"
                "\E15" "\E16" "\E17" "\E18" "\E19" "\E1A" "\E1B" "\E1C" "\E1D" "\E1E" "\E1F" "\E20" "\E21" "\E22" "\E23" "\E25" "\E27"
                "\E28" "\E29" "\E2A" "\E2B" "\E2C" "\E2D" "\E2E";
        }
        @counter-style warang-citi {
            system: numeric;
            symbols: "\118E0" "\118E1" "\118E2" "\118E3" "\118E4" "\118E5" "\118E6" "\118E7" "\118E8" "\118E9";
        }
        @counter-style binary {
            system: numeric;
            symbols: "0" "1";
        }
        @counter-style tally-mark {
            system: additive;
            additive-symbols: 5 "\1D378", 1 "\1D377";
            suffix: " ";
        }
        @counter-style circled-decimal {
            system: fixed 0;
            symbols:
                "\24EA" "\2460" "\2461" "\2462" "\2463" "\2464" "\2465" "\2466" "\2467" "\2468" "\2469" "\246A" "\246B" "\246C"
                "\246D" "\246E" "\246F" "\2470" "\2471" "\2472" "\2473" "\3251" "\3252" "\3253" "\3254" "\3255" "\3256" "\3257"
                "\3258" "\3259" "\325A" "\325B" "\325C" "\325D" "\325E" "\325F" "\32B1" "\32B2" "\32B3" "\32B4" "\32B5" "\32B6"
                "\32B7" "\32B8" "\32B9" "\32BA" "\32BB" "\32BC" "\32BD" "\32BE" "\32BF";
            suffix: " ";
        }
        @counter-style circled-lower-latin {
            system: fixed;
            symbols:
                "\24D0" "\24D1" "\24D2" "\24D3" "\24D4" "\24D5" "\24D6" "\24D7" "\24D8" "\24D9" "\24DA" "\24DB" "\24DC" "\24DD"
                "\24DE" "\24DF" "\24E0" "\24E1" "\24E2" "\24E3" "\24E4" "\24E5" "\24E6" "\24E7" "\24E8" "\24E9";
            suffix: " ";
        }
        @counter-style circled-upper-latin {
            system: fixed;
            symbols:
                "\24B6" "\24B7" "\24B8" "\24B9" "\24BA" "\24BB" "\24BC" "\24BD" "\24BE" "\24BF" "\24C0" "\24C1" "\24C2" "\24C3"
                "\24C4" "\24C5" "\24C6" "\24C7" "\24C8" "\24C9" "\24CA" "\24CB" "\24CC" "\24CD" "\24CE" "\24CF";
            suffix: " ";
        }
        @counter-style dotted-decimal {
            system: fixed;
            symbols:
                "\2488" "\2489" "\248A" "\248B" "\248C" "\248D" "\248E" "\248F" "\2490" "\2491" "\2492" "\2493" "\2494" "\2495"
                "\2496" "\2497" "\2498" "\2499" "\249A" "\249B";
            suffix: " ";
        }
        @counter-style double-circled-decimal {
            system: fixed;
            symbols: "\24F5" "\24F6" "\24F7" "\24F8" "\24F9" "\24FA" "\24FB" "\24FC" "\24FD" "\24FE";
            suffix: " ";
        }
        @counter-style filled-circled-decimal {
            system: fixed;
            symbols:
                "\2776" "\2777" "\2778" "\2779" "\277A" "\277B" "\277C" "\277D" "\277E" "\277F" "\24EB" "\24EC" "\24ED" "\24EE"
                "\24EF" "\24F0" "\24F1" "\24F2" "\24F3" "\24F4";
            suffix: " ";
        }
        @counter-style fullwidth-decimal {
            system: numeric;
            symbols: "\FF10" "\FF11" "\FF12" "\FF13" "\FF14" "\FF15" "\FF16" "\FF17" "\FF18" "\FF19";
            suffix: "\FF0E";
        }
        @counter-style fullwidth-lower-roman {
            system: fixed;
            symbols: "\2170" "\2171" "\2172" "\2173" "\2174" "\2175" "\2176" "\2177" "\2178" "\2179" "\217A" "\217B";
            suffix: " ";
        }
        @counter-style fullwidth-upper-roman {
            system: fixed;
            symbols: "\2160" "\2161" "\2162" "\2163" "\2164" "\2165" "\2166" "\2167" "\2168" "\2169" "\216A" "\216B";
            suffix: " ";
        }
        @counter-style lower-hexadecimal {
            system: numeric;
            symbols: "0" "1" "2" "3" "4" "5" "6" "7" "8" "9" "a" "b" "c" "d" "e" "f";
        }
        @counter-style new-base-60 {
            system: numeric;
            symbols:
                "0" "1" "2" "3" "4" "5" "6" "7" "8" "9" "A" "B" "C" "D" "E" "F" "G" "H" "J" "K" "L" "M" "N" "P" "Q" "R" "S" "T" "U"
                "V" "W" "X" "Y" "Z" "_" "a" "b" "c" "d" "e" "f" "g" "h" "i" "j" "k" "m" "n" "o" "p" "q" "r" "s" "t" "u" "v" "w" "x"
                "y" "z";
        }
        @counter-style octal {
            system: numeric;
            symbols: "0" "1" "2" "3" "4" "5" "6" "7";
        }
        @counter-style parenthesized-decimal {
            system: fixed;
            symbols:
                "\2474" "\2475" "\2476" "\2477" "\2478" "\2479" "\247A" "\247B" "\247C" "\247D" "\247E" "\247F" "\2480" "\2481"
                "\2482" "\2483" "\2484" "\2485" "\2486" "\2487";
            suffix: " ";
        }
        @counter-style simple-lower-roman {
            system: additive;
            range: 1 4999;
            additive-symbols: 1000 "m", 500 "d", 100 "c", 50 "l", 10 "x", 5 "v", 1 "i";
        }
        @counter-style simple-upper-roman {
            system: additive;
            range: 1 4999;
            additive-symbols: 1000 "M", 500 "D", 100 "C", 50 "L", 10 "X", 5 "V", 1 "I";
        }
        @counter-style super-decimal {
            system: numeric;
            symbols: "\2070" "\B9" "\B2" "\B3" "\2074" "\2075" "\2076" "\2077" "\2078" "\2079";
        }
        @counter-style upper-hexadecimal {
            system: numeric;
            symbols: "0" "1" "2" "3" "4" "5" "6" "7" "8" "9" "A" "B" "C" "D" "E" "F";
        }
        """;
}
