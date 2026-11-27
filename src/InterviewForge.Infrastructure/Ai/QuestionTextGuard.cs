using System.Text.RegularExpressions;

namespace InterviewForge.Infrastructure.Ai;

/// <summary>Interview questions must not depend on missing visual attachments or external resources.</summary>
public static partial class QuestionTextGuard
{
    [GeneratedRegex(@"(?:https?://|www\.)\S+|data:image/|!\[[^\]]*\]\([^)]*\)|\[[^\]]+\]\([^)]*\)|<(?:img|picture|svg)\b[^>]*>|\b[^\s/\\]+\.(?:png|jpe?g|gif|webp|svg|bmp)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LinkedAsset();

    [GeneratedRegex(@"(?:\b(?:на|в|по|согласно|смотрите\s+на|посмотрите\s+на|откройте|перейдите\s+по)\s+(?:(?:этой|этом|эту|этот|данной|данном|данную|следующей|приложенной|приложенном|прикреплённой|прикреплённом|указанной|представленной|приведённой)\s+)?(?:картинк\w*|изображени\w*|скриншот\w*|диаграмм\w*|схем\w*|рисунк\w*|ссылк\w*|файл\w*)|\b(?:на|в)\s+(?:картинке|изображении|скриншоте|диаграмме|схеме|рисунке)\s+(?:выше|ниже|вложенн\w*|прикреплённ\w*|приложенн\w*)|\bпо\s+ссылке\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RussianVisualReference();

    [GeneratedRegex(@"(?:\b(?:see|look\s+at|refer\s+to|use|open|follow|analyze|examine|inspect)\s+(?:(?:the|this|attached|provided|following|above|below|given)\s+)*(?:image|picture|screenshot|diagram|figure|chart|link|attachment|file|schema|table)\b|\b(?:in|on|from|according\s+to|for)\s+(?:(?:the|this|attached|provided|following|above|below|given)\s+)*(?:image|picture|screenshot|diagram|figure|chart|attachment|schema|table)\b|\b(?:given|provided|attached|following|below|above|this)\s+(?:the\s+)?(?:image|picture|screenshot|diagram|figure|chart|schema|table)\b|\b(?:image|picture|screenshot|diagram|figure|chart|schema|table)\s+(?:above|below|attached|provided|given)\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EnglishVisualReference();

    public static bool HasUnavailableVisualReference(string text)
        => LinkedAsset().IsMatch(text) || RussianVisualReference().IsMatch(text) || EnglishVisualReference().IsMatch(text);
}
