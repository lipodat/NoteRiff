using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Resources;
using Avalonia.Data;
using Avalonia.Markup.Xaml;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Noteriff.App.Localization;

public static class UiText
{
    internal const string DefaultLanguage = "en";
    private const string ResourceName = "Noteriff.App.Localization.Labels";
    private static readonly IStringLocalizer Labels = new ResourceManagerStringLocalizerFactory(
        Options.Create(new LocalizationOptions()), NullLoggerFactory.Instance)
        .Create(ResourceName, typeof(UiText).Assembly.GetName().Name!);
    private static readonly Dictionary<string, string> KeysBySource = new ResourceManager(ResourceName, typeof(UiText).Assembly)
        .GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: false)!
        .Cast<DictionaryEntry>()
        .GroupBy(entry => (string)entry.Value!, StringComparer.Ordinal)
        .ToDictionary(group => group.Key, group => (string)group.First().Key, StringComparer.Ordinal);
    private static readonly Dictionary<string, LocalizedLabel> Bindings = new(StringComparer.Ordinal);
    private static CultureInfo _culture = CultureInfo.GetCultureInfo(DefaultLanguage);

    internal static string Language => _culture.Name;
    internal static event Action<string>? LanguageChanged;

    internal static string DisplayAccidentals(string text) => text.Replace('♯', '#').Replace('♭', 'b');

    internal static void SetLanguage(string? language)
    {
        var culture = CultureInfo.GetCultureInfo(language is "uk" or "pl" ? language : DefaultLanguage);
        if (culture.Equals(_culture))
            return;

        _culture = culture;
        foreach (var binding in Bindings.Values.ToArray())
            binding.Refresh();
        LanguageChanged?.Invoke(Language);
    }

    public static string T(string text, params object?[] args)
    {
        var culture = _culture;
        var previousCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = culture;
            var label = Labels[text];
            if (label.ResourceNotFound && KeysBySource.TryGetValue(text, out var key))
                label = Labels[key];
            text = label.Value;
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousCulture;
        }

        return args.Length == 0 ? text : string.Format(culture, text, args);
    }

    internal static LocalizedLabel Bind(string key)
    {
        if (!Bindings.TryGetValue(key, out var binding))
            Bindings[key] = binding = new LocalizedLabel(key);
        return binding;
    }

}

public sealed class LocalizedLabel : INotifyPropertyChanged
{
    private readonly string _key;

    internal LocalizedLabel(string key) => _key = key;

    public string Value => UiText.T(_key);
    public event PropertyChangedEventHandler? PropertyChanged;
    internal void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Value)));
    public override string ToString() => Value;
}

public sealed class TranslateExtension : MarkupExtension
{
    public string Key { get; set; } = "";
    public bool AsContent { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var label = UiText.Bind(Key);
        return AsContent ? label : new ReflectionBinding(nameof(LocalizedLabel.Value)) { Source = label };
    }
}
