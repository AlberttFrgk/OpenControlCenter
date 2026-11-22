using System.ComponentModel;
using OpenControlCenter.App.Startup;
using OpenControlCenter.Utility;
using Microsoft.UI.Dispatching;

namespace OpenControlCenter.App.Services;

/// <summary>Observable localization facade backed by <see cref="LocalizationManager"/> across all 17 INI packs.</summary>
public sealed partial class LocService : INotifyPropertyChanged, IDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private readonly LaunchOptions _options;

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? Changed;

    public LocService(DispatcherQueue dispatcher, LaunchOptions options)
    {
        _dispatcher = dispatcher;
        _options = options;
        LocalizationManager.LanguageChanged += OnLanguageChanged;
    }

    public string this[string key] => LocalizationManager.T(key);

    public static IReadOnlyList<LanguageOption> AvailableLanguages => LocalizationManager.SupportedLanguages;

    public static string CurrentLanguage => LocalizationManager.CurrentLanguage;

    public static string Get(string key) => LocalizationManager.T(key);

    public static string Get(string key, string fallback) => LocalizationManager.T(key, fallback);

    public static string Format(string key, params object[] args) => LocalizationManager.Format(key, args);

    public void SetLanguage(string code)
    {
        if (string.IsNullOrWhiteSpace(code) ||
            string.Equals(code, LocalizationManager.CurrentLanguage, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        LocalizationManager.SetLanguage(code, saveToRegistry: !_options.Simulate);
    }

    private void OnLanguageChanged()
    {
        if (_dispatcher.HasThreadAccess)
        {
            RaiseNotifications();
        }
        else
        {
            _dispatcher.TryEnqueue(RaiseNotifications);
        }
    }

    private void RaiseNotifications()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        Changed?.Invoke();
    }

    public void Dispose()
    {
        LocalizationManager.LanguageChanged -= OnLanguageChanged;
    }
}
