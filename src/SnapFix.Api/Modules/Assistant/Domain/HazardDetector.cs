using System.Text;
using System.Text.RegularExpressions;

namespace SnapFix.Api.Modules.Assistant.Domain;

public enum Hazard
{
    /// <summary>Smoke, fire, swelling, hissing, extreme heat or a burning smell.</summary>
    Urgent,

    Battery,
    Liquid,
}

/// <summary>
/// Looks for hazards in a customer's English text, before any model sees it. It knows nothing about negation and is meant
/// to hand off too often rather than too rarely. The order of the checks is the priority: explicit danger signs come first,
/// whatever else is mentioned.
/// </summary>
public static partial class HazardDetector
{
    public static Hazard? Detect(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var words = Normalize(text);
        return Urgent().IsMatch(words) ? Hazard.Urgent
            : Battery().IsMatch(words) ? Hazard.Battery
            : Liquid().IsMatch(words) ? Hazard.Liquid
            : null;
    }

    /// <summary>Lower-case words with single spaces, so that neither punctuation nor look-alike forms hide one.</summary>
    private static string Normalize(string text)
    {
        var words = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormKC).ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(c))
            {
                words.Append(c);
            }
            else if (char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format // zero-width
                && c is not ('\'' or '’') // "it's"
                && words.Length > 0 && words[^1] != ' ')
            {
                words.Append(' ');
            }
        }

        return words.ToString();
    }

    [GeneratedRegex(
        """
        \b(
          smok\w* | fumes? | fires?(?!\ up\b) | flames? | flaming | ignit\w* | explo[ds]\w* | spark(s|ed|ing)? |
          swell\w* | swoll?en | swole | bulg\w* | bloat\w* | puff\w* | hiss\w* | sizzl\w* |
          burning | scorch\w* | melt\w* |
          (burnt|burned|charred|singed|acrid)\ (\w+\ )?(smell\w*|odou?r\w*) |
          smell\w*\ (\w+\ ){0,3}(burnt|burned|burn) |
          burn(s|t|ed)?\ (me|my|his|her|our|their)\b |
          (extreme|extremely|very|really|too|so|super|insanely|dangerously|unbearably|painfully|crazy|boiling|red|piping)\ hot |
          extreme\ (heat|temperature\w*) |
          hot\ to\ (the\ )?touch
        )\b
        """,
        RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Urgent();

    [GeneratedRegex(
        @"\b(bat+e?r(y|ies)|bat+ary|batteri|lithium|power ?bank|overheat\w*|heat(s|ing) up|hot)\b(?! ?spot)",
        RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Battery();

    [GeneratedRegex(
        """
        \b(
          water | waterlog\w* | wet | liquids? | fluids? | spill\w* | spilt | soak\w* | drown\w* | drench\w* | moist\w* | damp |
          rain(ed|ing)? | flood\w* | submerg\w* | puddle | toilet | pool | bath(tub)? | ocean | sea | lake | river |
          washing\ machine | laundry | coffee | tea | beer | wine | soda | juice | milk | leak\w*
        )\b
        """,
        RegexOptions.IgnorePatternWhitespace | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Liquid();
}
