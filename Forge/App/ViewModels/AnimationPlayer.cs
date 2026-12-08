using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DrakesForge.App.Services;
using DrakesForge.Valheim;

namespace DrakesForge.App.ViewModels;

/// <summary>
/// Plays a creature's animations in a viewport: pick one, play/pause, scrub, change speed. Whoever owns the viewport
/// supplies the skeleton and gets told when the pose changes (<see cref="PoseChanged"/>); <see cref="Pose"/> bends a
/// model's rigged parts to the current frame.
/// </summary>
public sealed partial class AnimationPlayer : ObservableObject
{
    public const string RestPose = "(rest pose)";

    private readonly VanillaService _vanilla;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<string, DecodedAnimation> _decoded = new(StringComparer.Ordinal);
    private PrefabInfo? _info;
    private DateTime _last;
    private int _request;

    public AnimationPlayer(VanillaService vanilla)
    {
        _vanilla = vanilla;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, (_, _) => Tick());
    }

    /// <summary>Raised when the frame to show changes (playing, scrubbing, picking another animation).</summary>
    public event Action? PoseChanged;

    public IReadOnlyList<string> Animations { get; private set; } = Array.Empty<string>();
    public bool HasAnimations => Animations.Count > 1;
    public IReadOnlyList<double> Speeds { get; } = new[] { 0.25, 0.5, 1.0, 1.5, 2.0 };

    [ObservableProperty] private string _selected = RestPose;
    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private double _time;
    [ObservableProperty] private double _length;
    [ObservableProperty] private double _speed = 1.0;
    [ObservableProperty] private string? _note;

    public DecodedAnimation? Current { get; private set; }
    public string PlayLabel => IsPlaying ? "❚❚" : "▶";
    public string TimeText => Current == null ? "" : $"{Time:0.00} / {Length:0.00} s{(Current.Loop ? "" : " (once)")}";
    public bool CanPlay => Current is { IsHumanoid: false, Tracks.Count: > 0 };

    /// <summary>Which prefab's animations to offer (null: none). Keeps the selection if the new prefab has it.</summary>
    public void Use(PrefabInfo? info)
    {
        _info = info;
        _decoded.Clear();
        var names = info?.Animations.Select(a => a.Name).ToList() ?? new List<string>();
        Animations = names.Count == 0 ? Array.Empty<string>() : new[] { RestPose }.Concat(names).ToList();
        OnPropertyChanged(nameof(Animations));
        OnPropertyChanged(nameof(HasAnimations));
        if (!Animations.Contains(Selected))
            Selected = RestPose;
        else
            OnSelectedChanged(Selected);
    }

    /// <summary>
    /// The parts with their rigged ones bent to the current frame; as they are in the rest pose, without a playable
    /// animation, or without a skeleton.
    /// </summary>
    public IReadOnlyList<ModelPart> Pose(IReadOnlyList<ModelPart> parts, IReadOnlyList<ModelSkin> skins, IReadOnlyList<TransformInfo> skeleton)
    {
        if (Current == null || Current.IsHumanoid || skins.Count == 0 || skeleton.Count == 0 || !parts.Any(p => p.Skin >= 0))
            return parts;
        try
        {
            return Poser.Pose(parts, skins, skeleton, Current, (float)Time);
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or KeyNotFoundException)
        {
            Note = "Couldn't pose this model: " + ex.Message;
            return parts;
        }
    }

    partial void OnSelectedChanged(string value) => _ = SelectAsync(value);

    private async Task SelectAsync(string name)
    {
        var request = ++_request;
        Current = null;
        Note = null;
        Time = 0;
        Length = 0;
        var info = _info;
        var animation = info?.Animations.FirstOrDefault(a => a.Name == name);
        if (info == null || animation == null)
        {
            IsPlaying = false;
            Refresh();
            return;
        }

        if (!_decoded.TryGetValue(name, out var decoded))
        {
            try
            {
                decoded = await _vanilla.LoadAnimationAsync(info, animation);
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or IndexOutOfRangeException or ArgumentException or NullReferenceException)
            {
                if (request == _request)
                    Note = $"Couldn't read {name}: {ex.Message}";
                return;
            }
            _decoded[name] = decoded;
        }
        if (request != _request)
            return;

        Current = decoded;
        Length = decoded.Length;
        if (decoded.IsHumanoid)
            Note = "This creature uses Unity's humanoid animation (muscles, not bones). Forge can't play those yet.";
        else if (decoded.Tracks.Count == 0)
            Note = "This animation moves no bones of the model.";
        IsPlaying = !decoded.IsHumanoid && decoded.Tracks.Count > 0;
        Refresh();
    }

    [RelayCommand]
    private void TogglePlay()
    {
        if (Current == null)
            return;
        if (!IsPlaying && !Current.Loop && Time >= Length)
            Time = 0;
        IsPlaying = !IsPlaying;
    }

    partial void OnIsPlayingChanged(bool value)
    {
        OnPropertyChanged(nameof(PlayLabel));
        _last = DateTime.UtcNow;
        if (value)
            _timer.Start();
        else
            _timer.Stop();
    }

    partial void OnTimeChanged(double value)
    {
        OnPropertyChanged(nameof(TimeText));
        // Dragging the slider while paused shows that frame.
        if (!IsPlaying)
            PoseChanged?.Invoke();
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(TimeText));
        OnPropertyChanged(nameof(CanPlay));
        PoseChanged?.Invoke();
    }

    private void Tick()
    {
        var now = DateTime.UtcNow;
        var dt = (now - _last).TotalSeconds;
        _last = now;
        if (Current == null || Length <= 0)
            return;
        var t = Time + dt * Speed;
        if (t >= Length)
        {
            if (Current.Loop)
                t %= Length;
            else
            {
                t = Length;
                IsPlaying = false;
            }
        }
        Time = t;
        PoseChanged?.Invoke();
    }

    /// <summary>Stops the timer (when the viewport goes away).</summary>
    public void Stop() => IsPlaying = false;
}
