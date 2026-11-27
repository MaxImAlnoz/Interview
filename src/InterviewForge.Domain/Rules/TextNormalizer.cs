using System.Text.RegularExpressions;

namespace InterviewForge.Domain.Rules;

public static class TextNormalizer
{
    private static readonly Regex Spaces = new(@"[ \t]{2,}", RegexOptions.Compiled);

    /// <summary>Патч «Мелочи»: trim, \r\n→\n, схлопывание подряд идущих пробелов (переводы строк сохраняются).</summary>
    public static string Normalize(string text)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        var t = text.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        return Spaces.Replace(t, " ");
    }
}
