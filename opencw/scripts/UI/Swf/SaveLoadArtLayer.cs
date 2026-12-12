using Godot;
using OpenCommonwealth.Services.Ui.MainMenuFlow;
using OpenCommonwealth.Services.Ui.Swf;
using System;
using System.Collections.Generic;
using System.Linq;
using GodotFileAccess = Godot.FileAccess;

namespace OpenCommonwealth.UI.Swf;

public sealed class SaveLoadArtLayer
{
    private static string? _unusableStamp;

    private readonly List<CanvasItem> _drawn;
    private readonly SwfStageView _view;
    private readonly Control _clip;
    private readonly TextureRect _shot;
    private readonly SavePreviewDebounce _preview = new();
    private readonly Dictionary<string, Texture2D?> _thumbnails = new();
    private readonly Dictionary<string, SaveHealth> _health = new();
    private string? _selectedId;
    private string _signature = "";
    private int _first;
    private int _count;

    private SaveLoadArtLayer(List<CanvasItem> drawn, SwfStageView view, Control clip, TextureRect shot)
    {
        _drawn = drawn;
        _view = view;
        _clip = clip;
        _shot = shot;
    }

    public static SaveLoadArtLayer? TryCreate(Control host)
    {
        var stamp = SwfMovieSource.Stamp();
        if (_unusableStamp == stamp || SwfArtLayer.TryCreate(host, SaveLoadArt.Movie, "SaveLoadArt") is not { } view)
            return null;
        if (SaveLoadArt.Required.FirstOrDefault(path => !view.HasNode(path)) is { } missing)
        {
            _unusableStamp = stamp;
            GD.PushWarning($"Save/load art lacks {missing}, using the drawn menu");
            view.QueueFree();
            return null;
        }
        var drawn = new List<CanvasItem>();
        foreach (var child in host.GetChildren())
        {
            if (child is not CanvasItem { Visible: true } item || item == view)
                continue;
            item.Visible = false;
            drawn.Add(item);
        }
        var shot = new TextureRect { Name = "Screenshot", ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = Control.MouseFilterEnum.Ignore };
        var clip = new Control { Name = "ScreenshotClip", ClipContents = true, MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false };
        clip.AddChild(shot);
        host.AddChild(clip);
        return new SaveLoadArtLayer(drawn, view, clip, shot);
    }

    public static bool IsPickCharacter(InputEvent input) => input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.T, CtrlPressed: false, AltPressed: false, MetaPressed: false }
        or InputEventJoypadButton { Pressed: true, ButtonIndex: JoyButton.Y };

    public static bool IsDelete(InputEvent input) => input is InputEventKey { Pressed: true, Echo: false, Keycode: Key.X, CtrlPressed: false, AltPressed: false, MetaPressed: false }
        or InputEventJoypadButton { Pressed: true, ButtonIndex: JoyButton.X };

    public static Texture2D? LoadThumbnail(string path)
    {
        if (path.Length == 0 || !GodotFileAccess.FileExists(path))
            return null;
        var image = Image.LoadFromFile(path);
        return image is not null && !image.IsEmpty() ? ImageTexture.CreateFromImage(image) : null;
    }

    public bool Update(IReadOnlyList<SaveSlotInfo?> entries, int selected, bool controller, SwfTranslations words, double delta,
        ISaveSource? source = null, IReadOnlyList<string>? characters = null, bool canPick = false)
    {
        try
        {
            var slot = characters is null && selected >= 0 && selected < entries.Count ? entries[selected] : null;
            if (slot?.Id != _selectedId)
            {
                _selectedId = slot?.Id;
                _preview.Select(_selectedId);
            }
            _preview.Tick(delta);
            var detail = slot is not null && _preview.ShownId == slot.Id ? slot : null;
            var texture = detail is null ? null : Thumbnail(detail.ThumbnailPath);
            var health = SaveHealth.Ok;
            var healthKey = detail is null ? "" : detail.Id + "|" + detail.Timestamp.UtcTicks;
            if (detail is not null && source is not null && !_health.TryGetValue(healthKey, out health))
                _health[healthKey] = health = source.Health(detail.Id);
            var (bindings, first) = SaveLoadArt.Build(new SaveLoadFrame(entries, selected, _first, controller, detail, health, characters, canPick), words);
            _first = first;
            _count = characters?.Count ?? entries.Count;
            var signature = bindings.Signature() + "|" + _view.Size + "|" + (texture?.GetInstanceId() ?? 0);
            if (signature == _signature)
                return true;
            _signature = signature;
            _view.Apply(bindings);
            Place(texture);
            return true;
        }
        catch (Exception e)
        {
            _unusableStamp = SwfMovieSource.Stamp();
            GD.PushWarning($"Save/load art failed, using the drawn menu: {e.Message}");
            Drop();
            return false;
        }
    }

    public int RowAt(Vector2 point)
    {
        if (!_view.TryNodeToView(SaveLoadArt.Rows, out var map))
            return -1;
        var local = map.AffineInverse() * (point - _view.Position);
        var row = SaveLoadArt.RowAt(local.X, local.Y);
        return row >= 0 && _first + row < _count ? _first + row : -1;
    }

    public void Forget()
    {
        _thumbnails.Clear();
        _health.Clear();
    }

    public void Drop()
    {
        _view.QueueFree();
        _clip.QueueFree();
        foreach (var item in _drawn)
            if (GodotObject.IsInstanceValid(item))
                item.Visible = true;
    }

    private Texture2D? Thumbnail(string path)
    {
        if (!_thumbnails.TryGetValue(path, out var texture))
            _thumbnails[path] = texture = LoadThumbnail(path);
        return texture;
    }

    private void Place(Texture2D? texture)
    {
        _clip.Visible = texture is not null;
        _shot.Texture = texture;
        if (texture is null)
            return;
        var map = _view.StageToView;
        var sizer = map * new Rect2((float)SaveLoadArt.SizerX, (float)SaveLoadArt.SizerY, (float)SaveLoadArt.SizerWidth, (float)SaveLoadArt.SizerHeight);
        _clip.Position = sizer.Position;
        _clip.Size = sizer.Size;
        var size = texture.GetSize();
        var (x, y, w, h) = SaveLoadArt.ScreenshotRect(size.X, size.Y);
        _shot.Position = new Vector2((float)x, (float)y) * map.Scale;
        _shot.Size = new Vector2((float)w, (float)h) * map.Scale;
    }
}
