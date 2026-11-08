namespace Xxsm.Desktop.ViewModels;
/// <summary>The shell's pages, in rail order.</summary>
public sealed record ShellPages(
    CharactersPageViewModel Characters,
    ModsPageViewModel Mods,
    PacksPageViewModel Packs,
    StudioPageViewModel Studio,
    ProfilesPageViewModel Profiles,
    NotificationsPageViewModel Notifications,
    SettingsPageViewModel Settings);

