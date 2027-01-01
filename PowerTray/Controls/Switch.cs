namespace PowerTray.Controls;

// Shows only what is really so: a click runs the command, and the binding moves the switch. A CheckBox does not run its command for a screen reader.
public sealed class Switch : System.Windows.Controls.CheckBox
{
    protected override void OnToggle() => Command?.Execute(CommandParameter);

    protected override void OnClick() => OnToggle();
}
