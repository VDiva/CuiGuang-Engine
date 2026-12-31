using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace CuiGuang.Gameplay;

/// <summary>Single-threaded, hard-capped pool. Detects double returns and foreign instances.</summary>
public sealed class ObjectPool<T> where T : class
{
    readonly Func<T> create;
    readonly Action<T>? reset;
    readonly Stack<T> idle = new();
    readonly HashSet<T> all = new(ReferenceEqualityComparer.Instance);
    readonly HashSet<T> rented = new(ReferenceEqualityComparer.Instance);
    public int Capacity { get; }
    public int ActiveCount => rented.Count;
    public int CreatedCount => all.Count;

    public ObjectPool(int capacity, Func<T> create, Action<T>? reset = null, int prewarm = 0)
    {
        if (capacity <= 0 || prewarm < 0 || prewarm > capacity) throw new ArgumentOutOfRangeException(nameof(capacity));
        Capacity = capacity;
        this.create = create ?? throw new ArgumentNullException(nameof(create));
        this.reset = reset;
        for (int i = 0; i < prewarm; i++) idle.Push(New());
    }

    T New()
    {
        var item = create();
        if (item == null || !all.Add(item)) throw new InvalidOperationException("The pool factory must return a fresh object.");
        return item;
    }

    public bool TryRent([NotNullWhen(true)] out T? item)
    {
        if (rented.Count == Capacity) { item = null; return false; }
        item = idle.TryPop(out var available) ? available : New();
        rented.Add(item);
        return true;
    }

    public bool Return(T item)
    {
        if (!rented.Remove(item)) return false;
        try { reset?.Invoke(item); }
        catch { all.Remove(item); throw; }
        idle.Push(item);
        return true;
    }
}

/// <summary>Strings are resolved at display time. Cached controls can subscribe to Changed.</summary>
public sealed class TextCatalog
{
    readonly Dictionary<string, Dictionary<string, string>> translations = new(StringComparer.OrdinalIgnoreCase);
    readonly string fallback;
    public string Language { get; private set; }
    public event Action? Changed;

    public TextCatalog(string fallback, IReadOnlyDictionary<string, string> strings)
    {
        Language = this.fallback = fallback;
        Set(fallback, strings);
    }

    public void Set(string language, IReadOnlyDictionary<string, string> strings)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(language);
        translations[language] = new(strings, StringComparer.Ordinal);
        if (language.Equals(Language, StringComparison.OrdinalIgnoreCase) ||
            language.Equals(fallback, StringComparison.OrdinalIgnoreCase)) Changed?.Invoke();
    }

    public bool Use(string language)
    {
        if (!translations.ContainsKey(language)) return false;
        if (Language.Equals(language, StringComparison.OrdinalIgnoreCase)) return true;
        Language = language;
        Changed?.Invoke();
        return true;
    }

    public string this[string key] => translations[Language].GetValueOrDefault(key) ??
        translations[fallback].GetValueOrDefault(key) ?? key;

    public string Format(string key, params object[] values)
    {
        CultureInfo culture;
        try { culture = CultureInfo.GetCultureInfo(Language); }
        catch (CultureNotFoundException) { culture = CultureInfo.InvariantCulture; }
        return string.Format(culture, this[key], values);
    }
}
