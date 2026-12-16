using System.Windows.Media;
using SkiaSharp;

namespace ApeRadar.Utils
{
    internal static class ChartFontUtils
    {
        public static string Resolve(FontFamily preferred)
        {
            // Skia needs one installed face. A WPF fallback list is not a font name.
            foreach (string family in preferred.Source.Split(','))
            {
                using var face = SKTypeface.FromFamilyName(family.Trim());
                if (face?.ContainsGlyphs("中文单舰威尼斯") == true) return face.FamilyName;
            }
            using var fallback = SKFontManager.Default.MatchCharacter("Microsoft YaHei UI", new[] { "zh-CN" }, '中');
            return fallback?.FamilyName ?? preferred.Source.Split(',')[0].Trim();
        }
    }
}
