#pragma warning disable IDE1006 // Naming Styles: the names are the ones of the functions of ICU
#pragma warning disable CA1711 // Identifiers should not have incorrect suffix
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Globalization.Data.Generator.Icu;

// The functions of the C API of ICU that IcuExpectedTexts calls. char16_t* is char[], which is blittable with CharSet.Unicode, and const char* is LPStr.
[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate void uloc_setDefault([MarshalAs(UnmanagedType.LPStr)] string localeId, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate int uloc_forLanguageTag([MarshalAs(UnmanagedType.LPStr)] string languageTag, byte[] localeId, int capacity, out int parsedLength, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate int uloc_addLikelySubtags([MarshalAs(UnmanagedType.LPStr)] string localeId, byte[] result, int capacity, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate sbyte uloc_isRightToLeft([MarshalAs(UnmanagedType.LPStr)] string locale);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate nint ulistfmt_openForType([MarshalAs(UnmanagedType.LPStr)] string locale, int type, int width, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate int ulistfmt_format(nint formatter, nint[] strings, int[] lengths, int count, [In, Out] char[] result, int capacity, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate void ulistfmt_close(nint formatter);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate nint unumf_openForSkeletonAndLocale(char[] skeleton, int length, [MarshalAs(UnmanagedType.LPStr)] string locale, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate nint unumf_openResult(ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate void unumf_formatDouble(nint formatter, double value, nint result, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate int unumf_resultToString(nint result, [In, Out] char[] buffer, int capacity, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate void unumf_closeResult(nint result);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate void unumf_close(nint formatter);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate nint unumrf_openForSkeletonWithCollapseAndIdentityFallback(char[] skeleton, int length, int collapse, int identityFallback, [MarshalAs(UnmanagedType.LPStr)] string locale, nint parseError, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate nint unumrf_openResult(ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate void unumrf_formatDoubleRange(nint formatter, double first, double second, nint result, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate nint unumrf_resultAsValue(nint result, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate nint ufmtval_getString(nint value, out int length, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate void unumrf_closeResult(nint result);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate void unumrf_close(nint formatter);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate nint ureldatefmt_open([MarshalAs(UnmanagedType.LPStr)] string locale, nint numberFormat, int style, int capitalization, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate int ureldatefmt_formatNumeric(nint formatter, double offset, int unit, [In, Out] char[] result, int capacity, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate int ureldatefmt_format(nint formatter, double offset, int unit, [In, Out] char[] result, int capacity, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate void ureldatefmt_close(nint formatter);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate nint uldn_open([MarshalAs(UnmanagedType.LPStr)] string locale, int dialectHandling, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate int uldn_localeDisplayName(nint names, [MarshalAs(UnmanagedType.LPStr)] string locale, [In, Out] char[] result, int capacity, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate int uldn_regionDisplayName(nint names, [MarshalAs(UnmanagedType.LPStr)] string region, [In, Out] char[] result, int capacity, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate int uldn_scriptDisplayName(nint names, [MarshalAs(UnmanagedType.LPStr)] string script, [In, Out] char[] result, int capacity, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate int uldn_keyValueDisplayName(nint names, [MarshalAs(UnmanagedType.LPStr)] string key, [MarshalAs(UnmanagedType.LPStr)] string value, [In, Out] char[] result, int capacity, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate void uldn_close(nint names);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate nint udat_open(int timeStyle, int dateStyle, [MarshalAs(UnmanagedType.LPStr)] string locale, char[] timeZone, int timeZoneLength, char[]? pattern, int patternLength, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate int udat_format(nint format, double date, [In, Out] char[] result, int capacity, nint position, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate void udat_close(nint format);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate nint udatpg_open([MarshalAs(UnmanagedType.LPStr)] string locale, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate int udatpg_getBestPatternWithOptions(nint generator, char[] skeleton, int length, int options, [In, Out] char[] result, int capacity, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate int udatpg_getDefaultHourCycle(nint generator, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate void udatpg_close(nint generator);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate nint udtitvfmt_open([MarshalAs(UnmanagedType.LPStr)] string locale, char[] skeleton, int skeletonLength, char[] timeZone, int timeZoneLength, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate int udtitvfmt_format(nint formatter, double from, double to, [In, Out] char[] result, int capacity, nint position, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate void udtitvfmt_close(nint formatter);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate nint ucal_open(nint timeZone, int length, [MarshalAs(UnmanagedType.LPStr)] string locale, int type, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate int ucal_getAttribute(nint calendar, int attribute);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate int ucal_getDayOfWeekType(nint calendar, int day, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate void ucal_close(nint calendar);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate nint unumsys_open([MarshalAs(UnmanagedType.LPStr)] string locale, ref int status);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate nint unumsys_getName(nint numberingSystem);

[UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
internal delegate void unumsys_close(nint numberingSystem);
