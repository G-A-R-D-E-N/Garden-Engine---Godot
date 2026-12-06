using OpenCommonwealth.Services;
using System.IO;
using Godot;
using OpenCommonwealth.Services.Ui.Lists;
using OpenCommonwealth.Services.Ui.MainMenu;
using OpenCommonwealth.Services.Ui.Menus;
using OpenCommonwealth.Services.Ui.Swf;
using OpenCommonwealth.UI.Menus;
using OpenCommonwealth.UI.Swf;
using System;
using System.Collections.Generic;
using System.Linq;
using GodotFileAccess = Godot.FileAccess;

namespace OpenCommonwealth.UI.MainMenu;

public partial class LoadGameMenu : ListMenuControl
{
    private static readonly Color Accent = new(0.55f, 1f, 0.7f, 1f);
    private static readonly Color Muted = new(0.75f, 0.8f, 0.75f, 1f);
    private static readonly MenuInputAction[] ArtActions =
        [MenuInputAction.Up, MenuInputAction.Down, MenuInputAction.PageUp, MenuInputAction.PageDown, MenuInputAction.Accept, MenuInputAction.Back];

    private readonly GameUI _ui;
    private SaveLoadArtLayer? _art;
    private SwfTranslations _words = SwfTranslations.Empty;
    private readonly ISaveSource _source;
    private readonly SaveSlotListView _view;
    private int _pick;
    private bool _picking;
    private readonly TextureRect _thumbnail;
    private readonly Label _name;
    private readonly Label _facts;
    private readonly Dictionary<string, Texture2D?> _thumbnails = new();
    private readonly SavePreviewDebounce _preview = new();
    private bool _bound;
    private bool _asking;

    public LoadGameMenu(GameUI ui, ISaveSource source, IFavouriteStore? favourites = null)
    {
        _ui = ui;
        _source = source;
        _view = new SaveSlotListView(new SaveSlotListModel(source, favourites));
        MenuId = "load_game";
        HasDetail = true;

        var box = new VBoxContainer { MouseFilter = MouseFilterEnum.Ignore };
        box.AddThemeConstantOverride("separation", 10);
        DetailSlot.AddChild(box);
        box.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _thumbnail = new TextureRect
        {
            CustomMinimumSize = new Vector2(0f, 130f),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = MouseFilterEnum.Ignore,
            Visible = false,
        };
        _name = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, MouseFilter = MouseFilterEnum.Ignore };
        _name.AddThemeFontSizeOverride("font_size", 22);
        _name.AddThemeColorOverride("font_color", Accent);
        _facts = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, MouseFilter = MouseFilterEnum.Ignore };
        _facts.AddThemeFontSizeOverride("font_size", 16);
        _facts.AddThemeColorOverride("font_color", Muted);
        box.AddChild(_thumbnail);
        box.AddChild(_name);
        box.AddChild(_facts);

        _view.Accepted += OnAccepted;
        _view.DeleteRequested += OnDeleteRequested;
        _view.Changed += OnChanged;
    }

    public event Action<SaveSlotInfo>? SaveChosen;

    public SaveSlotListView View => _view;

    public override bool HintsInArt => _art is not null;

    public override void _Ready()
    {
        _words = SwfMovieSource.Translations();
        _art = SaveLoadArtLayer.TryCreate(this);
        if (_art is not null)
            RaiseHintsChanged();
    }

    public override bool HandleAction(MenuInputAction action) =>
        _art is not null && _picking ? Pick(action) : _art is null || ArtActions.Contains(action) ? base.HandleAction(action) : true;

    private bool Pick(MenuInputAction action)
    {
        switch (action)
        {
            case MenuInputAction.Up: _pick = Math.Max(0, _pick - 1); break;
            case MenuInputAction.Down: _pick = Math.Min(_view.NamedCharacters.Count - 1, _pick + 1); break;
            case MenuInputAction.PageUp: _pick = Math.Max(0, _pick - SaveLoadArt.VisibleRows); break;
            case MenuInputAction.PageDown: _pick = Math.Min(_view.NamedCharacters.Count - 1, _pick + SaveLoadArt.VisibleRows); break;
            case MenuInputAction.Accept: Choose(_pick); break;
            case MenuInputAction.Back: _picking = false; break;
        }
        return true;
    }

    private void Choose(int index)
    {
        _picking = false;
        _view.SelectCharacter(index);
    }

    public override void _Input(InputEvent input)
    {
        if (_art is null || _asking || (GetParent() as MenuHost)?.TopView != this || _ui.IsModalOverlayOpen)
            return;
        if (!_picking && _view.NamedCharacters.Count > 0 && SaveLoadArtLayer.IsPickCharacter(input))
        {
            _picking = true;
            _pick = Math.Max(0, _view.CurrentCharacter is { } current ? _view.NamedCharacters.ToList().IndexOf(current) : 0);
            GetViewport().SetInputAsHandled();
        }
        else if (!_picking && SaveLoadArtLayer.IsDelete(input))
        {
            _view.Handle(MenuInputAction.Compare);
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _GuiInput(InputEvent input)
    {
        if (_art is null || _asking)
            return;
        if (input is InputEventMouseMotion motion && _art.RowAt(motion.Position) is >= 0 and var hover)
        {
            if (_picking)
                _pick = hover;
            else
                _view.Select(hover);
        }
        else if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click && _art.RowAt(click.Position) is >= 0 and var row)
        {
            if (_picking)
                Choose(row);
            else
                _view.Activate(row);
            AcceptEvent();
        }
    }

    public override void OnOpened()
    {
        if (!_bound)
        {
            _bound = true;
            Bind(_view, "Load Game");
        }
        _thumbnails.Clear();
        _art?.Forget();
        _picking = false;
        _view.Reload();
        _preview.Select(_view.Selected?.Id);
        _preview.Flush();
        base.OnOpened();
        SyncDetail();
    }

    public override void _Process(double delta)
    {
        if (_art is null)
        {
            if (_preview.Tick(delta))
                SyncDetail();
            return;
        }
        _view.SetViewRows(SaveLoadArt.VisibleRows);
        if (!_art.Update(_view.Slots, _picking ? _pick : _view.SelectedIndex, UsingController, _words, delta, _source, _picking ? _view.NamedCharacters : null, _view.NamedCharacters.Count > 0))
        {
            _art = null;
            RaiseHintsChanged();
            SyncDetail();
        }
    }

    private void OnChanged()
    {
        _preview.Select(_view.Selected?.Id);
        SyncDetail();
    }

    private void OnAccepted(SaveSlotInfo slot)
    {
        if (_art is null)
        {
            SaveChosen?.Invoke(slot);
            return;
        }
        if (_asking)
            return;
        _asking = true;
        var queued = _ui.OpenConfirmation("", _words.Resolve(SaveLoadArt.LoadPromptKey), _words.Resolve(SaveLoadArt.ConfirmKey), _words.Resolve(SaveLoadArt.CancelKey), confirmed =>
        {
            _asking = false;
            if (confirmed && IsInstanceValid(this))
                SaveChosen?.Invoke(slot);
        });
        if (!queued)
            _asking = false;
    }

    private void OnDeleteRequested(SaveSlotInfo slot)
    {
        var queued = _ui.OpenConfirmation("", _words.Resolve(SaveLoadArt.DeletePromptKey), _words.Resolve(SaveLoadArt.ConfirmKey), _words.Resolve(SaveLoadArt.CancelKey), confirmed =>
        {
            if (confirmed)
                _view.ConfirmDelete();
            else
                _view.CancelDelete();
        });
        if (!queued)
            _view.CancelDelete();
    }

    private void SyncDetail()
    {
        if (!IsInstanceValid(this))
            return;
        if (_view.Selected is not { } slot || _preview.ShownId != slot.Id)
        {
            _thumbnail.Visible = false;
            _name.Text = string.Empty;
            _facts.Text = _view.Selected is null ? "No saves to show." : string.Empty;
            return;
        }
        if (_art is not null)
            return;
        var texture = Thumbnail(slot.ThumbnailPath);
        _thumbnail.Texture = texture;
        _thumbnail.Visible = texture is not null;
        _name.Text = slot.Name;
        _facts.Text = (slot.Character.Length > 0 ? SaveSlotText.CharacterName(slot) +"\n" : string.Empty)
            + SaveSlotText.Summary(slot) + "\n" + SaveSlotText.Timestamp(slot.Timestamp);
    }

    private Texture2D? Thumbnail(string path)
    {
        if (path.Length == 0)
            return null;
        if (!_thumbnails.TryGetValue(path, out var texture))
            _thumbnails[path] = texture = SaveLoadArtLayer.LoadThumbnail(path);
        return texture;
    }
}

public sealed class DiskSaveSource : ISaveSource
{
    private readonly string _directory;
    private readonly string _saveExtension;

    public DiskSaveSource(string directory = "user://saves", string saveExtension = ".sav")
    {
        _directory = directory.TrimEnd('/');
        _saveExtension = saveExtension.IndexOfAny(new[] { '/', '\\', ':' }) < 0 && !saveExtension.Contains("..") ? saveExtension : ".sav";
    }

    public IReadOnlyList<SaveSlotInfo> List()
    {
        var slots = new List<SaveSlotInfo>();
        if (!DirAccess.DirExistsAbsolute(_directory))
            return slots;
        foreach (var file in DirAccess.GetFilesAt(_directory))
        {
            if (!file.EndsWith(SaveInfoFile.Suffix, System.StringComparison.Ordinal))
                continue;
            var id = file[..^SaveInfoFile.Suffix.Length];
            if (Read(id) is { } info)
                slots.Add(info);
        }
        return slots;
    }

    public bool Delete(string id)
    {
        if (!SaveInfoFile.IsValidId(id) || Read(id) is not { } info)
            return false;
        var targets = new List<string> { _directory + "/" + id + _saveExtension };
        if (info.ThumbnailPath.Length > 0)
            targets.Add(info.ThumbnailPath);
        foreach (var path in targets)
        {
            if (GodotFileAccess.FileExists(path) && DirAccess.RemoveAbsolute(path) != Godot.Error.Ok)
                return false;
        }
        return DirAccess.RemoveAbsolute(SidecarPath(id)) == Godot.Error.Ok;
    }

    public SaveHealth Health(string id) => !SaveInfoFile.IsValidId(id) ? SaveHealth.Corrupt
        : GeSaveContainer.ProbeFile(ProjectSettings.GlobalizePath(_directory + "/" + id + _saveExtension)) switch
        {
            GeSaveStatus.Ok => SaveHealth.Ok,
            GeSaveStatus.UnsupportedVersion => SaveHealth.Obsolete,
            _ => SaveHealth.Corrupt,
        };

    public SaveSlotInfo? Info(string id) => SaveInfoFile.IsValidId(id) ? Read(id) : null;

    public bool Write(SaveSlotInfo info)
    {
        if (!SaveInfoFile.IsValidId(info.Id) || DirAccess.MakeDirRecursiveAbsolute(_directory) != Godot.Error.Ok)
            return false;
        return GeSaveContainer.WriteFile(ProjectSettings.GlobalizePath(SidecarPath(info.Id)), System.Text.Encoding.UTF8.GetBytes(SaveInfoFile.Serialize(info))) == null;
    }

    internal bool WriteSlot(SaveSlotInfo info, byte[] payload)
    {
        if (!SaveInfoFile.IsValidId(info.Id)) return false;
        var sidecar = ProjectSettings.GlobalizePath(SidecarPath(info.Id));
        try
        {
            var previous = File.Exists(sidecar) ? File.ReadAllBytes(sidecar) : null;
            if (!Write(info)) return false;
            var path = ProjectSettings.GlobalizePath(_directory + "/" + info.Id + _saveExtension);
            var error = GeSaveContainer.WriteFile(path, payload);
            if (error is null) return true;
            GD.PrintErr($"[Save] Could not write {info.Id}: {error}");
            if (previous is null) File.Delete(sidecar);
            else if (GeSaveContainer.WriteFile(sidecar, previous) is { } restoreError)
                GD.PrintErr($"[Save] Could not restore metadata for {info.Id}: {restoreError}");
        }
        catch (System.Exception ex) when (ex is IOException or System.UnauthorizedAccessException)
        {
            GD.PrintErr($"[Save] Could not update {info.Id}: {ex.Message}");
        }
        return false;
    }

    private string SidecarPath(string id) => _directory + "/" + SaveInfoFile.FileNameFor(id);

    private SaveSlotInfo? Read(string id)
    {
        var path = SidecarPath(id);
        return GodotFileAccess.FileExists(path) ? SaveInfoFile.TryParse(id, GodotFileAccess.GetFileAsString(path), _directory) : null;
    }
}
