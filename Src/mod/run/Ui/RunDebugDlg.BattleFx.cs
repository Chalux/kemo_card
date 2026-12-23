using KemoCard.Fixed.Godot;
using KemoCard.Mod.Combat.Marble;

namespace KemoCard.Mod.Run.Ui;

public partial class RunDebugDlg
{
    /// <summary>战斗视觉调试下拉：爆弹档位、镭射方位/粗细/颜色、C-Count 角色。</summary>
    private void FillBattleFxOptions()
    {
        if (_bombSizeOption is not null)
        {
            _bombSizeOption.Clear();
            foreach (var size in Enum.GetValues<EMarbleBombSize>())
                _bombSizeOption.AddItem(size.ToString(), (int)size);
            _bombSizeOption.Select(Math.Min(1, _bombSizeOption.ItemCount - 1));
        }

        if (_laserDirectionOption is not null)
        {
            _laserDirectionOption.Clear();
            foreach (var direction in Enum.GetValues<EMarbleLaserDirection>())
                _laserDirectionOption.AddItem(((int)direction).ToString(), (int)direction);
            var index = _laserDirectionOption.GetItemIndex((int)EMarbleLaserDirection.Top);
            _laserDirectionOption.Select(index >= 0 ? index : 0);
        }

        if (_laserWidthOption is not null)
        {
            _laserWidthOption.Clear();
            foreach (var width in Enum.GetValues<EMarbleLaserWidth>())
                _laserWidthOption.AddItem(width.ToString(), (int)width);
            var index = _laserWidthOption.GetItemIndex((int)EMarbleLaserWidth.Normal);
            _laserWidthOption.Select(index >= 0 ? index : 0);
        }

        if (_laserColorOption is not null)
        {
            _laserColorOption.Clear();
            MarbleColor[] colors =
            [
                MarbleColor.None, MarbleColor.Red, MarbleColor.Yellow,
                MarbleColor.Green, MarbleColor.Blue, MarbleColor.Pink,
            ];
            foreach (var color in colors)
                _laserColorOption.AddItem(color.ToString(), (int)color);
            _laserColorOption.Select(0);
        }

        if (_ccountSlotOption is not null && _service is not null)
        {
            _ccountSlotOption.Clear();
            foreach (var option in _service.ListCombatCharacters())
                _ccountSlotOption.AddItem(option.Label, int.Parse(option.Id));
            if (_ccountSlotOption.ItemCount > 0)
                _ccountSlotOption.Select(0);
        }

        if (_skillSlotOption is not null && _service is not null)
        {
            _skillSlotOption.Clear();
            foreach (var option in _service.ListCombatCharacters())
                _skillSlotOption.AddItem(option.Label, int.Parse(option.Id));
            if (_skillSlotOption.ItemCount > 0)
                _skillSlotOption.Select(0);
        }
    }

    private void OnTriggerBomb()
    {
        var size = (EMarbleBombSize)(_bombSizeOption?.GetSelectedId() ?? (int)EMarbleBombSize.Normal);
        Run(service => service.TriggerBomb(size));
    }

    private void OnTriggerLaser()
    {
        var direction = (EMarbleLaserDirection)(_laserDirectionOption?.GetSelectedId() ?? (int)EMarbleLaserDirection.Top);
        var width = (EMarbleLaserWidth)(_laserWidthOption?.GetSelectedId() ?? (int)EMarbleLaserWidth.Normal);
        var color = (MarbleColor)(_laserColorOption?.GetSelectedId() ?? (int)MarbleColor.None);
        Run(service => service.FireLaser(direction, width, color));
    }

    private void OnTriggerChain() => Run(service => service.TriggerChain());

    private void OnSpawnChargePegs() => Run(service => service.SpawnChargePegs());

    private void OnTriggerChargePeg() => Run(service => service.TriggerChargePeg());

    private void OnAddCCount()
    {
        if (!TryParsePositive(_ccountAmountInput?.Text, out var amount))
        {
            SetStatus(false, Localization.Tr("UI_DEBUG_INVALID_NUMBER"));
            return;
        }

        var slot = _ccountSlotOption?.GetSelectedId() ?? -1;
        if (slot < 0)
        {
            // 面板在开战前打开时下拉为空；开战后首次操作补填一次。
            FillBattleFxOptions();
            slot = _ccountSlotOption?.GetSelectedId() ?? -1;
        }
        if (slot < 0)
        {
            SetStatus(false, Localization.Tr("UI_DEBUG_NO_COMBAT_CHARACTERS"));
            return;
        }

        Run(service => service.AddCCount(slot, amount));
    }

    private void OnSettleCSkills() => Run(service => service.SettleCSkills());

    private void OnAddSkillProgress()
    {
        if (!TryParsePositive(_skillAmountInput?.Text, out var amount))
        {
            SetStatus(false, Localization.Tr("UI_DEBUG_INVALID_NUMBER"));
            return;
        }

        var slot = _skillSlotOption?.GetSelectedId() ?? -1;
        if (slot < 0)
        {
            // 面板在开战前打开时下拉为空；开战后首次操作补填一次。
            FillBattleFxOptions();
            slot = _skillSlotOption?.GetSelectedId() ?? -1;
        }
        if (slot < 0)
        {
            SetStatus(false, Localization.Tr("UI_DEBUG_NO_COMBAT_CHARACTERS"));
            return;
        }

        Run(service => service.AddSkillProgress(slot, amount));
    }

    private void OnSetCrescendo()
    {
        var text = _crescendoInput?.Text?.Trim();
        if (!int.TryParse(text, out var level) || level < 0)
        {
            SetStatus(false, Localization.Tr("UI_DEBUG_INVALID_NUMBER"));
            return;
        }

        Run(service => service.SetCrescendo(level));
    }

    private void OnAddCornNextBall()
    {
        if (!TryParsePositive(_cornCountInput?.Text, out var count))
        {
            SetStatus(false, Localization.Tr("UI_DEBUG_INVALID_NUMBER"));
            return;
        }

        Run(service => service.AddCornOnNextBallFirstHit(count));
    }

}