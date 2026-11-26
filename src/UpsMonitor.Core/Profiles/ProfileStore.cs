using System.Text.Json;

namespace UpsMonitor.Core.Profiles;

/// <summary>
/// The model catalog: built-in models, then an optional company override file, then models learned automatically
/// on this PC (auto-detection). Thread-safe; learned models can be added at runtime and are saved to disk.
/// </summary>
public sealed class ProfileStore
{
    private readonly object _lock = new();
    private readonly List<ModelProfile> _models;
    private readonly string? _learnedPath;

    public ProfileStore(IEnumerable<ModelProfile> models, string? learnedPath = null)
    {
        _models = models.ToList();
        _learnedPath = learnedPath;
    }

    public IReadOnlyList<ModelProfile> Models
    {
        get { lock (_lock) return _models.ToList(); }
    }

    public static ProfileStore Load(string? overridePath = null, string? learnedPath = null)
    {
        var models = new List<ModelProfile>(LoadBuiltIn().Models);
        void Merge(string? path)
        {
            if (path is null || !File.Exists(path)) return;
            try
            {
                foreach (var m in Parse(File.ReadAllText(path)).Models)
                {
                    models.RemoveAll(x => string.Equals(x.Id, m.Id, StringComparison.OrdinalIgnoreCase));
                    // Specific (USB-matched) models go before the generic usage-page profiles.
                    var firstGeneric = models.FindIndex(x => x.Usb.Count == 0);
                    if (m.Usb.Count > 0 && firstGeneric >= 0) models.Insert(firstGeneric, m); else models.Add(m);
                }
            }
            catch (JsonException) { /* a damaged file must not stop monitoring */ }
        }
        Merge(overridePath);
        Merge(learnedPath);
        return new ProfileStore(models, learnedPath);
    }

    public static ProfileCatalog LoadBuiltIn()
    {
        using var stream = typeof(ProfileStore).Assembly.GetManifestResourceStream("UpsMonitor.Core.ups_models.json")
            ?? throw new InvalidOperationException("Built-in ups_models.json resource is missing");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    public static ProfileCatalog Parse(string json) =>
        JsonSerializer.Deserialize<ProfileCatalog>(json, ProfileCatalog.JsonOptions) ?? new ProfileCatalog();

    public ModelProfile? FindByUsb(ushort vid, ushort pid)
    {
        lock (_lock) return _models.FirstOrDefault(m => m.Matches(vid, pid));
    }

    /// <summary>
    /// Best profile for a HID device: VID:PID + product string, then VID:PID alone, then generic usage-page profiles.
    /// </summary>
    public ModelProfile? Find(Hid.HidDeviceInfo d)
    {
        lock (_lock)
        {
            // Model variants (with a Rating) are chosen later, once the UPS reported its nominal values.
            var candidates = _models.Where(m => m.Rating is null).ToList();
            var withProduct = candidates.FirstOrDefault(m => m.Usb.Any(u => u.Product is not null && u.Matches(d)));
            if (withProduct is not null) return withProduct;
            var byId = candidates.FirstOrDefault(m => m.Usb.Any(u => u.Product is null && u.Matches(d)));
            if (byId is not null) return byId;
            return candidates.FirstOrDefault(m => m.HidUsagePages.Contains(d.UsagePage));
        }
    }

    /// <summary>
    /// The most specific model variant for this device and driver whose nominal values match what the UPS reported.
    /// </summary>
    public ModelProfile? FindVariant(Hid.HidDeviceInfo d, string driver, Model.UpsRating rating)
    {
        lock (_lock)
        {
            return _models
                .Where(m => m.Rating is not null && string.Equals(m.Driver, driver, StringComparison.OrdinalIgnoreCase))
                .Where(m => m.Usb.Count == 0 || m.Usb.Any(u => u.Matches(d)))
                .Where(m => m.Rating!.Matches(rating))
                .OrderByDescending(m => m.Rating!.Specificity)
                .ThenByDescending(m => m.Usb.Count)
                .FirstOrDefault();
        }
    }

    /// <summary>Adds a model learned by auto-detection and saves it to the learned-models file.</summary>
    public void AddLearned(ModelProfile profile)
    {
        List<ModelProfile> learned;
        lock (_lock)
        {
            _models.RemoveAll(x => string.Equals(x.Id, profile.Id, StringComparison.OrdinalIgnoreCase));
            var firstGeneric = _models.FindIndex(x => x.Usb.Count == 0);
            if (firstGeneric >= 0) _models.Insert(firstGeneric, profile); else _models.Add(profile);
            learned = _models.Where(m => m.Id.StartsWith(LearnedPrefix, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        if (_learnedPath is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_learnedPath)!);
            var json = JsonSerializer.Serialize(new ProfileCatalog { Version = 1, Models = learned }, ProfileCatalog.JsonOptions);
            File.WriteAllText(_learnedPath, json);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public const string LearnedPrefix = "auto-";
}
