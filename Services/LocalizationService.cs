using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using AwAUI.Localization;
using AwAUI.UI;

namespace JxTerminal.Services
{
    /// <summary>
    /// Localized UI strings loaded from the embedded <c>Assets/Localization/*.json</c> files.
    /// Reading <see cref="this[string]"/> inside a component registers a reactive dependency, so
    /// switching the language re-renders every string on screen.
    /// </summary>
    public class LocalizationService
    {
        private static LocalizationService? _instance;
        public static LocalizationService Instance => _instance ??= new LocalizationService();

        private Dictionary<string, string> _resources = new();
        // English strings double as the fallback so a missing key in another language
        // degrades to readable text instead of the raw key name.
        private Dictionary<string, string> _fallbackResources = new();
        private string _cultureCode = "en-US";
        private readonly State<int> _version = new(0);

        /// <summary>Raised after <see cref="SetLanguage"/> loaded a new language.</summary>
        public event Action? LanguageChanged;

        public string this[string key]
        {
            get
            {
                _ = _version.Value;
                if (_resources.TryGetValue(key, out var value))
                {
                    return value;
                }
                if (_fallbackResources.TryGetValue(key, out var fallback))
                {
                    return fallback;
                }
                return key;
            }
        }

        /// <summary>Formats a localized composite format string (e.g. <c>"Deleted {0}"</c>).</summary>
        public string Format(string key, params object?[] args) => string.Format(this[key], args);

        private LocalizationService()
        {
            SetLanguage("en-US");
        }

        public void SetLanguage(string cultureCode)
        {
            _cultureCode = cultureCode;
            LoadResources(cultureCode);
            SyncArcCulture(cultureCode);
            _version.Update(v => unchecked(v + 1));
            LanguageChanged?.Invoke();
        }

        private static bool _arcCatalogsRegistered;

        /// <summary>
        /// Arc components resolve their built-in strings (chat day separators, composer and menu labels, empty
        /// states, ...) from AwAUI's default <see cref="LocalizationManager"/>; keep it on the app language.
        /// Assemblies are listed explicitly so the catalogs survive trimming / NativeAOT.
        /// </summary>
        private static void SyncArcCulture(string cultureCode)
        {
            var manager = LocalizationManager.Default;
            if (!_arcCatalogsRegistered)
            {
                _arcCatalogsRegistered = true;
                AwA.Arc.ArcLocalization.AddArcLocalization(
                    manager,
                    typeof(AwA.Arc.ContextMenu).Assembly,
                    typeof(AwA.Arc.ChatThread).Assembly,
                    typeof(AwA.Arc.Sparkline).Assembly);
            }
            AwA.Arc.ArcLocalization.SetArcCulture(manager, cultureCode);
        }

        public string CultureCode
        {
            get
            {
                _ = _version.Value;
                return _cultureCode;
            }
        }

        private void LoadResources(string cultureCode)
        {
            // The fallback (en-US) is loaded once and never cleared.
            if (_fallbackResources.Count == 0 && cultureCode != "en-US")
            {
                _fallbackResources = TryLoad("en-US");
            }

            _resources = TryLoad(cultureCode);

            if (cultureCode == "en-US")
            {
                _fallbackResources = _resources;
            }
        }

        private static Dictionary<string, string> TryLoad(string cultureCode)
        {
            var resourceName = $"JxTerminal.Localization.{cultureCode}.json";
            try
            {
                using var stream = typeof(LocalizationService).Assembly.GetManifestResourceStream(resourceName);
                if (stream != null)
                {
                    using var reader = new StreamReader(stream);
                    var json = reader.ReadToEnd();
                    return JsonSerializer.Deserialize(json, AppJsonContext.Default.DictionaryStringString)
                           ?? new Dictionary<string, string>();
                }

                System.Diagnostics.Debug.WriteLine($"Localization resource not found: {resourceName}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error loading localization resources: {ex.Message}");
            }
            return new Dictionary<string, string>();
        }
    }
}
