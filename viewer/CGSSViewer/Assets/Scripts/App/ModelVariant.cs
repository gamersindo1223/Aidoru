using System.Text.RegularExpressions;

namespace CGSSViewer.App
{
    public static class ModelVariant
    {
        // Match variant markers, not character height or CGSS standard-definition (SD) bundles.
        static readonly Regex Chibi = new Regex(
            @"(?:^|[^a-z]|(?-i:(?<=[a-z])(?=[A-Z])))(?:chibi|mini|puchi|petit|dresspetit|super[_ -]?deformed|sd[_ -]?chara|mbdy|mchr)" +
            @"(?:chara(?:cter)?|body|head|model|uma)?(?:(?![a-z])|(?-i:(?<=[a-z])(?=[A-Z])))" +
            @"|\u3061\u3073|\u30c1\u30d3|\u3077\u3061|\u30d7\u30c1|\u30df\u30cb",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static bool IsChibi(string value) => !string.IsNullOrEmpty(value) && Chibi.IsMatch(value);
    }
}
