using System;
using Godot;
using KemoCard.Fixed.Godot;
using KemoCard.Frame.UI.Base;

namespace KemoCard.Mod.Global.Ui;

public partial class AlertDlg : BaseDlg
{
    [Export] private Label? _lblTitle;
    [Export] private Label? _lblDesc;
    [Export] private Button? _btnOk;
    [Export] private Button? _btnCancel;
    [Export] private CheckBox? _chkDontRemind;

    private AlertDlgPayload _payload = new();
    private bool _handled;
    private bool _countdownActive;
    private double _remaining;
    private int _displayedSeconds = -1;

    public override string UIId => GlobalUiIds.Alert;
    public override string UIDir => "Src/mod/global/Ui";

    protected override void InitEvent()
    {
        // 可重复调用：缓存重开后 ClearLifeCycle 已清空订阅，OnClicks 会重新挂上
        if (_btnOk != null)
        {
            OnClicks(_btnOk, OnOkPressed);
        }

        if (_btnCancel != null)
        {
            OnClicks(_btnCancel, OnCancelPressed);
        }
    }

    protected override void OnOpen()
    {
        _handled = false;
        _payload = GetTypedPayload<AlertDlgPayload>();
        _remaining = _payload.Time;
        _countdownActive = _payload.Time > 0;
        _displayedSeconds = -1;

        if (_lblTitle != null)
        {
            _lblTitle.Text = _payload.TitleKey;
        }

        if (_btnOk != null)
        {
            _btnOk.Text = _payload.OkTextKey;
        }

        if (_btnCancel != null)
        {
            _btnCancel.Text = _payload.CancelTextKey;
        }

        if (_chkDontRemind != null)
        {
            var hasCheckbox = !string.IsNullOrWhiteSpace(_payload.CheckboxTextKey);
            _chkDontRemind.Visible = hasCheckbox;
            _chkDontRemind.Text = hasCheckbox ? _payload.CheckboxTextKey : "";
            _chkDontRemind.ButtonPressed = hasCheckbox && _payload.CheckboxDefaultChecked;
        }

        RefreshDesc(force: true);
        // BaseDlg 的毛玻璃鼠标微光依赖 _Process，不能在没有倒计时时关闭处理。
        SetProcess(true);
    }

    protected override void UpdateView()
    {
    }

    protected override void OnClose()
    {
        StopCountdown();
        if (_handled)
        {
            return;
        }

        _handled = true;
        switch (_payload.CallbackWhenClose)
        {
            case AlertClosePolicy.Ok:
                InvokeOkCallback();
                break;
            case AlertClosePolicy.Cancel:
                _payload.CancelCallback?.Invoke();
                break;
            case AlertClosePolicy.None:
                break;
        }
    }

    public override void _Process(double delta)
    {
        base._Process(delta);
        if (!_countdownActive || _handled)
        {
            return;
        }

        _remaining -= delta;
        RefreshDesc(force: false);
        if (_remaining <= 0)
        {
            OnTimeout();
        }
    }

    #region 按钮与倒计时

    private void OnOkPressed() => Complete(ok: true);

    private void OnCancelPressed() => Complete(ok: false);

    private void OnTimeout() => Complete(ok: false);

    private void Complete(bool ok)
    {
        if (_handled)
        {
            return;
        }

        _handled = true;
        StopCountdown();
        try
        {
            if (ok)
            {
                InvokeOkCallback();
            }
            else
            {
                _payload.CancelCallback?.Invoke();
            }
        }
        finally
        {
            Close();
        }
    }

    private void InvokeOkCallback()
    {
        if (_payload.OkCallbackWithCheckbox is { } withCheckbox)
            withCheckbox(_chkDontRemind?.ButtonPressed ?? false);
        else
            _payload.OkCallback?.Invoke();
    }

    private void StopCountdown()
    {
        _countdownActive = false;
    }

    private void RefreshDesc(bool force)
    {
        if (_lblDesc == null)
        {
            return;
        }

        if (_payload.Time > 0)
        {
            var seconds = Math.Max(0, (int)Math.Ceiling(_remaining));
            if (!force && seconds == _displayedSeconds)
            {
                return;
            }

            _displayedSeconds = seconds;
            _lblDesc.AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled;
            _lblDesc.Text = SafeFormat(Localization.Tr(_payload.DescKey), seconds);
            return;
        }

        if (_payload.DescArgs is { Length: > 0 } args)
        {
            // 已自行翻译并注入参数：关掉节点自动翻译，避免对成品文案再做一次查表。
            _lblDesc.AutoTranslateMode = Node.AutoTranslateModeEnum.Disabled;
            _lblDesc.Text = SafeFormat(Localization.Tr(_payload.DescKey), args);
            return;
        }

        _lblDesc.AutoTranslateMode = Node.AutoTranslateModeEnum.Inherit;
        _lblDesc.Text = _payload.DescKey;
    }

    private static string SafeFormat(string format, params object?[] args)
    {
        try
        {
            return string.Format(format, args);
        }
        catch (FormatException)
        {
            return format;
        }
    }

    #endregion
}