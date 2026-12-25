using System.Globalization;
using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.UI;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Global.Ui.Themes;
using KemoCard.Mod.Run.Adventure;

namespace KemoCard.Mod.Run.Ui;

public partial class StorySelectDlg : BaseDlg
{
    [Export] private ItemList? _storyList;
    [Export] private Label? _lblName;
    [Export] private Label? _lblAuthor;
    [Export] private Label? _lblMod;
    [Export] private Label? _lblMode;
    [Export] private Label? _lblDesc;
    [Export] private Label? _lblUnlockHint;
    [Export] private LineEdit? _seedInput;
    [Export] private Button? _btnConfirm;
    [Export] private Button? _btnCancel;

    private readonly List<RunStoryEntry> _entries = [];
    private int _selectedIndex = -1;

    public override string UIId => RunUiIds.StorySelect;
    public override string UIDir => "Src/mod/run/Ui";

    protected override void InitEvent()
    {
        if (_storyList != null)
        {
            Binder.OnItemSelected(_storyList, OnStorySelected);
        }

        if (_btnConfirm != null)
        {
            OnClicks(_btnConfirm, OnConfirm);
        }

        if (_btnCancel != null)
        {
            OnClicks(_btnCancel, Close);
        }
    }

    protected override void OnOpen()
    {
        RebuildList();
    }

    protected override void UpdateView()
    {
    }

    #region 列表与详情

    private void RebuildList()
    {
        _entries.Clear();
        _storyList?.Clear();

        var service = RunRuntime.CreateStorySelectService();
        if (service is null)
        {
            _selectedIndex = -1;
            UpdateDetail();
            return;
        }

        _entries.AddRange(service.ListStories());
        foreach (var entry in _entries)
        {
            var displayName = string.IsNullOrWhiteSpace(entry.Story.DisplayNameId)
                ? entry.Id
                : Localization.Tr(entry.Story.DisplayNameId);
            _storyList?.AddItem(entry.Playable ? displayName : $"{Localization.Tr("UI_STORY_LOCKED")} · {displayName}");
            if (_storyList is { } list)
            {
                var index = list.ItemCount - 1;
                if (!entry.Playable)
                {
                    list.SetItemCustomBgColor(index, KemoPalette.SurfaceSunken);
                    list.SetItemCustomFgColor(index, KemoPalette.TextDisabled);
                }
            }
        }

        if (_entries.Count > 0)
        {
            var firstPlayable = _entries.FindIndex(entry => entry.Playable);
            _selectedIndex = firstPlayable >= 0 ? firstPlayable : 0;
            _storyList?.Select(_selectedIndex);
        }
        else
        {
            _selectedIndex = -1;
        }
        UpdateDetail();
    }

    private void OnStorySelected(long index)
    {
        _selectedIndex = (int)index;
        UpdateDetail();
    }

    private void UpdateDetail()
    {
        var hasSelection = _selectedIndex >= 0 && _selectedIndex < _entries.Count;
        var entry = hasSelection ? _entries[_selectedIndex] : null;

        if (entry == null)
        {
            ClearDetail();
            if (_btnConfirm != null)
            {
                _btnConfirm.Disabled = true;
            }

            return;
        }

        var story = entry.Story;
        if (_lblName != null)
        {
            _lblName.Text = string.IsNullOrWhiteSpace(story.DisplayNameId) ? entry.Id : Localization.Tr(story.DisplayNameId);
        }

        if (_lblAuthor != null)
        {
            _lblAuthor.Text = string.IsNullOrWhiteSpace(story.Author) ? "-" : story.Author;
        }

        if (_lblMod != null)
        {
            _lblMod.Text = entry.ModId;
        }

        if (_lblMode != null)
        {
            _lblMode.Text = Localization.Tr(story.SinglePlayerOnly ? "UI_STORY_MODE_SINGLE" : "UI_STORY_MODE_COOP");
        }

        if (_lblDesc != null)
        {
            _lblDesc.Text = string.IsNullOrWhiteSpace(story.DescId) ? "-" : Localization.Tr(story.DescId);
        }

        if (_lblUnlockHint != null)
        {
            _lblUnlockHint.Visible = !entry.Playable;
            _lblUnlockHint.Text = entry.Playable ? "" : Localization.Tr("UI_STORY_UNLOCK_REQUIRED");
        }

        if (_btnConfirm != null)
        {
            _btnConfirm.Disabled = !entry.Playable;
        }
    }

    private void ClearDetail()
    {
        if (_lblName != null)
        {
            _lblName.Text = "-";
        }

        if (_lblAuthor != null)
        {
            _lblAuthor.Text = "-";
        }

        if (_lblMod != null)
        {
            _lblMod.Text = "-";
        }

        if (_lblMode != null)
        {
            _lblMode.Text = "-";
        }

        if (_lblDesc != null)
        {
            _lblDesc.Text = "-";
        }

        if (_lblUnlockHint != null)
        {
            _lblUnlockHint.Visible = false;
        }
    }

    #endregion

    #region 确定与取消

    private void OnConfirm()
    {
        if (_selectedIndex < 0 || _selectedIndex >= _entries.Count)
        {
            return;
        }

        var entry = _entries[_selectedIndex];
        if (!entry.Playable)
        {
            return;
        }

        RunRuntime.CreateNew(entry.Id, ParseSeed(), []);
        Close();
        _ = RunUiController.OpenRunMainAsync();
    }

    private int ParseSeed()
    {
        var text = _seedInput?.Text ?? "-1";
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seed) ? seed : -1;
    }

    #endregion
}