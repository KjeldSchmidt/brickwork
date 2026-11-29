using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using Brickwork.Composition;
using Brickwork.Core.Foundry;
using Brickwork.Exporters.Foundry;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FuzzySharp;

namespace Brickwork.App.ViewModels;

public sealed record FoundryWorldListItem(string Id, string Title)
{
    public string Display => string.IsNullOrWhiteSpace(Title) ? Id : $"{Title} ({Id})";
}

public sealed record FoundrySceneListItem(
    string Id,
    string Name,
    int WallCount,
    int RegionCount,
    int LightCount,
    string FolderPath = "")
{
    public string Display =>
        string.IsNullOrWhiteSpace(FolderPath) ? Name : $"{FolderPath} / {Name}";

    public string WallCountDisplay => FormatCount(WallCount);

    public string RegionCountDisplay => FormatCount(RegionCount);

    public string LightCountDisplay => FormatCount(LightCount);

    private static string FormatCount(int count) => count == 0 ? "-" : count.ToString();
}

public partial class OpenFoundrySceneViewModel : ObservableObject
{
    // Per-token word Ratio; high enough to drop letter-soup false positives like ballroom≈absalom.
    private const int SceneFilterCutoff = 70;

    private static readonly Regex SceneFilterWordRegex = new(
        "[^a-z0-9]+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly FoundryWorldCatalog _catalog = ServiceFactory.CreateFoundryWorldCatalog();
    private readonly string? _mapsPath;
    private readonly List<FoundrySceneListItem> _allScenes = [];

    [ObservableProperty]
    private string _dataRootStatus = string.Empty;

    [ObservableProperty]
    private string? _dataRoot;

    [ObservableProperty]
    private ObservableCollection<FoundryWorldListItem> _worlds = [];

    [ObservableProperty]
    private FoundryWorldListItem? _selectedWorld;

    [ObservableProperty]
    private ObservableCollection<FoundrySceneListItem> _scenes = [];

    [ObservableProperty]
    private FoundrySceneListItem? _selectedScene;

    [ObservableProperty]
    private string _sceneFilter = string.Empty;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private bool _canOpen;

    public string? SelectedWorldId => SelectedWorld?.Id;

    public string? SelectedSceneId => SelectedScene?.Id;

    public bool Confirmed { get; private set; }

    public OpenFoundrySceneViewModel(string? mapsPath)
    {
        _mapsPath = mapsPath;
        ReloadWorlds();
    }

    partial void OnSelectedWorldChanged(FoundryWorldListItem? value) => ReloadScenes();

    partial void OnSelectedSceneChanged(FoundrySceneListItem? value) => UpdateCanOpen();

    partial void OnSceneFilterChanged(string value) => ApplySceneFilter();

    [RelayCommand]
    private void Refresh() => ReloadWorlds();

    [RelayCommand(CanExecute = nameof(CanOpen))]
    private void Open()
    {
        if (SelectedWorld is null || SelectedScene is null || string.IsNullOrWhiteSpace(DataRoot))
        {
            return;
        }

        Confirmed = true;
    }

    private void ReloadWorlds()
    {
        StatusMessage = string.Empty;
        Worlds.Clear();
        _allScenes.Clear();
        Scenes.Clear();
        SelectedWorld = null;
        SelectedScene = null;

        DataRoot = FoundryPaths.TryResolveDataRootFromMapsPath(_mapsPath);
        if (string.IsNullOrWhiteSpace(DataRoot) || !Directory.Exists(DataRoot))
        {
            DataRootStatus = "No Foundry Data root found. Set the maps folder in Export settings.";
            UpdateCanOpen();
            return;
        }

        DataRootStatus = $"Data root: {DataRoot}";

        try
        {
            var worlds = _catalog.ListWorlds(DataRoot);
            foreach (var world in worlds)
            {
                Worlds.Add(new FoundryWorldListItem(world.Id, world.Title));
            }

            if (Worlds.Count == 0)
            {
                StatusMessage = "No worlds found under Data/worlds.";
            }
            else
            {
                SelectedWorld = Worlds[0];
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to list worlds: {ex.Message}";
        }

        UpdateCanOpen();
    }

    private void ReloadScenes()
    {
        _allScenes.Clear();
        Scenes.Clear();
        SelectedScene = null;

        if (SelectedWorld is null || string.IsNullOrWhiteSpace(DataRoot))
        {
            UpdateCanOpen();
            return;
        }

        try
        {
            var scenes = _catalog.ListScenes(DataRoot, SelectedWorld.Id);
            foreach (var scene in scenes)
            {
                _allScenes.Add(new FoundrySceneListItem(
                    scene.Id,
                    scene.Name,
                    scene.WallCount,
                    scene.RegionCount,
                    scene.LightCount,
                    scene.FolderPath));
            }

            ApplySceneFilter();
        }
        catch (FoundryWorldDataLockedException ex)
        {
            StatusMessage = ex.Message;
            UpdateCanOpen();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to list scenes: {ex.Message}";
            UpdateCanOpen();
        }
    }

    private void ApplySceneFilter()
    {
        var previousSelection = SelectedScene;
        Scenes.Clear();

        var filter = SceneFilter.Trim();
        IEnumerable<FoundrySceneListItem> matches = _allScenes;
        if (filter.Length > 0)
        {
            matches = _allScenes
                .Select(scene => (Scene: scene, Score: ScoreSceneFilter(filter, scene)))
                .Where(entry => entry.Score.Min >= SceneFilterCutoff)
                .OrderByDescending(entry => entry.Score.Min)
                .ThenByDescending(entry => entry.Score.Average)
                .ThenBy(entry => entry.Scene.Display, StringComparer.OrdinalIgnoreCase)
                .Select(entry => entry.Scene);
        }

        foreach (var scene in matches)
        {
            Scenes.Add(scene);
        }

        if (_allScenes.Count == 0)
        {
            StatusMessage = SelectedWorld is null
                ? string.Empty
                : "No scenes in this world (or scenes DB missing).";
        }
        else if (Scenes.Count == 0)
        {
            StatusMessage = $"No scenes matching \"{filter}\".";
        }
        else if (filter.Length > 0)
        {
            StatusMessage = $"{Scenes.Count} of {_allScenes.Count} scene(s).";
        }
        else
        {
            StatusMessage = $"{_allScenes.Count} scene(s).";
        }

        if (previousSelection is not null && Scenes.Contains(previousSelection))
        {
            SelectedScene = previousSelection;
        }
        else
        {
            SelectedScene = Scenes.Count > 0 ? Scenes[0] : null;
        }

        UpdateCanOpen();
    }

    private void UpdateCanOpen()
    {
        CanOpen = SelectedWorld is not null &&
                  SelectedScene is not null &&
                  !string.IsNullOrWhiteSpace(DataRoot);
        OpenCommand.NotifyCanExecuteChanged();
    }

    private static (int Min, int Average) ScoreSceneFilter(string filter, FoundrySceneListItem scene)
    {
        var haystack = $"{scene.Display} {scene.Id}";
        var words = SceneFilterWordRegex
            .Split(haystack.ToLowerInvariant())
            .Where(static word => word.Length > 0)
            .ToArray();

        var tokenScores = filter
            .ToLowerInvariant()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(token => ScoreFilterToken(token, words))
            .ToArray();

        if (tokenScores.Length == 0)
        {
            return (100, 100);
        }

        return (tokenScores.Min(), (int)tokenScores.Average());
    }

    private static int ScoreFilterToken(string token, IReadOnlyList<string> words)
    {
        var best = 0;
        foreach (var word in words)
        {
            // Prefix match covers normal typeahead ("absal" → Absalom, "ballroo" → Ballroom).
            if (word.StartsWith(token, StringComparison.Ordinal))
            {
                return 100;
            }

            if (token.Length >= 3 && word.Contains(token, StringComparison.Ordinal))
            {
                best = Math.Max(best, 95);
            }

            // Ratio (not PartialRatio) against whole words avoids short-token false positives.
            best = Math.Max(best, Fuzz.Ratio(token, word));
        }

        return best;
    }
}
