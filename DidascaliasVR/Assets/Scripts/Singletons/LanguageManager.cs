using System.Collections;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;

public enum Language
{
    Spanish = 1,
    Portuguese = 0,
    English = 2
}

public class LanguageManager : Singleton<LanguageManager>
{
    public static Language ActiveLanguage;
    public static UnityEvent<Language> OnActiveLanguageChanged = new UnityEvent<Language>();

    private void Start()
    {
        StartCoroutine(Initialize());
    }

    private IEnumerator Initialize()
    {
        yield return LocalizationSettings.InitializationOperation;
        ChangeLanguage(Language.Spanish);
    }

    public static void ChangeLanguage(Language newLang)
    {
        if (ActiveLanguage == newLang) return;

        ActiveLanguage = newLang;

        // Look the Locale up by its code instead of by index: AvailableLocales is sorted
        // by SortOrder/name, so its order does not match the enum values.
        string code = GetLocaleCode(ActiveLanguage);
        Locale locale = LocalizationSettings.AvailableLocales.GetLocale(code);
        if (locale == null)
        {
            Debug.LogError($"[LanguageManager] No Locale registered with code '{code}' for {ActiveLanguage}.");
            return;
        }
        LocalizationSettings.SelectedLocale = locale;

        if (OnActiveLanguageChanged != null) OnActiveLanguageChanged.Invoke(ActiveLanguage);
    }

    public static string GetLocaleCode(Language language)
    {
        switch (language)
        {
            case Language.Spanish:    return "es-ES";
            case Language.Portuguese: return "pt-BR";
            case Language.English:    return "en";
            default:                  return "en";
        }
    }

    public void Button_ChangeLanguage(Language newLang) => ChangeLanguage(newLang);
}