using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.View.Project;

public sealed class EquipmentOutlineSelectionCheckBox : CheckBox
{
    private bool _spacePressed;

    protected override AutomationPeer OnCreateAutomationPeer()
        => new EquipmentOutlineSelectionCheckBoxAutomationPeer(this);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key != Key.Space || !ReferenceEquals(e.OriginalSource, this))
        {
            CancelSpacePress();
            base.OnKeyDown(e);
            return;
        }

        // ButtonBase captures the mouse for Space. Leave capture with the context menu.
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        if (e.IsRepeat || !IsKeyboardFocused || !IsEnabled) return;
        _spacePressed = true;
        IsPressed = true;
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.Key != Key.Space || !_spacePressed)
        {
            base.OnKeyUp(e);
            return;
        }

        CancelSpacePress();
        e.Handled = true;
        if (IsKeyboardFocused && IsEnabled && Keyboard.Modifiers == ModifierKeys.None) OnClick();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        CancelSpacePress();
        base.OnLostKeyboardFocus(e);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        CancelSpacePress();
        base.OnMouseLeftButtonDown(e);
    }

    private void CancelSpacePress()
    {
        if (!_spacePressed) return;
        _spacePressed = false;
        IsPressed = false;
    }

    internal void InvokeAutomationToggle()
    {
        if (IsEnabled)
        {
            OnClick();
        }
    }
}

internal sealed class EquipmentOutlineSelectionCheckBoxAutomationPeer : CheckBoxAutomationPeer, IToggleProvider
{
    private readonly EquipmentOutlineSelectionCheckBox _owner;

    public EquipmentOutlineSelectionCheckBoxAutomationPeer(EquipmentOutlineSelectionCheckBox owner)
        : base(owner)
    {
        _owner = owner;
    }

    public override object? GetPattern(PatternInterface patternInterface)
        => patternInterface == PatternInterface.Toggle ? this : base.GetPattern(patternInterface);

    ToggleState IToggleProvider.ToggleState => _owner.IsChecked switch
    {
        true => ToggleState.On,
        false => ToggleState.Off,
        null => ToggleState.Indeterminate
    };

    void IToggleProvider.Toggle()
    {
        if (!_owner.IsEnabled)
        {
            throw new ElementNotEnabledException();
        }

        _owner.InvokeAutomationToggle();
    }
}
