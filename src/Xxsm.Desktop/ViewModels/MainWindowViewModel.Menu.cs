namespace Xxsm.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{

    /// <summary>The menu is open and beside the page, which starts where it ends.</summary>
    public bool IsMenuBeside => IsMenuOpen && !IsNarrow;

    /// <summary>The menu is open over the page, which is dimmed behind it.</summary>
    public bool IsMenuOver => IsMenuOpen && IsNarrow;

    /// <summary>What the ☰ button does, for its tooltip.</summary>
    public string MenuToggleText => _text[IsMenuOpen ? nameof(Strings.Shell_Menu_Hide) : nameof(Strings.Shell_Menu_Show)];

    /// <summary>The window says how wide it is; the menu's place follows.</summary>
    public void SetWindowWidth(double width) => IsNarrow = width < MenuBesideWidth;

    /// <summary>Narrowing the window puts the menu away; widening brings it back unless hidden on purpose.</summary>
    partial void OnIsNarrowChanged(bool value) => IsMenuOpen = !value && !_menuHiddenWhenWide;

    /// <summary>The ☰ button; hiding or showing the menu is remembered only in a wide window.</summary>
    [RelayCommand]
    public void ToggleMenu()
    {
        _menuOpenedForGame = false;
        IsMenuOpen = !IsMenuOpen;

        if (IsNarrow)
        {
            return;
        }

        _menuHiddenWhenWide = !IsMenuOpen;
        var hidden = _menuHiddenWhenWide;

        Track(_runner.RunAsync(
            _text[nameof(Strings.Shell_Menu_Hide)],
            async ct => await _settings.UpdateAsync(current => current with { MenuHidden = hidden }, ct).ConfigureAwait(true),
            ActivationToken));
    }

    /// <summary>The game's icon in the strip: opens the menu with the game list, closing again after.</summary>
    [RelayCommand]
    public void ChooseGame()
    {
        if (!IsMenuOpen)
        {
            _menuOpenedForGame = true;
            IsMenuOpen = true;
        }

        IsGameListOpen = true;
    }

    partial void OnIsGameListOpenChanged(bool value)
    {
        if (!value && _menuOpenedForGame)
        {
            _menuOpenedForGame = false;
            IsMenuOpen = false;
        }
    }

    partial void OnIsMenuOpenChanged(bool value)
    {
        if (!value)
        {
            _menuOpenedForGame = false;
        }
    }

    /// <summary>Closes the menu when it is over the page: a click on the dimmed page, Esc, or a page chosen.</summary>
    [RelayCommand]
    public void CloseMenuOver()
    {
        if (IsMenuOver)
        {
            IsMenuOpen = false;
        }
    }
}
