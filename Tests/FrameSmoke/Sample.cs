using KemoCard.Frame.UI.Base;

public partial class Sample : BaseDlg
{
    public override string UIId => "Sample";
    public override string UIDir => "views";
    public int OpenCount { get; private set; }
    protected override void OnOpen() => OpenCount++;
}