using System.Globalization;

namespace MatBuDesktop.Core.Infrastructure;

/// <summary>The language of the texts a person reads: German where the system is German, English everywhere else.</summary>
public static class CoreLanguage
{
    public static bool IsGerman { get; set; } = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "de";

    public static string T(string german, string english) => IsGerman ? german : english;
}
