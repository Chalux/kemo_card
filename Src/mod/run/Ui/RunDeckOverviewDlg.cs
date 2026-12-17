using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.UI.Base;
using KemoCard.Mod.Global;
using KemoCard.Mod.Global.Def;
using KemoCard.Mod.Global.Ui;
using KemoCard.Mod.Global.Ui.Comp;

namespace KemoCard.Mod.Run.Ui;

public partial class RunDeckOverviewDlg : BaseDlg
{
    [Export] private Button _btnClose = null!;
    [Export] private Label _count = null!;
    [Export] private Label _empty = null!;
    [Export] private VirtualList _cards = null!;

    public override string UIId => RunUiIds.DeckOverview;
    public override string UIDir => "Src/mod/run/Ui";

    protected override void InitEvent() => OnClicks(_btnClose, Close);

    protected override void OnOpen() => UpdateView();

    protected override void UpdateView()
    {
        var service = RunRuntime.CreateTeamEditService();
        var entries = service?.GetDeckOverview() ?? [];
        _count.Text = string.Format(Localization.Tr("UI_TEAM_DECK_COUNT_FORMAT"), entries.Count);
        _empty.Visible = entries.Count == 0;
        _empty.Text = Localization.Tr(service is null ? "UI_TEAM_NO_RUN" : "UI_RUN_DECK_EMPTY");
        _cards.SetData(entries.Count, (index, item) =>
        {
            if (index < 0 || index >= entries.Count || item is not BaseCardItem card)
                return;
            card.SetData(service?.GetCard(entries[index].CardId));
            card.Scale = Vector2.One * 1.125f;
            card.Position += new Vector2(16, 13);
            card.EnableHoverTip = true;
            card.ClickAction = ECardClickAction.OpenDetails;
        });
    }
}
