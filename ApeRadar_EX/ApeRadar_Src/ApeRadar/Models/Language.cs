using System;
using System.Globalization;
using System.Windows;

namespace ApeRadar.Models
{
    public enum Language
    {
        AUTO,
        EN_US,
        ZH_CN,
    }

    public static class LanguageExt
    {
        public static Language GetLanguageByName(string? name) => name switch
        {
            "EN_US" => Language.EN_US,
            "ZH_CN" => Language.ZH_CN,
            _ => Language.AUTO
        };

        internal static bool UsesChinese(Language language) => language switch
        {
            Language.ZH_CN => true,
            Language.EN_US => false,
            _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh"
        };

        public static ResourceDictionary GetResourceDictionaryByLanguage(Language language)
        {
            string locale = UsesChinese(language) ? "zh-cn" : "en-us";
            return new ResourceDictionary
            {
                Source = new Uri($"/ApeRadar;component/Resources/Localization/{locale}.xaml", UriKind.Relative)
            };
        }
    }
}
